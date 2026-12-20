using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

/// <summary>
/// Builds, at runtime, the HDRP CustomPassVolume that draws every renderer with a
/// sensor override material into a single dedicated camera.
///
/// This replaces the URP <c>ScriptableRendererFeature</c> + per-camera renderer index setup:
/// under URP each sensor camera pointed at its own UniversalRendererData whose
/// Opaque/Transparent layer masks were 0 (so the normal scene draw produced nothing) and
/// whose renderer feature did the override-material draw. The HDRP equivalent is
/// a CustomPassVolume in Camera mode plus custom Frame Settings that switch off the
/// normal opaque/transparent/post-process passes.
///
/// It is done in code rather than by placing a CustomPassVolume in the scene because the
/// sensor cameras live inside the network truck prefabs (see Prefabs/Network/*.prefab),
/// which are spawned at runtime by NetworkManager - there is no scene object to drag a
/// Target Camera reference onto.
/// </summary>
public static class SensorCustomPassSetup
{
    private const string TerrainShaderName = "Hidden/TerrainSensorReplacement";

    /// <summary>
    /// Layer holding the Unity Terrain chunks and nothing else. See <see cref="Layers.Terrain"/>.
    /// </summary>
    private const string TerrainLayerName = "Terrain";

    private const string ThermalPassName = "Thermal";
    private const string PaletteLUTName = "_PaletteLUT";
    private static readonly int PaletteLUTId = Shader.PropertyToID(PaletteLUTName);

    // Terrain classes. Terrain cannot carry a MaterialTag, so these constants are the terrain's
    // equivalent of one. They follow MaterialTag's Soil and VegetationLive presets.
    private static readonly Color GroundSegmentationColor = new Color(0.55f, 0.35f, 0.15f, 1f);
    private static readonly Color VegetationSegmentationColor = new Color(0.05f, 0.58f, 0.00f, 1f);
    private const float GroundNIRReflectance = 0.25f;      // Soil
    private const float VegetationNIRReflectance = 0.85f;  // VegetationLive

    // Thermal deliberately departs from MaterialTag's presets, which give Soil and
    // VegetationLive the same 22 C. Identical values make the thermal sensor blind to the
    // ground/vegetation boundary - the terrain came out a single flat grey.
    //
    // On a sunlit dry hillside the two are far apart: bare soil absorbs and re-radiates, while
    // vegetation is cooled by transpiration and typically sits near or below air temperature.
    // A ~10 C separation is what makes the boundary legible to the sensor.
    private const float GroundTemperatureC = 35f;
    private const float VegetationTemperatureC = 24f;

    /// <summary>
    /// Splatmap weight above which a terrain pixel counts as vegetation rather than ground.
    /// </summary>
    private const float VegetationWeightCutoff = 0.5f;

    // NOTE: the sensor backgrounds are NOT the HDRP sky. The scene contains a sky dome mesh
    // (SM_Sky) carrying its own MaterialTag - segmentation colour white, NIR reflectance 0.05,
    // thermal -30 C - so it is drawn by the custom pass like any other tagged geometry. That is
    // why segmentation shows a white background, NIR a black one and thermal a cold blue one:
    // all three are the authored sky class, not a clear-colour artefact. Don't "fix" them here;
    // change the MaterialTag on SM_Sky instead.

