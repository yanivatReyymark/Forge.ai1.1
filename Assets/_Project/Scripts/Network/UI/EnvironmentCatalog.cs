using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// The environments (maps) the operator can pick from in the lobby.
///
/// There is no list to maintain: a map is any scene under <see cref="MapsFolder"/> other than the
/// lobby. Maps are large, local-only and deliberately not in git, so a hand-kept list would always
/// be naming scenes that some machine does not have. Drop a scene into the folder and it appears.
///
/// Where the list comes from depends on how the application is running, because a build cannot
/// look inside a folder:
///   - Editor: the folder itself, via the AssetDatabase. No Build Settings entry needed.
///   - Build:  the Build Settings scenes whose path is under the folder.
///   - Later:  asset bundles. <see cref="MapLoader"/> is the one place that would change.
/// </summary>
public static class EnvironmentCatalog
{
    /// <summary>Every scene in here, except the lobby, is offered as a map.</summary>
    public const string MapsFolder = "Assets/Scenes";

    /// <summary>The scene that owns the rig. Never listed as a map, wherever it lives.</summary>
    public const string LobbySceneName = "Lobby";

    public readonly struct Environment
    {
        public readonly string DisplayName;
        public readonly string SceneName;
        public readonly string ScenePath;

        public Environment(string displayName, string sceneName, string scenePath)
        {
            DisplayName = displayName;
            SceneName = sceneName;
            ScenePath = scenePath;
        }
    }

    private static List<Environment> _all;

    public static IReadOnlyList<Environment> Environments
    {
        get
        {
            if (_all == null) Refresh();
            return _all;
        }
    }

    public static IEnumerable<string> DisplayNames => Environments.Select(e => e.DisplayName);

    /// <summary>Re-reads the folder (Editor) or the build list (player). Cheap; the lobby calls it on Start.</summary>
    public static void Refresh()
    {
        var paths = new List<string>();

#if UNITY_EDITOR
        if (UnityEditor.AssetDatabase.IsValidFolder(MapsFolder))
        {
            foreach (string guid in UnityEditor.AssetDatabase.FindAssets("t:Scene", new[] { MapsFolder }))
                paths.Add(UnityEditor.AssetDatabase.GUIDToAssetPath(guid));
        }
#else
        for (int i = 0; i < SceneManager.sceneCountInBuildSettings; i++)
        {
            string path = SceneUtility.GetScenePathByBuildIndex(i);
            if (path.StartsWith(MapsFolder + "/")) paths.Add(path);
        }
#endif

        _all = paths
            .Where(p => !IsLobby(p))
            .Distinct()
            .OrderBy(p => System.IO.Path.GetFileNameWithoutExtension(p), System.StringComparer.OrdinalIgnoreCase)
            .Select(p =>
            {
                string name = System.IO.Path.GetFileNameWithoutExtension(p);
                return new Environment(name, name, p);
            })
            .ToList();
    }

    public static int IndexOf(string sceneName)
    {
        var all = Environments;
        for (int i = 0; i < all.Count; i++)
            if (all[i].SceneName == sceneName) return i;
        return -1;
    }

    public static bool IsLobby(string scenePathOrName) =>
        System.IO.Path.GetFileNameWithoutExtension(scenePathOrName) == LobbySceneName;

    /// <summary>
    /// Walks the build list rather than asking Application.CanStreamedLevelBeLoaded, which returns
    /// false in the Editor even for scenes that are in Build Settings and load fine - it answers a
    /// question about streamed/bundled levels, not about the build list.
    /// </summary>
    public static bool IsInBuildSettings(string sceneName)
    {
        for (int i = 0; i < SceneManager.sceneCountInBuildSettings; i++)
        {
            string path = SceneUtility.GetScenePathByBuildIndex(i);
            if (System.IO.Path.GetFileNameWithoutExtension(path) == sceneName) return true;
        }
        return false;
    }
}
