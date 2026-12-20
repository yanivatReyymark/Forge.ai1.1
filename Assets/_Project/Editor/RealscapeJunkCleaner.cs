using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Removes the decorative leftovers that arrive inside every Realscape export.
///
/// Four prefab instances come along with the photogrammetry scenes and belong to the Realscape
/// project rather than to this one: `Free Racing Car`, `Drone`, `InteractiveCamera` and
/// `sophia_hdrp`. They were stripped out of the Givat Nili scenes by hand in August; Isfiya and
/// Taiwan never were.
///
/// For a long time they were harmless *because they were broken* - their meshes were missing, so
/// their MeshColliders held nothing and PhysX ignored them. Recovering the missing assets brought
/// the meshes back, and `Free Racing Car` turned out to carry **concave MeshColliders on a dynamic
/// Rigidbody**, which PhysX refuses. It logged the refusal on every physics step; with
/// `StepPhysics` substepping up to sixteen times a frame that is dozens of errors per frame, and
/// with Error Pause on it halts play before the entry screen is even built - which reads exactly
/// like the UI being frozen.
///
/// So this is not cosmetic tidying. Deleting an asset that is referenced only by junk is how the
/// junk stays invisible; recovering it is how the junk bites.
/// </summary>
public static class RealscapeJunkCleaner
{
    /// <summary>
    /// Matched against a GameObject's name once "(Clone)" and any " (2)" suffix are stripped, so
    /// `Free Racing Car(Clone)` and `Free Racing Car (3)` both match. Exact match, not substring:
    /// `Drone` must not take `DroneCamera` or `Drone Patrol Route` with it.
    /// </summary>
    private static readonly string[] JunkNames =
    {
        "Free Racing Car",
        "Drone",
        "InteractiveCamera",
        "sophia_hdrp",
    };

    [MenuItem("Tools/Scene/Realscape Junk/Report (no changes)", priority = 130)]
    private static void ReportHere() => Run(EditorSceneManager.GetActiveScene(), remove: false);

    [MenuItem("Tools/Scene/Realscape Junk/Remove from current scene", priority = 131)]
    private static void RemoveHere() => Run(EditorSceneManager.GetActiveScene(), remove: true);

    [MenuItem("Tools/Scene/Realscape Junk/Remove from all environment scenes", priority = 132)]
    private static void RemoveEverywhere()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        string reopen = EditorSceneManager.GetActiveScene().path;

        foreach (var environment in EnvironmentCatalog.Environments)
        {
            string path = ScenePath(environment.SceneName);
            if (path == null) { Debug.LogWarning($"[RealscapeJunk] scene not found: {environment.SceneName}"); continue; }
            Run(EditorSceneManager.OpenScene(path, OpenSceneMode.Single), remove: true);
        }

        if (!string.IsNullOrEmpty(reopen)) EditorSceneManager.OpenScene(reopen, OpenSceneMode.Single);
    }

    private static void Run(Scene scene, bool remove)
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogError("[RealscapeJunk] Exit play mode first.");
            return;
        }
        if (!scene.IsValid() || string.IsNullOrEmpty(scene.path))
        {
            Debug.LogError("[RealscapeJunk] Open and save a scene first.");
            return;
        }

        var found = new List<GameObject>();
        foreach (var root in scene.GetRootGameObjects())
            Collect(root.transform, found);

        var log = new List<string> { $"[RealscapeJunk] {scene.name}" };

        if (found.Count == 0) log.Add("  nothing to remove");
        foreach (var go in found)
            log.Add($"  {(remove ? "removed" : "would remove")}  {Path(go.transform)}");

        if (remove && found.Count > 0)
        {
            // Deepest first, so removing a parent never invalidates an entry still in the list.
            foreach (var go in found.OrderByDescending(g => Depth(g.transform)))
                Object.DestroyImmediate(go);

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            log.Add("  scene saved.");
        }

        log.Add(DescribeRemainingPhysicsFaults(scene));
        Debug.Log(string.Join("\n", log));
    }

    /// <summary>
    /// Depth-first, but it does not descend into something it has already matched: the whole
    /// instance goes, and listing its children as separate hits would only be noise.
    /// </summary>
    private static void Collect(Transform t, List<GameObject> found)
    {
        if (IsJunk(t.name)) { found.Add(t.gameObject); return; }
        for (int i = 0; i < t.childCount; i++) Collect(t.GetChild(i), found);
    }

    private static bool IsJunk(string name)
    {
        string bare = BaseName(name);
        foreach (var junk in JunkNames)
            if (string.Equals(bare, junk, System.StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static string BaseName(string name)
    {
        string s = name.Trim();
        if (s.EndsWith("(Clone)")) s = s.Substring(0, s.Length - "(Clone)".Length).TrimEnd();

        // Unity's duplicate suffix: "Thing (2)".
        int open = s.LastIndexOf(" (", System.StringComparison.Ordinal);
        if (open > 0 && s.EndsWith(")"))
        {
            string inner = s.Substring(open + 2, s.Length - open - 3);
            if (inner.Length > 0 && inner.All(char.IsDigit)) s = s.Substring(0, open);
        }
        return s.Trim();
    }

    /// <summary>
    /// The specific combination PhysX rejects, reported whatever its name is - so a future import
    /// that brings the same fault under a different name is still caught.
    /// </summary>
    private static string DescribeRemainingPhysicsFaults(Scene scene)
    {
        var offenders = new List<string>();

        foreach (var body in Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (body.gameObject.scene != scene || body.isKinematic) continue;

            foreach (var collider in body.GetComponentsInChildren<MeshCollider>(true))
            {
                if (collider.convex || collider.sharedMesh == null) continue;
                offenders.Add(Path(collider.transform));
                break;
            }
        }

        if (offenders.Count == 0)
            return "  no concave MeshCollider left on a dynamic Rigidbody";

        return $"  STILL BROKEN - concave MeshCollider on a dynamic Rigidbody ({offenders.Count}):\n" +
               string.Join("\n", offenders.Take(10).Select(p => "      " + p)) +
               "\n      PhysX logs this every physics step; with Error Pause on it halts play.";
    }

    private static int Depth(Transform t)
    {
        int d = 0;
        for (var p = t.parent; p != null; p = p.parent) d++;
        return d;
    }

    private static string Path(Transform t)
    {
        var parts = new List<string>();
        for (var p = t; p != null; p = p.parent) parts.Add(p.name);
        parts.Reverse();
        return string.Join("/", parts);
    }

    private static string ScenePath(string sceneName)
    {
        foreach (string guid in AssetDatabase.FindAssets($"t:Scene {sceneName}"))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (System.IO.Path.GetFileNameWithoutExtension(path) == sceneName) return path;
        }
        return null;
    }
}