    /// <summary>
    /// Creates a CustomPassVolume targeting <paramref name="camera"/> that draws all
    /// geometry with <paramref name="overrideMaterial"/>, and configures the camera's
    /// frame settings so nothing else is rendered into it.
    /// </summary>
    /// <param name="camera">The sensor camera. Must have HDAdditionalCameraData.</param>
    /// <param name="overrideMaterial">Segmentation/NIR/Thermal replacement material.</param>
    /// <param name="passName">
    /// Name of the pass inside the override material's shader (the <c>Name "..."</c>
    /// declaration), e.g. "Segmentation". HDRP resolves it via Material.FindPass.
    /// </param>
    /// <param name="layerMask">Which layers the sensor sees.</param>
    /// <returns>The created volume, or null if setup failed.</returns>
    public static CustomPassVolume Create(
        Camera camera,
        Material overrideMaterial,
        string passName,
        LayerMask layerMask,
        Color backgroundColor)
    {
        if (camera == null)
        {
            Debug.LogError("[SensorCustomPassSetup] Camera is null.");
            return null;
        }

        if (overrideMaterial == null)
        {
            Debug.LogError($"[SensorCustomPassSetup] {camera.name}: no override material assigned. " +
                           "Assign it on the sensor camera component in the prefab.");
            return null;
        }

        if (overrideMaterial.FindPass(passName) < 0)
        {
            Debug.LogError($"[SensorCustomPassSetup] {camera.name}: shader " +
                           $"'{overrideMaterial.shader.name}' has no pass named '{passName}'. " +
                           "Check the Name declaration in the replacement shader.");
            return null;
        }

        ConfigureFrameSettings(camera, backgroundColor);

        // The volume lives on the camera's own GameObject so it is destroyed with it.
        var volume = camera.gameObject.AddComponent<CustomPassVolume>();
        volume.targetCamera = camera;          // Camera mode: runs only for this camera.
        volume.injectionPoint = CustomPassInjectionPoint.BeforeTransparent;
        volume.isGlobal = true;

        // Each pass owns a disjoint slice of the camera's mask: the material-override passes take
        // everything except terrain, the terrain pass takes terrain alone. They previously shared
        // the full mask, and because the terrain pass runs last its shader override was applied to
        // every renderer - objects with no _Control0 sampled 0 and were all repainted as ground,
        // erasing the per-material result. See HANDOFF.md 2.0.
        int terrainMask = TerrainLayerMask();
        LayerMask geometryMask = layerMask & ~terrainMask;

        volume.customPasses.Add(CreatePass(
            $"{camera.name} Opaque", overrideMaterial, passName, geometryMask,
            CustomPass.RenderQueueType.AllOpaque, SortingCriteria.CommonOpaque));

        volume.customPasses.Add(CreatePass(
            $"{camera.name} Transparent", overrideMaterial, passName, geometryMask,
            CustomPass.RenderQueueType.AllTransparent, SortingCriteria.CommonTransparent));

        PublishThermalPalette(camera, overrideMaterial, passName);
        AddTerrainPass(volume, camera, passName, layerMask & terrainMask);

        return volume;
    }

    /// <summary>
    /// Republishes the thermal palette LUT as a global texture, for the terrain pass.
    ///
    /// The palette is a *material* property on ThermalReplacement.shader, which is why ordinary
    /// geometry maps temperature to colour correctly. TerrainSensorReplacement.shader cannot read
    /// it that way - under shader override the terrain keeps HDRP/TerrainLit, the same reason the
    /// class values have to be globals - so it declares <c>_PaletteLUT</c> as a plain uniform.
    /// Nothing ever filled it: Unity substituted its default grey texture and the terrain came back
    /// a flat rgb(128,128,128) at every temperature, while the geometry around it was correctly
    /// coloured. The temperatures were reaching the shader all along; they were being looked up in
    /// a grey palette.
    /// </summary>
    private static void PublishThermalPalette(Camera camera, Material overrideMaterial, string passName)
    {
        if (passName != ThermalPassName)
            return;

        // Material.HasProperty matches on name whatever the declared type, and GetTexture on a
        // non-texture property throws - so resolve the real type first.
        Shader shader = overrideMaterial.shader;
        int index = shader.FindPropertyIndex(PaletteLUTName);
        if (index < 0 || shader.GetPropertyType(index) != UnityEngine.Rendering.ShaderPropertyType.Texture)
        {
            Debug.LogWarning($"[SensorCustomPassSetup] {camera.name}: '{shader.name}' has no " +
                             $"{PaletteLUTName} texture property. Terrain will render flat grey.");
            return;
        }

        Texture lut = overrideMaterial.GetTexture(PaletteLUTId);
        if (lut == null)
        {
            Debug.LogWarning($"[SensorCustomPassSetup] {camera.name}: {PaletteLUTName} is unassigned " +
                             $"on '{overrideMaterial.name}'. Terrain will render flat grey.");
            return;
        }

        Shader.SetGlobalTexture(PaletteLUTId, lut);
    }

