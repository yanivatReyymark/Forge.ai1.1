using System;
using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Opens the two sensor viewers already set up for Forge (the FOXGLOVE and VELOVIEW buttons).
///
/// VeloView is started with Docs/forge_veloview.py, which opens the live LiDAR stream with Forge's
/// calibration. Foxglove gets its bridge started first (hidden, closed again with Forge) and is then
/// opened through its own link, already connected. Foxglove has no way to hand it a layout file, so the
/// layout is imported once by hand; after that it opens with the layout last used.
/// </summary>
public static class ViewerLauncher
{
    private const int BridgePort = 8765;
    private const string FoxgloveLink = "foxglove://open?ds=foxglove-websocket&ds.url=ws://localhost:8765";
    private const string FoxgloveDownload = "https://foxglove.dev/download";

    private static Process _bridge;

    // ---- VeloView ---------------------------------------------------------------------------------

    /// <returns>null when it was started, else a short message for the button.</returns>
    public static string OpenVeloView()
    {
        // A second one could not listen on the LiDAR port.
        if (Process.GetProcessesByName("VeloView").Length > 0) return "ALREADY OPEN";

        string exe = FindVeloView();
        if (exe == null) return Fail("VELOVIEW NOT FOUND", "VeloView.exe is neither in the package nor under Program Files.");
        string script = FindFile("forge_veloview.py"), calibration = FindFile("Forge_LiDAR_VeloView.xml");
        if (script == null || calibration == null)
            return Fail("SETUP FILES MISSING", "forge_veloview.py / Forge_LiDAR_VeloView.xml not found.");

        try
        {
            var start = new ProcessStartInfo(exe, $"--script=\"{script.Replace('\\', '/')}\"")
            {
                WorkingDirectory = Path.GetDirectoryName(exe),
                UseShellExecute = false,               // needed to pass the variable
            };
            start.EnvironmentVariables["FORGE_VELOVIEW_CALIBRATION"] = calibration;
            Process.Start(start);
            Debug.Log($"[ViewerLauncher] Started {exe} with {calibration}");
            return null;
        }
        catch (Exception e) { return Fail("COULD NOT START", $"{exe}: {e.Message}"); }
    }

    private static string FindVeloView()
    {
        string packaged = Path.GetFullPath(Path.Combine(AppFolder, "..", "VeloView", "bin", "VeloView.exe"));
        if (File.Exists(packaged)) return packaged;
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!Directory.Exists(programs)) return null;
        return Directory.GetDirectories(programs, "VeloView*")
                        .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
                        .Select(d => Path.Combine(d, "bin", "VeloView.exe"))
                        .FirstOrDefault(File.Exists);
    }

    // ---- Foxglove ---------------------------------------------------------------------------------

    /// <summary>Starts the bridge if needed, waits until it answers, then opens Foxglove on it.</summary>
    /// <param name="driving">A session is running, so the ROS 2 switch is already decided.</param>
    /// <param name="say">Shows a short message on the button.</param>
    public static IEnumerator OpenFoxglove(bool driving, Action<string> say)
    {
        if (driving && !Ros2Config.Enabled)
        {
            say(Fail("ROS 2 OUTPUT IS OFF", "Foxglove shows ROS 2 topics - switch ROS 2 OUTPUT on in the entry screen."));
            yield break;
        }

        if (!BridgeAnswers())
        {
            string error = StartBridge();
            if (error != null) { say(error); yield break; }
            say("STARTING BRIDGE...");
            float limit = Time.realtimeSinceStartup + 15f;
            while (!BridgeAnswers())
            {
                if (_bridge == null || _bridge.HasExited || Time.realtimeSinceStartup > limit)
                {
                    say(Fail("BRIDGE DID NOT START", "foxglove_bridge.exe gave no answer on port " + BridgePort + "."));
                    yield break;
                }
                yield return new WaitForSecondsRealtime(0.5f);
            }
        }

        try
        {
            Process.Start(new ProcessStartInfo(FoxgloveLink) { UseShellExecute = true });
            Debug.Log("[ViewerLauncher] Opened " + FoxgloveLink);
            say(null);
        }
        catch (Win32Exception)
        {
            // No program registered for foxglove:// - it is not installed, and not ours to ship.
            say(Fail("INSTALL FOXGLOVE", "Foxglove is not installed - opening " + FoxgloveDownload));
            Application.OpenURL(FoxgloveDownload);
        }
        catch (Exception e) { say(Fail("COULD NOT START", e.Message)); }
    }

    private static string StartBridge()
    {
        string folder = new[] { Path.Combine(AppFolder, "..", "FoxgloveBridge"),       // package, or a build under Build
                                 Path.Combine(AppFolder, "Build", "FoxgloveBridge") }   // the Editor
            .Select(p => Path.GetFullPath(p)).FirstOrDefault(f => File.Exists(Path.Combine(f, "bin", "foxglove_bridge.exe")));
        if (folder == null) return Fail("BRIDGE NOT FOUND", "FoxgloveBridge\\bin\\foxglove_bridge.exe is not in the package.");

        string bin = Path.Combine(folder, "bin");
        string system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        // The same environment as "Start Foxglove Bridge.bat".
        var start = new ProcessStartInfo(Path.Combine(bin, "foxglove_bridge.exe"),
            $"--ros-args -p port:={BridgePort} -p address:=127.0.0.1")
        {
            WorkingDirectory = bin,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.EnvironmentVariables["PATH"] = bin + ";" + system + ";" + Path.GetDirectoryName(system);
        start.EnvironmentVariables["AMENT_PREFIX_PATH"] = folder;
        start.EnvironmentVariables["RMW_IMPLEMENTATION"] = "rmw_fastrtps_cpp";
        try
        {
            _bridge = Process.Start(start);
            Debug.Log("[ViewerLauncher] Started the Foxglove bridge from " + folder);
            return null;
        }
        catch (Exception e) { return Fail("BRIDGE DID NOT START", e.Message); }
    }

    private static bool BridgeAnswers()
    {
        try
        {
            using (var client = new TcpClient())
                return client.ConnectAsync("127.0.0.1", BridgePort).Wait(150) && client.Connected;
        }
        catch (Exception) { return false; }
    }

    private static void StopBridge()
    {
        if (_bridge == null) return;
        try { if (!_bridge.HasExited) _bridge.Kill(); } catch (Exception) { /* already gone */ }
        _bridge.Dispose();
        _bridge = null;
    }

    // ---- shared -----------------------------------------------------------------------------------

    /// <summary>The folder of the exe; in the Editor, the project folder.</summary>
    private static string AppFolder => Path.GetFullPath(Path.Combine(Application.dataPath, ".."));

    /// <summary>The package's Docs, else beside the exe (BuildTool), else the project's Docs.</summary>
    private static string FindFile(string name) =>
        new[] { Path.Combine(AppFolder, "..", "Docs", name), Path.Combine(AppFolder, name), Path.Combine(AppFolder, "Docs", name) }
            .Select(p => Path.GetFullPath(p)).FirstOrDefault(File.Exists);

    private static string Fail(string message, string detail)
    {
        Debug.LogWarning($"[ViewerLauncher] {message} - {detail}");
        return message;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Init()
    {
        Application.quitting -= StopBridge;
        Application.quitting += StopBridge;
    }
}
