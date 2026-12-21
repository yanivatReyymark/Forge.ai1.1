using System;
using System.IO;
using ROS2;
using UnityEngine;

/// <summary>
/// Central switch for the ROS 2 layer.
///
/// <para>
/// ROS2UnityComponent.CreateNode() calls straight into native rcl_node_init. When the
/// middleware cannot be initialised that call takes the whole process down, and a managed
/// try/catch cannot recover from a native crash. The only safe way to run without ROS 2 is
/// therefore to never reach CreateNode - which is what <see cref="Enabled"/> guarantees.
/// </para>
///
/// <para>
/// The value is read once from the same runtime config.json that PhysicsConfig uses:
/// <code>{ "physicsFps": 200, "ros2Enabled": 1 }</code>
/// Use 1 to enable and 0 to disable. When the key or the file is missing,
/// <see cref="DefaultEnabled"/> applies.
/// </para>
/// </summary>
public static class Ros2Config
{
    /// <summary>Applies when config.json has no "ros2Enabled" key. Flip to true to bring ROS 2 back.</summary>
    private const bool DefaultEnabled = false;

    private static bool? _enabled;
    private static bool? _sessionOverride;

    /// <summary>
    /// Whether ROS 2 is on for this session: the lobby's choice if it made one, else config.json.
    /// </summary>
    public static bool Enabled => _sessionOverride ?? ConfigEnabled;

    /// <summary>What config.json (or the built-in default) says, ignoring the lobby.</summary>
    public static bool ConfigEnabled
    {
        get
        {
            if (!_enabled.HasValue)
                _enabled = LoadEnabled();

            return _enabled.Value;
        }
    }

    /// <summary>
    /// Set by the lobby just before Launch. Must happen before any sensor asks for a node - they do
    /// so in Start, after the vehicle spawns, which is after Launch.
    /// </summary>
    public static void SetSessionOverride(bool enabled)
    {
        _sessionOverride = enabled;
        Debug.Log($"[Ros2Config] ROS 2 {(enabled ? "enabled" : "disabled")} for this session by the lobby.");
    }

    /// <summary>
    /// Creates a ROS 2 node, or returns null when ROS 2 is disabled or not ready.
    /// Callers must treat null as "publishing is off" rather than as an error.
    /// </summary>
    public static ROS2Node TryCreateNode(string name)
    {
        if (!Enabled)
        {
            Debug.Log($"[Ros2Config] ROS 2 disabled - skipping node '{name}'.");
            return null;
        }

        var unity = UnityEngine.Object.FindAnyObjectByType<ROS2UnityComponent>();
        if (unity == null)
        {
            Debug.LogWarning($"[Ros2Config] No ROS2UnityComponent in the scene - skipping node '{name}'.");
            return null;
        }

        // Ok() is the guard ros2-for-unity's own examples use before CreateNode.
        if (!unity.Ok())
        {
            Debug.LogWarning($"[Ros2Config] ROS 2 context is not ready - skipping node '{name}'.");
            return null;
        }

        try
        {
            Ros2Trace.Mark($"CreateNode '{name}' ...");
            var node = unity.CreateNode(name);
            Ros2Trace.Mark($"CreateNode '{name}' done");
            return node;
        }
        catch (Exception e)
        {
            Debug.LogError($"[Ros2Config] Failed to create node '{name}': {e.Message}");
            return null;
        }
    }

    private static bool LoadEnabled()
    {
        string path = GetConfigPath();

        if (File.Exists(path))
        {
            try
            {
                var data = JsonUtility.FromJson<ConfigData>(File.ReadAllText(path));
                if (data != null && data.ros2Enabled >= 0)
                {
                    bool enabled = data.ros2Enabled != 0;
                    Debug.Log($"[Ros2Config] ROS 2 {(enabled ? "enabled" : "disabled")} by {path}.");
                    return enabled;
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Ros2Config] Failed to parse {path}: {e.Message}");
            }
        }

        Debug.Log($"[Ros2Config] ROS 2 {(DefaultEnabled ? "enabled" : "disabled")} (built-in default).");
        return DefaultEnabled;
    }

    private static string GetConfigPath()
    {
#if UNITY_EDITOR
        return Path.Combine(Application.dataPath, "..", "Build", "Win64", "config.json");
#else
        return Path.Combine(Application.dataPath, "..", "config.json");
#endif
    }

    [Serializable]
    private class ConfigData
    {
        // -1 means "key absent" - JsonUtility keeps the initialiser when the field is not in the JSON.
        public int ros2Enabled = -1;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Reset() { _enabled = null; _sessionOverride = null; }
}
