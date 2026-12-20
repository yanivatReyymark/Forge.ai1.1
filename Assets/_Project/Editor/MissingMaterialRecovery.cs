using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Finds renderers whose material asset is missing from the project, and copies those assets back
/// in from the source project they came from.
///
/// Why this exists: the environments arrive as unitypackages exported from Realscape, and an export
/// does not always carry every material the scene references. The scene keeps the reference - a
/// GUID - but the asset behind it is not in the package, so Unity resolves the slot to null and
/// draws the mesh with the error shader. That is the bright magenta on the fences in Givat Nili 2.0.
///
/// It is not only a visual defect, and that is the reason to fix it rather than repaint it:
/// EnvironmentPreparer assigns MaterialTag per *material*, so a slot with no material cannot be
/// tagged, and untagged geometry falls back to the sensor material's own values - the ground class.
/// Those fences are currently being exported as terrain in segmentation, NIR and thermal.
///
/// The GUID is the thing that has to be recovered, and it only exists in the scene *file*: once
/// Unity has loaded the scene the broken reference is a plain null and the GUID is gone. So this
/// reads the .unity files as text rather than walking the loaded hierarchy.
/// </summary>
public static class MissingMaterialRecovery
{
    private const string RecoveryFolder = "Assets/_Recovered/Materials";

    private static readonly Regex DocHeader = new Regex(@"^--- !u!(\d+) &(\d+)", RegexOptions.Compiled);
    private static readonly Regex GuidRef = new Regex(@"guid: ([0-9a-f]{32})", RegexOptions.Compiled);
    
    // ---------------------------------------------------------------------------------------
    // Report
    // ---------------------------------------------------------------------------------------

    [MenuItem("Tools/Scene/Missing Materials/Report (all environment scenes)", priority = 120)]
    private static void ReportAll()
    {
        var report = new List<string> { "[MissingMaterials]" };

        foreach (var environment in EnvironmentCatalog.Environments)
        {
            string path = ScenePath(environment.SceneName);
            if (path == null) { report.Add($"  {environment.SceneName}: scene not found"); continue; }

            var missing = Scan(path);
            if (missing.Count == 0) { report.Add($"  {environment.DisplayName}: clean"); continue; }

            report.Add($"  {environment.DisplayName} ({environment.SceneName}): " +
                       $"{missing.Count} missing material assets, {missing.Values.Sum(m => m.Count)} renderer slots");

            foreach (var entry in missing.OrderByDescending(e => e.Value.Count).Take(20))
                report.Add($"      {entry.Key}  x{entry.Value.Count,-5} e.g. {string.Join(", ", entry.Value.Names.Take(4))}");
        }

        report.Add("  To repair: Tools > Scene > Missing Materials > Recover From Another Project...");
        Debug.Log(string.Join("\n", report));
    }

    // ---------------------------------------------------------------------------------------
    // Recover
    // ---------------------------------------------------------------------------------------

    [MenuItem("Tools/Scene/Missing Materials/Recover From Another Project...", priority = 121)]
    private static void RecoverFromProject()
    {
        string sourceAssets = EditorUtility.OpenFolderPanel(
            "Pick the Assets folder of the project these environments came from", "", "");

        if (string.IsNullOrEmpty(sourceAssets)) return;

        if (!Directory.Exists(sourceAssets))
        {
            Debug.LogError("[MissingMaterials] That folder does not exist.");
            return;
        }

        // Everything the scenes want but this project does not have.
        var wanted = new Dictionary<string, MissingEntry>();
        foreach (var environment in EnvironmentCatalog.Environments)
        {
            string path = ScenePath(environment.SceneName);
            if (path == null) continue;

            foreach (var entry in Scan(path))
            {
                if (wanted.TryGetValue(entry.Key, out var existing)) existing.Merge(entry.Value);
                else wanted[entry.Key] = entry.Value;
            }
        }

        if (wanted.Count == 0)
        {
            Debug.Log("[MissingMaterials] Nothing missing - no recovery needed.");
            return;
        }

        Debug.Log($"[MissingMaterials] Looking for {wanted.Count} assets in {sourceAssets} ...");

        var sourceIndex = IndexProject(sourceAssets);
        Debug.Log($"[MissingMaterials] Indexed {sourceIndex.Count} assets in the source project.");

        Directory.CreateDirectory(RecoveryFolder);

        // Copying a material alone leaves it referencing textures this project may not have either,
        // which turns magenta into untextured white - a quieter kind of wrong. So follow the GUIDs
        // out of every file copied, and bring those across too.
        var queue = new Queue<string>(wanted.Keys);
        var handled = new HashSet<string>();
        var copied = new List<string>();
        var notFound = new List<string>();

        try
        {
            while (queue.Count > 0)
            {
                string guid = queue.Dequeue();
                if (!handled.Add(guid)) continue;

                // Already here (possibly brought in earlier in this same run).
                if (!string.IsNullOrEmpty(AssetDatabase.GUIDToAssetPath(guid))) continue;

                if (!sourceIndex.TryGetValue(guid, out string sourcePath))
                {
                    if (wanted.ContainsKey(guid)) notFound.Add(guid);
                    continue;
                }

                string destination = Path.Combine(RecoveryFolder, Path.GetFileName(sourcePath));
                destination = Unique(destination);

                File.Copy(sourcePath, destination, false);
                File.Copy(sourcePath + ".meta", destination + ".meta", false);
                copied.Add(destination);

                foreach (var dependency in GuidsIn(sourcePath))
                    if (!handled.Contains(dependency)) queue.Enqueue(dependency);
            }
        }
        finally
        {
            AssetDatabase.Refresh();
        }

        var log = new List<string>
        {
            $"[MissingMaterials] Recovered {copied.Count} assets into {RecoveryFolder}:"
        };
        log.AddRange(copied.Take(40).Select(p => "      " + p));
        if (copied.Count > 40) log.Add($"      ... and {copied.Count - 40} more");

        if (notFound.Count > 0)
        {
            log.Add($"  Still missing - not in that project either ({notFound.Count}):");
            foreach (var guid in notFound)
                log.Add($"      {guid}  e.g. {string.Join(", ", wanted[guid].Names.Take(4))}");
        }

        log.Add("  Reopen each environment scene to see the result, then re-run " +
                "Tools > Scene > Prepare Imported Environment so the recovered materials get a MaterialTag.");

        Debug.Log(string.Join("\n", log));
    }

