using UnityEngine;

/// <summary>
/// One scale for the IMGUI overlays (driver label, ArduPilot monitor, F8 ROS 2 panel), so they
/// shrink with the window the way the uGUI canvas does instead of covering a small window.
/// Reference 1920x1080, the canvas' own reference resolution; never scales up, never below 0.5.
///
/// Every overlay that stacks on another must apply it - their Bottom / PanelBottom values are in the
/// scaled space and only line up when all of them use the same matrix.
/// </summary>
public static class UiScale
{
    public static float Factor => Mathf.Clamp(Mathf.Min(Screen.width / 1920f, Screen.height / 1080f), 0.5f, 1f);

    /// <summary>Call first thing in OnGUI.</summary>
    public static void Apply() => GUI.matrix = Matrix4x4.Scale(new Vector3(Factor, Factor, 1f));
}
