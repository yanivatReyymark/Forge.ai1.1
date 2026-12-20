using UnityEngine;

/// <summary>
/// One switch that holds every camera's mouse look still while something else needs the pointer.
///
/// It exists because disabling a camera controller directly does not stick:
/// <see cref="CinemachineUIInputBlocker"/> re-enables <c>CinemachineInputAxisController</c> every
/// frame from its own Update, so an external component that switched it off is overruled on the
/// next frame. Both camera paths therefore ask this gate instead, and whoever wants the pointer
/// raises it.
///
/// Counted rather than a plain bool: two things can want the pointer at once (the teleport overlay
/// and, later, anything else), and with a bool whichever released first would hand the camera back
/// while the other was still placing.
/// </summary>
public static class CameraInputGate
{
    private static int _holds;

    /// <summary>True while any caller is holding the pointer for its own use.</summary>
    public static bool Suppressed => _holds > 0;

    public static void Acquire() => _holds++;

    public static void Release() => _holds = Mathf.Max(0, _holds - 1);

    /// <summary>
    /// Drops every hold. For a caller that cannot be sure it released - a component destroyed by a
    /// scene load mid-placement, say - so the camera can never be left permanently frozen.
    /// </summary>
    public static void ReleaseAll() => _holds = 0;
}
