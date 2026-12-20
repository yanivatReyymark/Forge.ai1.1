using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Turns the project into lobby + maps.
///
/// The lobby owns the simulation rig (NetworkManager, Scripts, Canvas, EventSystem) and is the
/// only scene in git. Maps are the scenes under Assets/Scenes - heavy, local-only - and Launch
/// loads the chosen one additively (see MapLoader).
///
/// A map that still carries its own copy of the rig cannot sit next to the lobby: two
/// SimulationSchedulers step physics twice a frame, and two NetworkManagers fight over the
/// session. "Convert Map Scenes" switches each of those root objects off, in place, rather than
/// deleting them. Inactive means none of it ever Awakes, so it is inert beside the lobby - and
/// switching them back on restores a scene that can be opened and driven on its own.
///
/// In place, not grouped under one inactive parent: Netcode forbids a nested NetworkManager and
/// raises an "Invalid Nested NetworkManager" dialog whose Auto-Fix moves it back to the root -
/// active - which is exactly the duplicate this tool exists to prevent.
/// </summary>
public static class LobbySetup
{
    public const string LobbyPath = "Assets/_Project/Scenes/Lobby.unity";

    /// <summary>Name prefix of a map's switched-off rig roots, so they are easy to find in the hierarchy.</summary>
    public const string StandalonePrefix = "[standalone] ";

    /// <summary>The grouping root used by the first version of this tool. Undone on sight.</summary>
    private const string LegacyParkedRigName = "__StandaloneRig (inactive)";

    /// <summary>Opening a scene this big takes minutes and a lot of memory; batch runs skip it.</summary>
    private const long BatchSizeLimit = 2L * 1024 * 1024 * 1024;

    // ---------------------------------------------------------------------------------------
    // Lobby
    // ---------------------------------------------------------------------------------------

    [MenuItem("Tools/Scene/Lobby/1. Set Up Lobby Scene", priority = 140)]
    private static void SetUpLobby()
    {
        if (!Ready()) return;
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

        var log = new List<string> { "[Lobby] set up" };

        string path = LocateLobby(log);
        if (path == null)
        {
            Debug.LogError("[Lobby] No scene named 'Lobby' found. Create it (a scene holding NetworkManager, " +
                           "Scripts, Canvas and EventSystem) and run this again.");
            return;
        }

        var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);

        // Spawn points belong to maps. One left in the lobby would be found when a map has none,
        // and the vehicle would start at a lobby coordinate with no ground under it.
        foreach (var spawn in Object.FindObjectsByType<VehicleSpawnPoint>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (spawn.gameObject.scene != scene) continue;
            var go = spawn.gameObject;
            bool onlySpawn = go.GetComponents<Component>().Length == 2 && go.transform.childCount == 0;
            log.Add($"  removed spawn point '{go.name}' (spawn points belong to maps)");
            if (onlySpawn) Object.DestroyImmediate(go); else Object.DestroyImmediate(spawn);
        }

        // Scene management off in the data as well as in code (NetworkUIController sets it before
        // starting): maps are loaded from the folder, not the build list, and Netcode's client
        // synchronisation looks scenes up by build-list hash.
        var managers = Object.FindObjectsByType<Unity.Netcode.NetworkManager>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                             .Where(m => m.gameObject.scene == scene).ToList();
        foreach (var manager in managers)
        {
            var so = new SerializedObject(manager);
            var prop = so.FindProperty("NetworkConfig.EnableSceneManagement");
            if (prop != null && prop.boolValue)
            {
                prop.boolValue = false;
                so.ApplyModifiedPropertiesWithoutUndo();
                log.Add($"  '{manager.name.Trim()}': Enable Scene Management -> off");
            }
        }

