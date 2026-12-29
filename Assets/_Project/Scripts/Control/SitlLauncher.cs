using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Starts ArduRover SITL - and the ground station the operator picked in the lobby - for an
/// ArduPilot session, so a run is: pick in the lobby, Launch, Arm, F7.
///
/// SITL is started by Forge, not by Mission Planner's Simulation tab: that tab keeps forgetting the
/// "json" model and then runs its own built-in rover, which looks connected in the ground station
/// while nothing reaches Forge. It is started only once the bridge is listening and knows the map's
/// home, and Forge kills it again when the session ends - a SITL left running across a Forge restart
/// reattaches with a clock that jumped backwards.
///
/// MAVLink ports (same for every choice, so either ground station can also be opened by hand):
///   SERIAL0  TCP 5760, no wait          Mission Planner: TCP / 127.0.0.1 / 5760 / CONNECT
///   SERIAL1  UDP client -> 127.0.0.1:14550   QGroundControl connects by itself
/// Working folder is Mission Planner's own sitl\json, so parameters and the mission are shared with
/// SITL runs started any other way (Docs/start_sitl.bat, the Simulation tab).
///
/// Paths come from config.json ("sitlFolder", "missionPlannerExe", "qgcExe") with Windows defaults.
/// </summary>
public static class SitlLauncher
{
    public enum GroundStation { Manual, MissionPlanner, QGC, Both }

    private static Process _sitl;

    public static string Status { get; private set; } = "";

    /// <summary>Call after the role has started. Waits for the bridge and the map's home, then launches.</summary>
    public static IEnumerator Run(GroundStation station)
    {
        if (station == GroundStation.Manual) { Status = "SITL: start it yourself (manual)"; yield break; }

        // The bridge must be listening (it opens UDP 9002 on its first Update after the session is
        // enabled) and must have found the vehicle and the map's Georeference for --home.
        float deadline = Time.realtimeSinceStartup + 20f;
        while (ArduPilotBridge.HomeLocation == null && Time.realtimeSinceStartup < deadline)
            yield return null;

        string home = ArduPilotBridge.HomeLocation;
        if (home == null)
        {
            Status = "SITL not started: this map has no Georeference (no --home)";
            Debug.LogWarning("[SitlLauncher] " + Status + ". Start SITL by hand if you want it anyway.");
            yield break;
        }

        StartSitl(home);

        bool wantQgc = station == GroundStation.QGC || station == GroundStation.Both;
        bool wantMp = station == GroundStation.MissionPlanner || station == GroundStation.Both;

        // QGC first. Both ground stations try to listen on UDP 14550 at startup, and only one can
        // have it - QGC then reports "UDP Link Error ... The address is protected" and stays
        // disconnected. QGC depends on that port; Mission Planner connects over TCP 5760 anyway.
        if (wantQgc)
        {
            if (!wantMp && Process.GetProcessesByName("MissionPlanner").Length > 0)
                Debug.LogWarning("[SitlLauncher] Mission Planner is open and probably holds UDP 14550 - " +
                                 "QGroundControl will not connect until Mission Planner is closed (then restart QGC).");
            bool started = StartGroundStation("QGroundControl", SitlConfig.QgcExe,
                "QGroundControl - connects by itself on UDP 14550");
            if (started && wantMp) yield return new WaitForSecondsRealtime(8f);   // let QGC take the port
        }
        if (wantMp)
            StartGroundStation("MissionPlanner", SitlConfig.MissionPlannerExe,
                "Mission Planner - connect with TCP / 127.0.0.1 / 5760 / CONNECT");
    }

    private static void StartSitl(string home)
    {
        string folder = SitlConfig.SitlFolder;
        string exe = Path.Combine(folder, "ArduRover.exe");
        if (!File.Exists(exe))
        {
            Status = "SITL not started: ArduRover.exe not found in " + folder;
            Debug.LogError("[SitlLauncher] " + Status + " - start Rover once from Mission Planner's Simulation tab so it downloads the firmware, or set \"sitlFolder\" in config.json.");
            return;
        }

        StopSitl();
        KillStray("ArduRover");   // a SITL from another start would keep the ports and talk to Forge

        string work = Path.Combine(folder, "json");
        Directory.CreateDirectory(work);
        // Defaults: the stock SITL rover file, then Forge's tuning for this truck on top of it (a later
        // file wins). rover.parm alone sets 5 m/s cruise at 30 % throttle and 1000-2000 servo ends,
        // which made the truck run the field loop at 4.4 m/s in arcs wider than the loop.
        string defaults = Path.Combine(folder, "default_params", "rover.parm");
        string forge = SitlConfig.ForgeParamFile;
        if (File.Exists(forge)) defaults += "," + forge;
        else Debug.LogWarning("[SitlLauncher] " + forge + " not found - SITL runs on stock rover defaults (5 m/s cruise).");
        string args = $"--model json:127.0.0.1 --speedup 1 --home {home} " +
                      $"--defaults \"{defaults}\" -I0 " +
                      "--serial0 tcp:0 --serial1 udpclient:127.0.0.1:14550";
        try
        {
            _sitl = Process.Start(new ProcessStartInfo(exe, args)
            {
                WorkingDirectory = work,
                UseShellExecute = true,                       // its own console window - close it to stop SITL
                WindowStyle = ProcessWindowStyle.Minimized,
            });
            Status = "SITL started (home " + home + ")";
            Debug.Log($"[SitlLauncher] Started ArduRover SITL: {exe} {args}");
        }
        catch (Exception e)
        {
            Status = "SITL failed to start: " + e.Message;
            Debug.LogError("[SitlLauncher] " + Status);
        }
    }