    /// <summary>
    /// Mask of the layer the Unity Terrain chunks live on. Returns 0 when the layer is missing,
    /// which leaves the terrain pass drawing nothing rather than silently drawing everything -
    /// the failure mode that produced fault 2.0.
    /// </summary>
    private static int TerrainLayerMask()
    {
        int layer = LayerMask.NameToLayer(TerrainLayerName);
        if (layer < 0)
        {
            Debug.LogWarning($"[SensorCustomPassSetup] No '{TerrainLayerName}' layer in the project. " +
                             "Terrain will not be classified from its splatmap; it falls back to the " +
                             "override material's default class. Add the layer and put the terrain " +
                             "chunks on it.");
            return 0;
        }

        return 1 << layer;
    }

    /// <summary>
    /// Terrain needs its own pass. The two passes above override the *material*, which is right
    /// for ordinary renderers but wrong for terrain: it discards the per-chunk textures the
    /// terrain system binds, so the splatmap is unreadable and the whole terrain collapses to one
    /// class. This pass overrides only the *shader*, keeping those bindings, and classifies each
    /// pixel from the splatmap - see TerrainSensorReplacement.shader.
    ///
    /// <paramref name="terrainMask"/> must contain the terrain layer and nothing else. A shader
    /// override applies to every renderer the pass draws, and a renderer with no _Control0 samples
    /// 0 and therefore comes out as ground, so widening this mask silently repaints the scene.
    /// </summary>
    private static void AddTerrainPass(CustomPassVolume volume, Camera camera, string passName, LayerMask terrainMask)
    {
        if (terrainMask == 0)
            return;   // Layer missing, or this camera does not see it. Already warned above.

        var terrainShader = Shader.Find(TerrainShaderName);
        if (terrainShader == null)
        {
            Debug.LogWarning($"[SensorCustomPassSetup] {camera.name}: '{TerrainShaderName}' not found. " +
                             "Terrain will fall back to the override material's single default class.");
            return;
        }

        PushTerrainClassValues();

        var pass = new DrawRenderersCustomPass
        {
            name = $"{camera.name} Terrain",
            targetColorBuffer = CustomPass.TargetBuffer.Camera,
            targetDepthBuffer = CustomPass.TargetBuffer.Camera,
            clearFlags = ClearFlag.None,
            overrideMode = DrawRenderersCustomPass.OverrideMaterialMode.Shader,
            overrideShader = terrainShader,
            overrideShaderPassName = passName,
            renderQueueType = CustomPass.RenderQueueType.AllOpaque,
            sortingCriteria = SortingCriteria.CommonOpaque,
            layerMask = terrainMask,
            shaderPass = DrawRenderersCustomPass.ShaderPass.Forward,
        };

        // Order no longer decides anything now that the masks are disjoint, but terrain stays last
        // so a stray object on the terrain layer resolves as terrain rather than half-and-half.
        volume.customPasses.Add(pass);
    }

    /// <summary>
    /// Publishes the terrain class values as global shader uniforms. They cannot be per-material:
    /// under shader override the terrain keeps HDRP/TerrainLit, which does not declare them, so
    /// per-material lookups return zero.
    /// Values mirror MaterialTag's Soil and VegetationLive presets.
    /// </summary>
    public static void PushTerrainClassValues()
    {
        Shader.SetGlobalColor("_SensorGroundSeg", GroundSegmentationColor);
        Shader.SetGlobalColor("_SensorVegSeg", VegetationSegmentationColor);

        Shader.SetGlobalFloat("_SensorGroundNIR", GroundNIRReflectance);
        Shader.SetGlobalFloat("_SensorVegNIR", VegetationNIRReflectance);

        // MaterialTag normalises temperature over 0-36 C; match that here.
        Shader.SetGlobalFloat("_SensorGroundTemp", Mathf.InverseLerp(0f, 36f, GroundTemperatureC));
        Shader.SetGlobalFloat("_SensorVegTemp", Mathf.InverseLerp(0f, 36f, VegetationTemperatureC));

        Shader.SetGlobalFloat("_SensorVegCutoff", VegetationWeightCutoff);

        // Absolute temperatures for the LWIR sensor (the normalised ones above clamp at 0-36 C).
        Shader.SetGlobalFloat("_SensorGroundTempC", GroundTemperatureC);
        Shader.SetGlobalFloat("_SensorVegTempC", VegetationTemperatureC);
    }

