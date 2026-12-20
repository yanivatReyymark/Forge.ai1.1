using System;
using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Loads a map additively next to the lobby and makes it the active scene.
///
/// The lobby owns everything that is not the environment: NetworkManager, the Scripts object
/// (SimulationScheduler, replay, physics config), the Canvas and the EventSystem. A map contributes
/// only geometry, lighting volumes and its Vehicle Spawn Point. Making the map the *active* scene
/// matters for three things: Netcode instantiates the player vehicle into the active scene,
/// <see cref="VehicleSpawnPoint.Find"/> prefers the active scene's spawn point, and the lighting
/// settings come from the active scene.
///
/// This is the single place that knows how a map gets into memory, so the move to asset bundles
/// (needed for maps that are not built into the player) is a change to <see cref="BeginLoad"/> only.
/// </summary>
public static class MapLoader
{
    /// <summary>The map currently loaded by this class, or an invalid scene.</summary>
    public static Scene Current { get; private set; }

    /// <summary>
    /// Loads <paramref name="map"/> (unloading a different map loaded earlier), then reports
    /// through exactly one of the callbacks. Run it as a coroutine.
    /// </summary>
    public static IEnumerator Load(EnvironmentCatalog.Environment map,
                                   Action<float> onProgress,
                                   Action onLoaded,
                                   Action<string> onFailed)
    {
        // Same map as last time (e.g. a Launch that failed on the network side and is being
        // retried): keep it. Reloading a multi-GB scene to get the same scene back costs minutes.
        if (Current.IsValid() && Current.isLoaded && Current.path == map.ScenePath)
        {
            SceneManager.SetActiveScene(Current);
            onLoaded?.Invoke();
            yield break;
        }

        if (Current.IsValid() && Current.isLoaded)
        {
            var unload = SceneManager.UnloadSceneAsync(Current);
            while (unload != null && !unload.isDone) yield return null;
            Current = default;
        }

        AsyncOperation op = BeginLoad(map, out string error);
        if (op == null)
        {
            onFailed?.Invoke(error);
            yield break;
        }

        while (!op.isDone)
        {
            onProgress?.Invoke(Mathf.Clamp01(op.progress / 0.9f));
            yield return null;
        }

        var scene = SceneManager.GetSceneByPath(map.ScenePath);
        if (!scene.IsValid() || !scene.isLoaded)
        {
            onFailed?.Invoke($"'{map.SceneName}' did not finish loading.");
            yield break;
        }

        Current = scene;

        string rigProblem = CheckForDuplicateRig(scene);
        if (rigProblem != null)
        {
            var unload = SceneManager.UnloadSceneAsync(scene);
            while (unload != null && !unload.isDone) yield return null;
            Current = default;
            onFailed?.Invoke(rigProblem);
            yield break;
        }

        SceneManager.SetActiveScene(scene);
        onProgress?.Invoke(1f);
        onLoaded?.Invoke();
    }

    /// <summary>
    /// Editor: straight from the folder by path - the map does not have to be in Build Settings,
    /// which is what lets maps stay out of git and out of the build list.
    /// Player: from the build list, until maps move to asset bundles.
    /// </summary>
    private static AsyncOperation BeginLoad(EnvironmentCatalog.Environment map, out string error)
    {
        error = null;
#if UNITY_EDITOR
        var parameters = new LoadSceneParameters(LoadSceneMode.Additive);
        var op = UnityEditor.SceneManagement.EditorSceneManager.LoadSceneAsyncInPlayMode(map.ScenePath, parameters);
        if (op == null) error = $"Could not load '{map.ScenePath}'. Is the file still there?";
        return op;
#else
        if (!EnvironmentCatalog.IsInBuildSettings(map.SceneName))
        {
            error = $"'{map.SceneName}' is not part of this build.\n\n" +
                    "Maps are loaded from the build list until asset-bundle loading exists. " +
                    "Add the scene in File > Build Profiles and rebuild.";
            return null;
        }
        var op = SceneManager.LoadSceneAsync(map.ScenePath, LoadSceneMode.Additive);
        if (op == null) error = $"Could not load '{map.SceneName}'.";
        return op;
#endif
    }

    /// <summary>
    /// A map that still carries its own copy of the rig cannot run beside the lobby: its
    /// SimulationScheduler would step physics a second time every frame and take over the
    /// singleton, and a second NetworkManager / NetworkUIController fight over the session.
    /// By the time this runs their Awake has already happened, so the only safe answer is to
    /// refuse and say which tool fixes the scene. Extra EventSystems are merely noisy, so those
    /// are just switched off.
    /// </summary>
    private static string CheckForDuplicateRig(Scene scene)
    {
        string offenders = null;

        foreach (var root in scene.GetRootGameObjects())
        {
            if (!root.activeInHierarchy) continue;

            foreach (var es in root.GetComponentsInChildren<UnityEngine.EventSystems.EventSystem>(false))
                es.enabled = false;

            if (root.GetComponentInChildren<Unity.Netcode.NetworkManager>(false) != null ||
                root.GetComponentInChildren<SimulationScheduler>(false) != null ||
                root.GetComponentInChildren<NetworkUIController>(false) != null)
            {
                offenders = offenders == null ? root.name : offenders + ", " + root.name;
            }
        }

        if (offenders == null) return null;

        return $"'{scene.name}' still contains its own simulation rig ({offenders}).\n\n" +
               "Stop Play, then run Tools > Scene > Lobby > Convert Map Scenes on it. " +
               "Restart Play afterwards - the duplicate rig has already disturbed this session.";
    }
}