        log.Add(Check(scene, "NetworkManager", managers.Count));
        log.Add(Check(scene, "SimulationScheduler", Count<SimulationScheduler>(scene)));
        log.Add(Check(scene, "NetworkUIController", Count<NetworkUIController>(scene)));
        log.Add(Check(scene, "EventSystem", Count<UnityEngine.EventSystems.EventSystem>(scene)));

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);

        // The lobby is what the player opens first.
        var list = EditorBuildSettings.scenes
            .Where(s => !EnvironmentCatalog.IsLobby(s.path))
            .ToList();
        list.Insert(0, new EditorBuildSettingsScene(LobbyPath, true));
        EditorBuildSettings.scenes = list.ToArray();
        log.Add("  Build Settings: Lobby is scene 0");

        log.Add("  saved. Press Play from the lobby; maps are listed from " + EnvironmentCatalog.MapsFolder + ".");
        Debug.Log(string.Join("\n", log));
    }

    /// <summary>
    /// Finds the lobby and moves it to <see cref="LobbyPath"/> if it is anywhere else. Assets/Scenes
    /// is the maps folder - kept out of git as a whole - so a lobby left there would never be
    /// committed. MoveAsset keeps the GUID, so nothing that references the scene breaks.
    /// </summary>
    private static string LocateLobby(List<string> log)
    {
        if (File.Exists(LobbyPath)) return LobbyPath;

        string found = AssetDatabase.FindAssets("t:Scene " + EnvironmentCatalog.LobbySceneName)
            .Select(AssetDatabase.GUIDToAssetPath)
            .FirstOrDefault(EnvironmentCatalog.IsLobby);
        if (found == null) return null;

        // Never move a scene that is open.
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        string dir = Path.GetDirectoryName(LobbyPath).Replace('\\', '/');
        if (!AssetDatabase.IsValidFolder(dir))
            AssetDatabase.CreateFolder(Path.GetDirectoryName(dir).Replace('\\', '/'), Path.GetFileName(dir));

        string error = AssetDatabase.MoveAsset(found, LobbyPath);
        if (!string.IsNullOrEmpty(error))
        {
            Debug.LogError($"[Lobby] Could not move {found} -> {LobbyPath}: {error}");
            return null;
        }

        log.Add($"  moved {found} -> {LobbyPath} (Assets/Scenes is the maps folder, not in git)");
        return LobbyPath;
    }

    private static string Check(Scene scene, string what, int count) =>
        count == 1 ? $"  {what}: ok"
                   : $"  {what}: {count} found - expected exactly 1" + (count == 0 ? " (MISSING)" : "");

    private static int Count<T>(Scene scene) where T : Component =>
        Object.FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None)
              .Count(c => c.gameObject.scene == scene);

    // ---------------------------------------------------------------------------------------
    // Maps
    // ---------------------------------------------------------------------------------------

    [MenuItem("Tools/Scene/Lobby/2. Convert Map Scenes/Current scene", priority = 141)]
    private static void ConvertCurrent()
    {
        if (!Ready()) return;
        var scene = EditorSceneManager.GetActiveScene();
        Debug.Log($"[Lobby] {scene.name}\n{ConvertMap(scene, save: true)}");
    }

    [MenuItem("Tools/Scene/Lobby/2. Convert Map Scenes/All map scenes", priority = 142)]
    private static void ConvertAll()
    {
        if (!Ready()) return;
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

        string reopen = EditorSceneManager.GetActiveScene().path;
        var log = new List<string> { $"[Lobby] converting map scenes under {EnvironmentCatalog.MapsFolder}" };

        EnvironmentCatalog.Refresh();
        foreach (var map in EnvironmentCatalog.Environments)
        {
            long size = new FileInfo(map.ScenePath).Length;
            if (size > BatchSizeLimit)
            {
                log.Add($"  {map.SceneName}: SKIPPED - {size / (1024 * 1024)} MB. Slim it first, or open it and " +
                        "run '2. Convert Map Scenes / Current scene'.");
                continue;
            }

            var scene = EditorSceneManager.OpenScene(map.ScenePath, OpenSceneMode.Single);
            log.Add($"  {map.SceneName}:\n{ConvertMap(scene, save: true)}");
        }

        if (!string.IsNullOrEmpty(reopen) && File.Exists(reopen))
            EditorSceneManager.OpenScene(reopen, OpenSceneMode.Single);

        Debug.Log(string.Join("\n", log));
    }

    /// <summary>
    /// Parks the scene's rig and makes sure its spawn point is a real VehicleSpawnPoint.
    /// Idempotent. Shared with EnvironmentPreparer, which used to copy the rig *into* every
    /// imported scene and now does this instead.
    /// </summary>
    public static string ConvertMap(Scene scene, bool save)
    {
        if (EnvironmentCatalog.IsLobby(scene.path))
            return "    this is the lobby - it keeps its rig. Nothing done.";

        var lines = new List<string> { ParkRig(scene, dryRun: !save), EnsureSpawnPoint(scene, dryRun: !save) };

        if (save)
        {
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            lines.Add("    saved.");
        }
        return string.Join("\n", lines);
    }

    public static string ParkRig(Scene scene, bool dryRun)
    {
        var notes = new List<string>();

        // Undo the first version's grouping root: Netcode rejects a NetworkManager nested under it.
        var legacy = scene.GetRootGameObjects().FirstOrDefault(r => r.name == LegacyParkedRigName);
        if (legacy != null)
        {
            if (dryRun) notes.Add($"would ungroup '{LegacyParkedRigName}'");
            else
            {
                foreach (var child in legacy.transform.Cast<Transform>().ToList())
                {
                    child.gameObject.SetActive(false);   // it was inert under the parent; keep it inert at the root
                    child.SetParent(null, true);
                    SceneManager.MoveGameObjectToScene(child.gameObject, scene);
                }
                Object.DestroyImmediate(legacy);
                notes.Add($"ungrouped '{LegacyParkedRigName}' (Netcode forbids a nested NetworkManager)");
            }
        }

        var rig = scene.GetRootGameObjects().Where(r => r.activeSelf && IsRig(r)).ToList();

        if (rig.Count == 0)
        {
            notes.Add("none active (already a map scene)");
            return "    rig: " + string.Join("; ", notes);
        }

        string names = string.Join(", ", rig.Select(r => r.name.Trim()));
        if (dryRun)
        {
            notes.Add($"would switch off {names}");
            return "    rig: " + string.Join("; ", notes);
        }

        // A spawn point that came in as part of the rig is map data - it must stay active.
        foreach (var r in rig)
            foreach (var spawn in r.GetComponentsInChildren<VehicleSpawnPoint>(true))
            {
                spawn.transform.SetParent(null, true);
                SceneManager.MoveGameObjectToScene(spawn.gameObject, scene);
                spawn.gameObject.SetActive(true);
            }

        foreach (var r in rig)
        {
            r.SetActive(false);
            if (!r.name.StartsWith(StandalonePrefix)) r.name = StandalonePrefix + r.name.Trim();
        }

        notes.Add($"switched off {names} in place, renamed '{StandalonePrefix}...' " +
                  "(switch them on to drive this scene standalone)");
        return "    rig: " + string.Join("; ", notes);
    }

    private static bool IsRig(GameObject root) =>
        root.GetComponentInChildren<Unity.Netcode.NetworkManager>(true) != null ||
        root.GetComponentInChildren<SimulationScheduler>(true) != null ||
        root.GetComponentInChildren<NetworkUIController>(true) != null ||
        root.GetComponentInChildren<MainCanvas>(true) != null ||
        root.GetComponentInChildren<UnityEngine.EventSystems.EventSystem>(true) != null;

    private static string EnsureSpawnPoint(Scene scene, bool dryRun)
    {
        var points = Object.FindObjectsByType<VehicleSpawnPoint>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                           .Where(p => p.gameObject.scene == scene).ToList();
        if (points.Count > 0)
            return $"    spawn point: ok at {points[0].transform.position}";

        // A root named like a spawn point but without the component is invisible to
        // VehicleSpawnPoint.Find - EnvironmentPreparer used to create exactly that.
        var named = scene.GetRootGameObjects().FirstOrDefault(r => r.name == "Vehicle Spawn Point");
        if (named != null)
        {
            if (!dryRun) named.AddComponent<VehicleSpawnPoint>();
            return $"    spawn point: {(dryRun ? "would add" : "added")} VehicleSpawnPoint component to '{named.name}'";
        }

        return "    spawn point: NONE - run Tools > Scene > Place Spawn On Road > Current scene. " +
               "Until then the vehicle uses the prefab's own fallback position.";
    }

    private static bool Ready()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogError("[Lobby] Exit play mode first.");
            return false;
        }
        return true;
    }
}