    private static DrawRenderersCustomPass CreatePass(
        string name,
        Material overrideMaterial,
        string passName,
        LayerMask layerMask,
        CustomPass.RenderQueueType queue,
        SortingCriteria sorting)
    {
        return new DrawRenderersCustomPass
        {
            name = name,
            targetColorBuffer = CustomPass.TargetBuffer.Camera,
            targetDepthBuffer = CustomPass.TargetBuffer.Camera,
            clearFlags = ClearFlag.None,
            overrideMode = DrawRenderersCustomPass.OverrideMaterialMode.Material,
            overrideMaterial = overrideMaterial,
            overrideMaterialPassName = passName,
            renderQueueType = queue,
            sortingCriteria = sorting,
            layerMask = layerMask,
            shaderPass = DrawRenderersCustomPass.ShaderPass.Forward,
        };
    }

    /// <summary>
    /// Strips this camera down to just the sensor image.
    ///
    /// IMPORTANT - do not disable <c>OpaqueObjects</c> here. It is tempting (the URP setup this
    /// replaces achieved the same effect by zeroing the renderer's opaque/transparent layer
    /// masks), but under HDRP turning it off also stops the DrawRenderers custom pass from
    /// producing anything: the sensor render texture comes back containing only the sky.
    /// Verified empirically - with OpaqueObjects on, segmentation renders correctly.
    ///
    /// Leaving it on means opaque geometry is drawn normally and then completely overdrawn by
    /// the custom pass at BeforeTransparent, which costs an extra draw but is correct.
    /// <c>TransparentObjects</c> must stay off, otherwise real transparent surfaces would draw
    /// on top of the sensor image after the custom pass has run.
    /// </summary>
    public static void ConfigureFrameSettings(Camera camera, Color backgroundColor)
    {
        var hdData = camera.GetComponent<HDAdditionalCameraData>();
        if (hdData == null)
        {
            Debug.LogError($"[SensorCustomPassSetup] {camera.name}: missing HDAdditionalCameraData.");
            return;
        }

        // HDRP ignores Camera.clearFlags/backgroundColor; the background is the sky from the
        // Volume unless the camera is explicitly told to clear to a colour.
        hdData.clearColorMode = HDAdditionalCameraData.ClearColorMode.Color;
        hdData.backgroundColorHDR = backgroundColor;

        hdData.customRenderingSettings = true;

        ref FrameSettings settings = ref hdData.renderingPathCustomFrameSettings;
        FrameSettingsOverrideMask mask = hdData.renderingPathCustomFrameSettingsOverrideMask;

        // Custom passes must stay on - that is what draws the sensor image.
        Override(ref settings, ref mask, FrameSettingsField.CustomPass, true);
        Override(ref settings, ref mask, FrameSettingsField.OpaqueObjects, true);

        // Everything that would otherwise contribute colour to the sensor image is off.
        Override(ref settings, ref mask, FrameSettingsField.TransparentObjects, false);
        Override(ref settings, ref mask, FrameSettingsField.Postprocess, false);
        Override(ref settings, ref mask, FrameSettingsField.AtmosphericScattering, false);
        Override(ref settings, ref mask, FrameSettingsField.Decals, false);
        Override(ref settings, ref mask, FrameSettingsField.Refraction, false);
        Override(ref settings, ref mask, FrameSettingsField.Distortion, false);
        Override(ref settings, ref mask, FrameSettingsField.MotionVectors, false);
        Override(ref settings, ref mask, FrameSettingsField.SSAO, false);
        Override(ref settings, ref mask, FrameSettingsField.SSR, false);
        Override(ref settings, ref mask, FrameSettingsField.ShadowMaps, false);
        Override(ref settings, ref mask, FrameSettingsField.ContactShadows, false);
        Override(ref settings, ref mask, FrameSettingsField.VolumetricClouds, false);

        hdData.renderingPathCustomFrameSettingsOverrideMask = mask;
    }

    private static void Override(
        ref FrameSettings settings,
        ref FrameSettingsOverrideMask mask,
        FrameSettingsField field,
        bool value)
    {
        settings.SetEnabled(field, value);
        mask.mask[(uint)field] = true;
    }
}
