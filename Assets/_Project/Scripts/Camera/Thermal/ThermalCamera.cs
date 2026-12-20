using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

/// <summary>
/// Renders the scene with thermal/infrared coloring. Temperature is mapped to a
/// configurable color palette (LUT). An HDRP CustomPassVolume targeting this camera is
/// built at runtime by <see cref="SensorCustomPassSetup"/>.
/// </summary>
[RequireComponent(typeof(HDAdditionalCameraData))]
public class ThermalCamera : SimulationCamera
{
    private const string PassName = "Thermal";

    [Header("Rendering")]
    [SerializeField] private Color _backgroundColor = Color.black;
    [Tooltip("Material using Hidden/ThermalReplacement")]
    [SerializeField] private Material _overrideMaterial;
    [SerializeField] private LayerMask _layerMask = ~0;

    protected override string RenderTextureName => "ThermalRenderTexture";
    protected override RenderTextureFormat RenderTextureFormat => RenderTextureFormat.ARGB32;

    protected override void ConfigureCamera()
    {
        _camera.clearFlags = CameraClearFlags.SolidColor;
        _camera.backgroundColor = _backgroundColor;

        SensorCustomPassSetup.Create(_camera, _overrideMaterial, PassName, _layerMask, _backgroundColor);
    }
}
