using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

/// <summary>
/// Renders the scene with segmentation colors. An HDRP CustomPassVolume targeting this
/// camera is built at runtime by <see cref="SensorCustomPassSetup"/>; it draws every
/// renderer with the segmentation replacement material.
/// </summary>
[RequireComponent(typeof(HDAdditionalCameraData))]
public class SegmentationCamera : SimulationCamera
{
    private const string PassName = "Segmentation";

    [Header("Rendering")]
    [SerializeField] private Color _backgroundColor = Color.black;
    [Tooltip("Material using Hidden/SegmentationReplacement")]
    [SerializeField] private Material _overrideMaterial;
    [SerializeField] private LayerMask _layerMask = ~0;

    protected override string RenderTextureName => "SegmentationRenderTexture";
    protected override RenderTextureFormat RenderTextureFormat => RenderTextureFormat.ARGB32;
    protected override FilterMode RenderTextureFilterMode => FilterMode.Point;

    protected override void ConfigureCamera()
    {
        _camera.clearFlags = CameraClearFlags.SolidColor;
        _camera.backgroundColor = _backgroundColor;

        SensorCustomPassSetup.Create(_camera, _overrideMaterial, PassName, _layerMask, _backgroundColor);
    }
}
