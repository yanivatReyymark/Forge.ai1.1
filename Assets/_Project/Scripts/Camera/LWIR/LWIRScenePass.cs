using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using UnityEngine.Rendering.RendererUtils;

/// <summary>
/// HDRP custom pass that draws the scene's apparent temperature into a FLOAT render texture.
///
/// Why not the camera colour buffer, as the other sensors do: this project's HDRP asset uses an
/// R11G11B10 colour buffer (unsigned float, 6-bit mantissa), which cannot hold a temperature to
/// better than about a kelvin and cannot hold the sky's negative degrees at all. The LWIR sensor
/// is specified at 35 mK, so it draws into its own RGBAFloat target instead and ignores the
/// camera's colour buffer entirely (the camera itself renders into a tiny sink texture).
///
/// Two draws, same split as <see cref="SensorCustomPassSetup"/>: ordinary renderers with a
/// material override, and terrain - on its own layer - with a shader override so the terrain
/// system's splatmap bindings survive.
/// </summary>
[System.Serializable]
public class LWIRScenePass : CustomPass
{
    public RenderTexture target;
    public Material sceneMaterial;
    public string scenePassName = "LWIR";
    public LayerMask geometryMask = ~0;
    public LayerMask terrainMask = 0;
    public Shader terrainShader;
    public float clearTemperatureC = -30f;

    private RTHandle _handle;
    private int _scenePassIndex = -1;
    private int _terrainPassIndex = -1;
    private Material _terrainProbe;

    // Created on first use: ShaderTagId construction is not allowed while Unity is serialising
    // (a static initialiser can run there after a script reload).
    private static ShaderTagId[] s_terrainTags;
    private static ShaderTagId[] TerrainTags => s_terrainTags ??= new[]
    {
        new ShaderTagId("Forward"),
        new ShaderTagId("ForwardOnly"),
        new ShaderTagId("SRPDefaultUnlit"),
    };

    protected override void Setup(ScriptableRenderContext renderContext, CommandBuffer cmd)
    {
        if (target != null)
            _handle = RTHandles.Alloc(target);

        if (sceneMaterial != null)
            _scenePassIndex = sceneMaterial.FindPass(scenePassName);

        if (terrainShader != null)
        {
            _terrainProbe = new Material(terrainShader) { hideFlags = HideFlags.HideAndDontSave };
            _terrainPassIndex = _terrainProbe.FindPass(scenePassName);
        }
    }

    protected override void Execute(CustomPassContext ctx)
    {
        if (_handle == null || sceneMaterial == null || _scenePassIndex < 0)
            return;

        // Clear colour is the background temperature; alpha/other channels are don't-care.
        CoreUtils.SetRenderTarget(ctx.cmd, _handle, ClearFlag.All,
            new Color(clearTemperatureC, 0.95f, 0f, 1f));

        CustomPassUtils.DrawRenderers(ctx, geometryMask, RenderQueueType.AllOpaque,
            sceneMaterial, _scenePassIndex);
        CustomPassUtils.DrawRenderers(ctx, geometryMask, RenderQueueType.AllTransparent,
            sceneMaterial, _scenePassIndex, default, SortingCriteria.CommonTransparent);

        DrawTerrain(ctx);
    }

    private void DrawTerrain(CustomPassContext ctx)
    {
        if (terrainShader == null || terrainMask.value == 0 || _terrainPassIndex < 0)
            return;

        var desc = new RendererListDesc(TerrainTags, ctx.cullingResults, ctx.hdCamera.camera)
        {
            rendererConfiguration = PerObjectData.None,
            renderQueueRange = RenderQueueRange.opaque,
            sortingCriteria = SortingCriteria.CommonOpaque,
            excludeObjectMotionVectors = false,
            layerMask = terrainMask,
            overrideShader = terrainShader,
            overrideShaderPassIndex = _terrainPassIndex,
        };

        RendererList list = ctx.renderContext.CreateRendererList(desc);
        CoreUtils.DrawRendererList(ctx.cmd, list);
    }

    protected override void Cleanup()
    {
        _handle?.Release();
        _handle = null;
        if (_terrainProbe != null)
            Object.DestroyImmediate(_terrainProbe);
    }
}