    // ---------------------------------------------------------------------------------------
    // Scene scanning
    // ---------------------------------------------------------------------------------------

    private sealed class MissingEntry
    {
        public int Count;
        public readonly SortedSet<string> Names = new SortedSet<string>();

        public void Add(string name) { Count++; if (Names.Count < 64) Names.Add(name); }

        public void Merge(MissingEntry other)
        {
            Count += other.Count;
            foreach (var n in other.Names) if (Names.Count < 64) Names.Add(n);
        }
    }

    /// <summary>
    /// Every GUID a scene references that this project cannot resolve, with the names of the
    /// GameObjects that wanted them. Streams the file: the environment scenes run to hundreds of MB.
    ///
    /// Deliberately not limited to materials. Isfiya showed why: 26 road colliders
    /// (<c>Straight</c>, <c>IntersectionT</c>) pointed at a **mesh** asset the Realscape package
    /// never carried, so those stretches of road had no collision at all and the vehicle fell
    /// through or snagged on whatever was left. A material-only scan reported the magenta and
    /// missed the reason the vehicle would not drive. Anything the scene asks for and does not
    /// have is worth recovering.
    /// </summary>
    private static Dictionary<string, MissingEntry> Scan(string scenePath)
    {
        var missing = new Dictionary<string, MissingEntry>();
        var resolved = new Dictionary<string, bool>();

        // Components are serialised after the GameObject they belong to, so the most recently
        // seen name is the best attribution available in a single streaming pass. It is only
        // used to make the report readable; recovery works off the GUIDs.
        string lastName = "(unnamed)";

        foreach (string line in File.ReadLines(scenePath))
        {
            if (DocHeader.IsMatch(line)) continue;

            if (line.StartsWith("  m_Name: "))
            {
                string name = line.Substring(10).Trim();
                if (name.Length > 0) lastName = name;
                continue;
            }

            var hit = GuidRef.Match(line);
            if (!hit.Success) continue;

            string guid = hit.Groups[1].Value;
            if (!resolved.TryGetValue(guid, out bool exists))
                resolved[guid] = exists = !string.IsNullOrEmpty(AssetDatabase.GUIDToAssetPath(guid));
            if (exists) continue;

            if (!missing.TryGetValue(guid, out var entry))
                missing[guid] = entry = new MissingEntry();
            entry.Add(lastName);
        }

        return missing;
    }

    // ---------------------------------------------------------------------------------------
    // Source project
    // ---------------------------------------------------------------------------------------

    /// <summary>GUID to file path for every asset in another project's Assets folder.</summary>
    private static Dictionary<string, string> IndexProject(string assetsFolder)
    {
        var index = new Dictionary<string, string>();

        foreach (string meta in Directory.EnumerateFiles(assetsFolder, "*.meta", SearchOption.AllDirectories))
        {
            string guid = null;
            try
            {
                foreach (string line in File.ReadLines(meta).Take(4))
                {
                    if (!line.StartsWith("guid: ")) continue;
                    guid = line.Substring(6).Trim();
                    break;
                }
            }
            catch (IOException) { continue; }

            if (guid == null) continue;

            string asset = meta.Substring(0, meta.Length - 5);
            if (File.Exists(asset)) index[guid] = asset;
        }

        return index;
    }

    private static IEnumerable<string> GuidsIn(string path)
    {
        // An .fbx or a .png is binary and holds no GUID references; only the text assets do.
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension != ".mat" && extension != ".asset" && extension != ".shader" && extension != ".shadergraph")
            yield break;

        foreach (string line in File.ReadLines(path))
        {
            var m = GuidRef.Match(line);
            if (m.Success) yield return m.Groups[1].Value;
        }
    }

    private static string Unique(string path)
    {
        if (!File.Exists(path)) return path;

        string directory = Path.GetDirectoryName(path);
        string name = Path.GetFileNameWithoutExtension(path);
        string extension = Path.GetExtension(path);

        for (int i = 1; ; i++)
        {
            string candidate = Path.Combine(directory, $"{name}_{i}{extension}");
            if (!File.Exists(candidate)) return candidate;
        }
    }

    private static string ScenePath(string sceneName)
    {
        foreach (string guid in AssetDatabase.FindAssets($"t:Scene {sceneName}"))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (Path.GetFileNameWithoutExtension(path) == sceneName) return path;
        }
        return null;
    }
}
