using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

/// <summary>
/// Renders the scene with NIR reflectance. Albedo textures are modulated by per-object
/// NIR reflectance values. An HDRP CustomPassVolume targeting this camera is built at
/// runtime by <see cref="SensorCustomPassSetup"/>.
/// </summary>
[RequireComponent(typeof(HDAdditionalCameraData))]
public class NIRCamera : SimulationCamera
{
    private const string PassName = "NIR";

    [Header("Rendering")]
    [SerializeField] private Color _backgroundColor = Color.black;
    [Tooltip("Material using Hidden/NIRReplacement")]
    [SerializeField] private Material _overrideMaterial;
    [SerializeField] private LayerMask _layerMask = ~0;

    protected override string RenderTextureName => "NIRRenderTexture";
    protected override RenderTextureFormat RenderTextureFormat => RenderTextureFormat.RGB565;

    protected override void ConfigureCamera()
    {
        _camera.clearFlags = CameraClearFlags.SolidColor;
        _camera.backgroundColor = _backgroundColor;

        SensorCustomPassSetup.Create(_camera, _overrideMaterial, PassName, _layerMask, _backgroundColor);
    }
}
