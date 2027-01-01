using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// Builds a Windows player into a version-stamped folder, e.g. <c>Build/Forge.ai_v0.10/Forge.ai.exe</c>.
///
/// Why this exists rather than just typing the version into the product name: in Unity the
/// executable is named after <c>PlayerSettings.productName</c>, and that same string is also part of
/// the persistent data path (<c>AppData/LocalLow/&lt;company&gt;/&lt;product&gt;</c>) where PlayerPrefs
/// live. Putting the version in the product name would therefore hand every release a fresh, empty
/// settings folder - the operator's saved recording toggle and rate (<c>SensorLoggingConfig</c>)
/// would silently reset on each version bump. Keeping the product name fixed at "Forge.ai" and
/// stamping the version onto the *output folder* gives a versioned deliverable at no such cost.
///
/// The version comes from <c>PlayerSettings.bundleVersion</c> (Project Settings > Player), which is
/// the single place a version is set - the same value <see cref="BuildVersionUI"/> shows on the
/// entry screen and in the HUD. Bump it there and everything follows.
/// </summary>
public static class BuildTool
{
    private const string OutputRoot = "Build";

    [MenuItem("Tools/Build/Build Windows (versioned folder)")]
    public static void BuildWindows()
    {
        string[] scenes = EditorBuildSettings.scenes
                                             .Where(s => s.enabled)
                                             .Select(s => s.path)
                                             .ToArray();

        if (scenes.Length == 0)
        {
            EditorUtility.DisplayDialog(
                "Build Forge.ai",
                "No scenes are enabled in Build Settings, so the player would have nothing to load.\n\n" +
                "Add the scene you want to ship under File > Build Settings, then run this again.",
                "OK");
            return;
        }

        string product = PlayerSettings.productName;
        string folder = Path.Combine(OutputRoot, $"{product}_v{PlayerSettings.bundleVersion}");
        string exePath = Path.Combine(folder, product + ".exe");

        Directory.CreateDirectory(folder);

        // Ros2ForUnity's post-build step copies these two files with no overwrite and logs an error
        // when they are already there, i.e. on every rebuild into an existing folder.
        string data = Path.Combine(folder, product + "_Data");
        string ros2ForUnity = Path.Combine(data, "metadata_ros2_for_unity.xml");
        if (File.Exists(ros2ForUnity)) File.Delete(ros2ForUnity);
        string ros2cs = Path.Combine(data, "Plugins", "x86_64", "metadata_ros2cs.xml");
        if (File.Exists(ros2cs)) File.Delete(ros2cs);

        var options = new BuildPlayerOptions
        {
            scenes = scenes,
            locationPathName = exePath,
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.None,
        };

        BuildReport report = BuildPipeline.BuildPlayer(options);
        BuildSummary summary = report.summary;

        if (summary.result == BuildResult.Succeeded)
        {
            // The player reads config.json from next to the exe (PhysicsConfig, Ros2Config). The
            // Editor reads Build/Win64/config.json, so that file is the one source - copy it, or a
            // build silently runs with ROS 2 off and physics at the project default.
            const string configSource = "Build/Win64/config.json";
            if (File.Exists(configSource))
                File.Copy(configSource, Path.Combine(folder, "config.json"), true);
            else
                Debug.LogWarning($"[BuildTool] {configSource} not found - the build has no config.json.");

            // Rover tuning the SITL launcher hands to ArduPilot (SitlLauncher / SitlConfig.ForgeParamFile).
            const string paramSource = "Docs/forge_rover.param";
            if (File.Exists(paramSource))
                File.Copy(paramSource, Path.Combine(folder, "forge_rover.param"), true);

            // The PDF the USER GUIDE button opens (UserGuideButton).
            string guide = Path.Combine("Docs", UserGuideButton.FileName);
            if (File.Exists(guide))
                File.Copy(guide, Path.Combine(folder, UserGuideButton.FileName), true);
            else
                Debug.LogWarning($"[BuildTool] {guide} not found - the USER GUIDE button will have nothing to open.");

            // What the VELOVIEW button hands to VeloView (ViewerLauncher).
            foreach (string name in new[] { "forge_veloview.py", "Forge_LiDAR_VeloView.xml" })
                File.Copy(Path.Combine("Docs", name), Path.Combine(folder, name), true);

            Debug.Log($"[BuildTool] Built {exePath} " +
                      $"({summary.totalSize / (1024f * 1024f):F1} MB, {summary.totalTime:mm\\:ss}). " +
                      $"Scenes: {string.Join(", ", scenes.Select(Path.GetFileNameWithoutExtension))}");
            EditorUtility.RevealInFinder(exePath);
        }
        else
        {
            Debug.LogError($"[BuildTool] Build {summary.result} - " +
                           $"{summary.totalErrors} error(s). See the Console above for the cause.");
        }
    }
}