    /// <returns>true if a new instance was started.</returns>
    private static bool StartGroundStation(string processName, string exe, string note)
    {
        if (Process.GetProcessesByName(processName).Length > 0)
        {
            Debug.Log($"[SitlLauncher] {processName} is already running - not starting another. {note}");
            return false;
        }
        if (!File.Exists(exe))
        {
            Debug.LogError($"[SitlLauncher] {processName} not found at {exe} - set its path in config.json.");
            return false;
        }
        try
        {
            Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = true });
            Debug.Log($"[SitlLauncher] Started {note}");
            return true;
        }
        catch (Exception e) { Debug.LogError($"[SitlLauncher] Could not start {processName}: {e.Message}"); return false; }
    }

    /// <summary>Kills the SITL this session started. Ground stations are left open.</summary>
    public static void StopSitl()
    {
        if (_sitl == null) return;
        try { if (!_sitl.HasExited) _sitl.Kill(); } catch (Exception) { /* already gone */ }
        _sitl.Dispose();
        _sitl = null;
    }

    private static void KillStray(string processName)
    {
        foreach (var p in Process.GetProcessesByName(processName))
        {
            try { p.Kill(); p.WaitForExit(2000); Debug.Log($"[SitlLauncher] Stopped a leftover {processName} (pid {p.Id})."); }
            catch (Exception) { }
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Init()
    {
        Status = "";
        // Fires on quitting a player and on leaving Play mode in the Editor.
        Application.quitting -= StopSitl;
        Application.quitting += StopSitl;
    }
}

/// <summary>Paths for <see cref="SitlLauncher"/>, from config.json, with Windows defaults.</summary>
public static class SitlConfig
{
    private static bool _loaded;
    private static string _sitl, _mp, _qgc;

    public static string SitlFolder { get { Load(); return _sitl; } }
    public static string MissionPlannerExe { get { Load(); return _mp; } }
    public static string QgcExe { get { Load(); return _qgc; } }

    /// <summary>Forge's Rover tuning (Docs/forge_rover.param in the project, next to the exe in a build).</summary>
    public static string ForgeParamFile =>
#if UNITY_EDITOR
        Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Docs", "forge_rover.param"));
#else
        Path.GetFullPath(Path.Combine(Application.dataPath, "..", "forge_rover.param"));
#endif

    private static void Load()
    {
        if (_loaded) return;
        _loaded = true;
        _sitl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mission Planner", "sitl");
        _mp = @"C:\Program Files (x86)\Mission Planner\MissionPlanner.exe";
        _qgc = @"C:\Program Files\QGroundControl\bin\QGroundControl.exe";

#if UNITY_EDITOR
        string path = Path.Combine(Application.dataPath, "..", "Build", "Win64", "config.json");
#else
        string path = Path.Combine(Application.dataPath, "..", "config.json");
#endif
        string baseDir = Path.GetDirectoryName(Path.GetFullPath(path));

        // A user package (Docs/pack_release.ps1) puts SITL, QGC and Mission Planner beside the Forge
        // folder. Found there, they win over the machine-wide defaults with no configuration at all.
        string root = Path.GetFullPath(Path.Combine(baseDir, ".."));
        if (File.Exists(Path.Combine(root, "SITL", "ArduRover.exe"))) _sitl = Path.Combine(root, "SITL");
        if (File.Exists(Path.Combine(root, "QGC", "bin", "QGroundControl.exe"))) _qgc = Path.Combine(root, "QGC", "bin", "QGroundControl.exe");
        if (File.Exists(Path.Combine(root, "MissionPlanner", "MissionPlanner.exe"))) _mp = Path.Combine(root, "MissionPlanner", "MissionPlanner.exe");

        if (!File.Exists(path)) return;
        try
        {
            var d = JsonUtility.FromJson<Data>(File.ReadAllText(path));
            if (d == null) return;
            if (!string.IsNullOrEmpty(d.sitlFolder)) _sitl = Resolve(d.sitlFolder, baseDir);
            if (!string.IsNullOrEmpty(d.missionPlannerExe)) _mp = Resolve(d.missionPlannerExe, baseDir);
            if (!string.IsNullOrEmpty(d.qgcExe)) _qgc = Resolve(d.qgcExe, baseDir);
        }
        catch (Exception e) { Debug.LogWarning($"[SitlConfig] Failed to parse {path}: {e.Message}"); }
    }

    /// <summary>Environment variables expanded; a relative path is taken from config.json's own folder.</summary>
    private static string Resolve(string value, string baseDir)
    {
        string p = Environment.ExpandEnvironmentVariables(value);
        return Path.IsPathRooted(p) ? p : Path.GetFullPath(Path.Combine(baseDir, p));
    }

    [Serializable]
    private class Data { public string sitlFolder, missionPlannerExe, qgcExe; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Reset() { _loaded = false; }
}
