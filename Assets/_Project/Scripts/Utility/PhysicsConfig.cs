using System.IO;
using UnityEngine;

public class PhysicsConfig : MonoBehaviour
{
    private const int MinFps = 1;
    private const int MaxFps = 2000;

    public int PhysicsFps { get; private set; }

    private void Awake()
    {
        PhysicsFps = Mathf.RoundToInt(1f / Time.fixedDeltaTime);

        int? configFps = LoadFpsFromConfig();
        if (configFps.HasValue)
            ApplyFps(configFps.Value);
    }

    public void SetPhysicsFps(int fps)
    {
        ApplyFps(fps);
    }

    private void ApplyFps(int fps)
    {
        if (fps < MinFps || fps > MaxFps)
        {
            Debug.LogWarning($"[PhysicsConfig] fps {fps} out of range [{MinFps}, {MaxFps}], clamping.");
            fps = Mathf.Clamp(fps, MinFps, MaxFps);
        }

        PhysicsFps = fps;
        Time.fixedDeltaTime = 1f / fps;
    }

    private int? LoadFpsFromConfig()
    {
        string path = GetConfigPath();

        if (!File.Exists(path))
        {
            Debug.LogWarning($"[PhysicsConfig] Config not found at {path}, using project settings default.");
            return null;
        }

        try
        {
            string json = File.ReadAllText(path);
            var data = JsonUtility.FromJson<ConfigData>(json);
            return data.physicsFps;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[PhysicsConfig] Failed to parse config: {e.Message}, using project settings default.");
            return null;
        }
    }

    private static string GetConfigPath()
    {
#if UNITY_EDITOR
        return Path.Combine(Application.dataPath, "..", "Build", "Win64", "config.json");
#else
        return Path.Combine(Application.dataPath, "..", "config.json");
#endif
    }

    [System.Serializable]
    private class ConfigData
    {
        public int physicsFps;
    }
}
