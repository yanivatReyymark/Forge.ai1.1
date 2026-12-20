using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Which tracked assets does the application actually use? Answered by Unity itself.
///
/// Reading GUIDs out of YAML by hand misses whatever Unity resolves internally - materials embedded
/// in an FBX, prefab variants, name-based material search - so a hand-rolled walk reported vehicle
/// textures as unused that the vehicles plainly render with. AssetDatabase.GetDependencies follows
/// every one of those. The roots are everything a clean clone must be able to run and build:
/// the lobby, every script and shader (compiled or looked up by name), every Resources folder
/// (loaded by name), and every asset ProjectSettings points at (render pipeline, input, Netcode).
///
/// Writes Docs/repository_usage.csv (one row per folder: used MB, unused MB) and logs the
/// largest unused folders. Report only - nothing is moved or ignored.
/// </summary>
public static class RepositoryUsageReport
{
    /// <summary>Same exclusions as .gitignore - map content and caches are not part of the question.</summary>
    private static readonly string[] NotInGit =
    {
        "Assets/Scenes", "Assets/Maps", "Assets/_Project/Extracted", "Assets/SRP", "Assets/RealscapeCore",
        "Assets/Scenario", "Assets/RealscapeConfiguration", "Assets/UniSimData", "Assets/_Recovered",
        "Assets/Temp", "Assets/Resources", "Assets/RTS_24/PSD File",
    };

    private static readonly string[] AlwaysNeededExtensions =
        { ".cs", ".shader", ".hlsl", ".cginc", ".compute", ".asmdef", ".asmref", ".dll", ".rsp" };

    [MenuItem("Tools/Repository/Report What The Application Uses", priority = 300)]
    private static void Run()
    {
        var roots = new HashSet<string> { LobbySetup.LobbyPath };

        foreach (string path in AssetDatabase.GetAllAssetPaths())
        {
            if (!path.StartsWith("Assets/") || Excluded(path)) continue;
            if (AlwaysNeededExtensions.Contains(Path.GetExtension(path).ToLowerInvariant())) roots.Add(path);
            if (path.Contains("/Resources/")) roots.Add(path);
        }

        // Assets the project settings point at (render pipeline asset, global settings, input actions...).
        foreach (string file in Directory.GetFiles("ProjectSettings", "*.asset"))
            foreach (Match m in Regex.Matches(File.ReadAllText(file), @"guid: ([0-9a-f]{32})"))
            {
                string p = AssetDatabase.GUIDToAssetPath(m.Groups[1].Value);
                if (!string.IsNullOrEmpty(p) && p.StartsWith("Assets/")) roots.Add(p);
            }

        var used = new HashSet<string>(AssetDatabase.GetDependencies(roots.ToArray(), true));

        var usedBytes = new Dictionary<string, long>();
        var unusedBytes = new Dictionary<string, long>();
        var unusedFiles = new List<(string path, long size)>();

        foreach (string file in Directory.GetFiles("Assets", "*", SearchOption.AllDirectories))
        {
            string path = file.Replace('\\', '/');
            if (path.EndsWith(".meta") || Excluded(path)) continue;

            long size = new FileInfo(path).Length;
            string folder = Folder(path);
            bool isUsed = used.Contains(path);
            var bucket = isUsed ? usedBytes : unusedBytes;
            bucket[folder] = (bucket.TryGetValue(folder, out long s) ? s : 0) + size;
            if (!isUsed) unusedFiles.Add((path, size));
        }

        // Every unused file, biggest first, for review before anything is ignored or deleted.
        Directory.CreateDirectory("Docs");
        File.WriteAllLines("Docs/repository_unused_files.txt",
            unusedFiles.OrderByDescending(f => f.size).Select(f => $"{f.size / 1048576.0:F2}\t{f.path}"));

        var folders = usedBytes.Keys.Union(unusedBytes.Keys).OrderBy(f => f).ToList();
        var csv = new StringBuilder("folder,used_mb,unused_mb\n");
        foreach (var f in folders)
            csv.AppendLine($"\"{f}\",{Mb(usedBytes, f):F1},{Mb(unusedBytes, f):F1}");

        Directory.CreateDirectory("Docs");
        File.WriteAllText("Docs/repository_usage.csv", csv.ToString());

        var top = unusedBytes.OrderByDescending(kv => kv.Value).Take(15)
                             .Select(kv => $"  {kv.Value / 1048576.0,8:F1} MB  {kv.Key}");
        Debug.Log($"[RepoUsage] used {usedBytes.Values.Sum() / 1048576.0:F0} MB, " +
                  $"unused {unusedBytes.Values.Sum() / 1048576.0:F0} MB (Assets only, map content excluded). " +
                  $"Full table: Docs/repository_usage.csv\nLargest unused:\n{string.Join("\n", top)}");
    }

    private static bool Excluded(string path) =>
        NotInGit.Any(e => path == e || path.StartsWith(e + "/"));

    /// <summary>Two levels below Assets, three below Assets/_Project - the granularity a .gitignore line works at.</summary>
    private static string Folder(string path)
    {
        var parts = path.Split('/');
        int depth = parts.Length > 2 && parts[1] == "_Project" ? 4 : 3;
        return string.Join("/", parts.Take(Mathf.Min(depth, parts.Length - 1)));
    }

    private static double Mb(Dictionary<string, long> d, string k) => d.TryGetValue(k, out long v) ? v / 1048576.0 : 0;
}
