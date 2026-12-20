using UnityEngine;
using UnityEditor;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using System.Collections.Generic;
using System.IO;

/// <summary>
/// Converts the Modular Houses custom shaders (authored in Amplify Shader Editor, and
/// URP/Built-in only) to HDRP/Lit, for the URP -> HDRP migration. See CLAUDE.md.
///
/// This is the HDRP counterpart of <c>ShaderMigrator.cs</c>, which did the same job when the
/// project moved to URP. The source-property mappings below are taken from that script, since
/// they were already worked out against these exact shaders; only the destination properties
/// changed (URP/Lit -> HDRP/Lit).
///
/// Amplify Shader Editor is NOT installed in this project, so re-exporting these shaders with
/// an HDRP target is not an option; flattening them onto HDRP/Lit is.
///
/// Known fidelity loss:
/// - M_BlendMaster's vertex-colour blending between two material layers is lost; only the Mat1
///   layer survives. Rebuild the worst offenders on HDRP/LayeredLit if the environment turns
///   out to be long-lived rather than a placeholder for photogrammetry scenes.
/// - Occlusion textures are not migrated: HDRP/Lit reads AO from the green channel of a packed
///   Mask Map (R=Metallic, G=AO, B=Detail, A=Smoothness). Affected materials are logged.
///
/// Every material is copied to a sibling "_PreHDRP_Backup" folder before it is touched.
/// </summary>
public static class ShaderMigratorHDRP
{
    private const string MaterialsRoot = "Assets/Modular Houses";
    private const string BackupFolderName = "_PreHDRP_Backup";

    private static Shader _hdrpLit;
    private static Shader _skyboxPanoramic;

    private static int _convertedCount;
    private static int _skippedCount;
    private static List<string> _warnings;

    [MenuItem("Tools/RenderPipeline/Migrate Modular Houses to HDRP Lit")]
    public static void MigrateModularHouses()
    {
        _hdrpLit = Shader.Find("HDRP/Lit");
        _skyboxPanoramic = Shader.Find("Skybox/Panoramic");

        if (_hdrpLit == null)
        {
            Debug.LogError("ShaderMigratorHDRP: Could not find 'HDRP/Lit'. " +
                           "Let the HDRP package finish importing before running this.");
            return;
        }

        _convertedCount = 0;
        _skippedCount = 0;
        _warnings = new List<string>();

        string[] guids = AssetDatabase.FindAssets("t:Material", new[] { MaterialsRoot });
        if (guids.Length == 0)
        {
            Debug.LogWarning($"ShaderMigratorHDRP: No materials found in {MaterialsRoot}");
            return;
        }

        try
        {
            AssetDatabase.StartAssetEditing();

            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (path.Contains(BackupFolderName) || path.Contains("_URP_Backup"))
                {
                    _skippedCount++;
                    continue;
                }

                Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (mat == null) continue;

                EditorUtility.DisplayProgressBar("Migrating Modular Houses to HDRP",
                    $"Processing {mat.name}", (float)i / guids.Length);

                ConvertMaterial(mat, path);
            }
        }
        finally
        {
            AssetDatabase.StopAssetEditing();
            EditorUtility.ClearProgressBar();
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Debug.Log($"ShaderMigratorHDRP: Converted {_convertedCount} materials, skipped {_skippedCount}.");
        foreach (string w in _warnings) Debug.LogWarning(w);
    }

    private static void ConvertMaterial(Material mat, string path)
    {
        if (mat.shader == null) { _skippedCount++; return; }

        string shaderName = mat.shader.name;

        // Already migrated, or handled by other tools.
        if (shaderName.StartsWith("HDRP/") || shaderName.StartsWith("Skybox/"))
        {
            _skippedCount++;
            return;
        }

        BackupMaterial(path);

        if (shaderName.Contains("M_BlendMaster")) ConvertBlendMaster(mat);
        else if (shaderName.Contains("M_Foliage")) ConvertFoliage(mat);
        else if (shaderName.Contains("M_Generic")) ConvertGeneric(mat);
        else if (shaderName.Contains("M_Glass")) ConvertGlass(mat);
        else if (shaderName.Contains("M_Standart")) ConvertStandart(mat);
        else if (shaderName.Contains("M_Emissive")) ConvertEmissive(mat);
        else if (shaderName.Contains("M_SkyMaster")) { ConvertSkyMaster(mat); _convertedCount++; EditorUtility.SetDirty(mat); return; }
        else if (shaderName.Contains("Universal Render Pipeline/Lit")) ConvertUrpLit(mat);
        else if (shaderName == "Standard") ConvertBuiltInStandard(mat);
        else if (shaderName.Contains("Tree Soft Occlusion Leaves")) ConvertSoftOcclusionLeaves(mat);
        else
        {
            _skippedCount++;
            _warnings.Add($"[Unknown] {mat.name}: shader '{shaderName}' not recognised, skipped.");
            return;
        }

        // Sets keywords, render queue and pass state to something HDRP can actually render.
        // Without this, materials look wrong even though the properties are correct.
        HDMaterial.ValidateMaterial(mat);

        EditorUtility.SetDirty(mat);
        _convertedCount++;
    }

    // ---------- per-shader conversions (source properties mirror ShaderMigrator.cs) ----------

    private static void ConvertBlendMaster(Material mat)
    {
        Texture baseMap = mat.GetTextureOrNull("_Mat1_BaseTexture");
        Color baseColor = mat.GetColorOrDefault("_Mat1_Color", Color.white);
        Texture normalMap = mat.GetTextureOrNull("_Mat1_Base_Normal");
        float metallic = mat.GetFloatOrDefault("_Mat1_Metallic", 0f);
        float roughness = mat.GetFloatOrDefault("_Mat1_Roughness", 0.5f);
        Texture aoMap = mat.GetTextureOrNull("_AO");

        // The shader computes its UVs as (uv0 * _Tiling + _Offset) * _Mat1_UV, so the effective
        // scale is _Tiling * _Mat1_UV. Reading only _Mat1_UV leaves 16 materials - mostly roofs,
        // which use a vertical tiling of 2-3 - at the wrong texture scale.
        Vector2 tiling = mat.GetVector2OrDefault("_Tiling", Vector2.one);
        Vector2 offset = mat.GetVector2OrDefault("_Offset", Vector2.zero);
        Vector2 matUV = mat.GetVector2OrDefault("_Mat1_UV", Vector2.one);
        Vector2 uvScale = new Vector2(tiling.x * matUV.x, tiling.y * matUV.y);

        mat.shader = _hdrpLit;

        SetBase(mat, baseMap, baseColor, normalMap);
        SetFloatIfPresent(mat, "_Metallic", metallic);
        SetFloatIfPresent(mat, "_Smoothness", 1f - roughness);

        if (mat.HasProperty("_BaseColorMap"))
        {
            mat.SetTextureScale("_BaseColorMap", uvScale);
            mat.SetTextureOffset("_BaseColorMap", offset);
        }
        if (mat.HasProperty("_NormalMap"))
        {
            mat.SetTextureScale("_NormalMap", uvScale);
            mat.SetTextureOffset("_NormalMap", offset);
        }

        if (aoMap != null)
            _warnings.Add($"[MaskMap] {mat.name}: AO texture '{aoMap.name}' not migrated - " +
                          "HDRP/Lit needs it packed into the Mask Map's green channel.");

        _warnings.Add($"[M_BlendMaster] {mat.name}: vertex blending lost, Mat1 layer only.");
    }

    private static void ConvertFoliage(Material mat)
    {
        Texture baseMap = mat.GetTextureOrNull("_Albedo");
        Color baseColor = mat.GetColorOrDefault("_Grass_Color", Color.white);
        Texture normalMap = mat.GetTextureOrNull("_NormalMap");
        float alphaClip = mat.GetFloatOrDefault("_AlphaClip", 0.5f);

        mat.shader = _hdrpLit;

        SetBase(mat, baseMap, baseColor, normalMap);

        // Foliage is double-sided and alpha-tested.
        SetFloatIfPresent(mat, "_DoubleSidedEnable", 1f);
        SetFloatIfPresent(mat, "_CullMode", (float)UnityEngine.Rendering.CullMode.Off);
        SetFloatIfPresent(mat, "_CullModeForward", (float)UnityEngine.Rendering.CullMode.Off);

        HDMaterial.SetAlphaClipping(mat, true);
        HDMaterial.SetAlphaCutoff(mat, alphaClip);
    }

    private static void ConvertGeneric(Material mat)
    {
        Texture baseMap = mat.GetTextureOrNull("_Albedo");
        Color baseColor = mat.GetColorOrDefault("_Color", Color.white);
        Texture normalMap = mat.GetTextureOrNull("_NormalMap");
        Texture metallicMap = mat.GetTextureOrNull("_Metallic");
        float metallic = mat.GetFloatOrDefault("_Metallic", 0f);
        float roughness = mat.GetFloatOrDefault("_Roughness", 0.5f);

        mat.shader = _hdrpLit;

        SetBase(mat, baseMap, baseColor, normalMap);
        SetFloatIfPresent(mat, "_Smoothness", 1f - roughness);

        if (metallicMap != null)
            _warnings.Add($"[MaskMap] {mat.name}: metallic texture '{metallicMap.name}' not migrated - " +
                          "HDRP/Lit needs it packed into the Mask Map's red channel.");
        else
            SetFloatIfPresent(mat, "_Metallic", metallic);
    }

    private static void ConvertGlass(Material mat)
    {
        Color color = mat.GetColorOrDefault("_Color", Color.white);
        float metallic = mat.GetFloatOrDefault("_Metallic", 0f);
        float gloss = mat.GetFloatOrDefault("_Gloss", 0.9f);
        float opacity = mat.GetFloatOrDefault("_Opacity", 0.3f);

        mat.shader = _hdrpLit;

        color.a = opacity;
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
        SetFloatIfPresent(mat, "_Metallic", metallic);
        SetFloatIfPresent(mat, "_Smoothness", gloss);

        HDMaterial.SetSurfaceType(mat, transparent: true);
    }

    private static void ConvertStandart(Material mat)
    {
        Texture baseMap = mat.GetTextureOrNull("_Albedo") ?? mat.GetTextureOrNull("_MainTex");
        Color baseColor = mat.GetColorOrDefault("_Color", Color.white);
        Texture normalMap = mat.GetTextureOrNull("_NormalMap") ?? mat.GetTextureOrNull("_BumpMap");
        float metallic = mat.GetFloatOrDefault("_Metallic", 0f);
        float roughness = mat.GetFloatOrDefault("_Roughness", 0.5f);
        float smoothness = mat.GetFloatOrDefault("_Smoothness", -1f);

        mat.shader = _hdrpLit;

        SetBase(mat, baseMap, baseColor, normalMap);
        SetFloatIfPresent(mat, "_Metallic", metallic);
        SetFloatIfPresent(mat, "_Smoothness", smoothness >= 0f ? smoothness : 1f - roughness);
    }

    private static void ConvertEmissive(Material mat)
    {
        Texture baseMap = mat.GetTextureOrNull("_Albedo");
        Color emissionColor = mat.GetColorOrDefault("_Color0", Color.white);
        float emissivePower = mat.GetFloatOrDefault("_EmissivePower", 1f);
        Texture emissionMap = mat.GetTextureOrNull("_Mask");

        mat.shader = _hdrpLit;

        SetBase(mat, baseMap, Color.white, null);

        if (emissionMap != null && mat.HasProperty("_EmissiveColorMap"))
            mat.SetTexture("_EmissiveColorMap", emissionMap);

        // HDRP separates emissive colour from its intensity (physical units).
        HDMaterial.SetUseEmissiveIntensity(mat, true);
        HDMaterial.SetEmissiveColor(mat, emissionColor);
        HDMaterial.SetEmissiveIntensity(mat, Mathf.Max(emissivePower, 0f), EmissiveIntensityUnit.Nits);

        mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;

        _warnings.Add($"[Emissive] {mat.name}: emissive intensity carried over as {emissivePower} nits - " +
                      "HDRP uses physical units, so this almost certainly needs re-tuning by eye.");
    }

    private static void ConvertSkyMaster(Material mat)
    {
        Texture skyboxTex = mat.GetTextureOrNull("_Skybox");
        float exposure = mat.GetFloatOrDefault("_Exposure", 1f);

        if (_skyboxPanoramic == null)
        {
            _warnings.Add($"[SkyMaster] {mat.name}: 'Skybox/Panoramic' not found, left unchanged.");
            return;
        }

        mat.shader = _skyboxPanoramic;
        if (skyboxTex != null) mat.SetTexture("_MainTex", skyboxTex);
        mat.SetFloat("_Exposure", exposure);

        _warnings.Add($"[SkyMaster] {mat.name}: HDRP drives sky through a Volume (HDRI Sky / Physically " +
                      "Based Sky), not the lighting-settings skybox material. Set up an HDRI Sky override.");
    }

    private static void ConvertUrpLit(Material mat)
    {
        Texture baseMap = mat.GetTextureOrNull("_BaseMap");
        Color baseColor = mat.GetColorOrDefault("_BaseColor", Color.white);
        Texture normalMap = mat.GetTextureOrNull("_BumpMap");
        float metallic = mat.GetFloatOrDefault("_Metallic", 0f);
        float smoothness = mat.GetFloatOrDefault("_Smoothness", 0.5f);

        // URP/Lit: _Surface 0 = Opaque, 1 = Transparent. Failing to carry this over is what
        // turned every windscreen and window into a solid white polygon.
        bool transparent = mat.GetFloatOrDefault("_Surface", 0f) > 0.5f;
        bool alphaClip = mat.GetFloatOrDefault("_AlphaClip", 0f) > 0.5f;
        float cutoff = mat.GetFloatOrDefault("_Cutoff", 0.5f);

        mat.shader = _hdrpLit;

        SetBase(mat, baseMap, baseColor, normalMap);
        SetFloatIfPresent(mat, "_Metallic", metallic);
        SetFloatIfPresent(mat, "_Smoothness", smoothness);

        ApplySurface(mat, transparent, baseColor.a, alphaClip, cutoff);
    }

    /// <summary>
    /// Applies transparency / alpha clipping. Must run AFTER <see cref="SetBase"/>, which
    /// deliberately forces Base Color alpha to 1 - transparent materials need their original
    /// alpha restored on top of that.
    /// </summary>
    private static void ApplySurface(Material mat, bool transparent, float sourceAlpha, bool alphaClip, float cutoff)
    {
        if (transparent)
        {
            HDMaterial.SetSurfaceType(mat, transparent: true);
            SetFloatIfPresent(mat, "_BlendMode", 0f); // Alpha

            if (mat.HasProperty("_BaseColor"))
            {
                Color c = mat.GetColor("_BaseColor");
                // A source alpha of 0 is almost always an authoring leftover rather than an
                // intent to render nothing, so keep glass faintly visible instead of invisible.
                c.a = sourceAlpha <= 0.001f ? 0.25f : sourceAlpha;
                mat.SetColor("_BaseColor", c);
            }
        }

        if (alphaClip)
        {
            HDMaterial.SetAlphaClipping(mat, true);
            HDMaterial.SetAlphaCutoff(mat, cutoff);
        }
    }

    /// <summary>
    /// Legacy Built-in tree shader (Nature/Tree Soft Occlusion Leaves) used by Branch_01.
    /// It is a cutout leaf card shader; HDRP has no equivalent, so flatten it to an
    /// alpha-tested, double-sided HDRP/Lit. The soft-occlusion wind/AO behaviour is lost.
    /// </summary>
    private static void ConvertSoftOcclusionLeaves(Material mat)
    {
        Texture baseMap = mat.GetTextureOrNull("_MainTex");
        Color baseColor = mat.GetColorOrDefault("_Color", Color.white);
        float cutoff = mat.GetFloatOrDefault("_Cutoff", 0.5f);

        mat.shader = _hdrpLit;

        SetBase(mat, baseMap, baseColor, null);

        SetFloatIfPresent(mat, "_DoubleSidedEnable", 1f);
        SetFloatIfPresent(mat, "_CullMode", (float)UnityEngine.Rendering.CullMode.Off);
        SetFloatIfPresent(mat, "_CullModeForward", (float)UnityEngine.Rendering.CullMode.Off);

        HDMaterial.SetAlphaClipping(mat, true);
        HDMaterial.SetAlphaCutoff(mat, cutoff > 0f ? cutoff : 0.5f);

        _warnings.Add($"[Leaves] {mat.name}: legacy tree shader flattened to HDRP/Lit cutout - " +
                      "soft occlusion and wind animation are lost.");
    }

    private static void ConvertBuiltInStandard(Material mat)
    {
        Texture baseMap = mat.GetTextureOrNull("_MainTex");
        Color baseColor = mat.GetColorOrDefault("_Color", Color.white);
        Texture normalMap = mat.GetTextureOrNull("_BumpMap");
        float metallic = mat.GetFloatOrDefault("_Metallic", 0f);
        float glossiness = mat.GetFloatOrDefault("_Glossiness", 0.5f);
        Texture occlusion = mat.GetTextureOrNull("_OcclusionMap");

        // Built-in Standard: _Mode 0 = Opaque, 1 = Cutout, 2 = Fade, 3 = Transparent.
        float mode = mat.GetFloatOrDefault("_Mode", 0f);
        bool transparent = mode >= 2f;
        bool alphaClip = Mathf.Approximately(mode, 1f);
        float cutoff = mat.GetFloatOrDefault("_Cutoff", 0.5f);

        mat.shader = _hdrpLit;

        SetBase(mat, baseMap, baseColor, normalMap);
        SetFloatIfPresent(mat, "_Metallic", metallic);
        SetFloatIfPresent(mat, "_Smoothness", glossiness);

        ApplySurface(mat, transparent, baseColor.a, alphaClip, cutoff);

        if (occlusion != null)
            _warnings.Add($"[MaskMap] {mat.name}: occlusion '{occlusion.name}' not migrated - pack it " +
                          "into the Mask Map's green channel.");
    }

    // ---------- helpers ----------

    private static void SetBase(Material mat, Texture baseMap, Color baseColor, Texture normalMap)
    {
        if (baseMap != null && mat.HasProperty("_BaseColorMap"))
            mat.SetTexture("_BaseColorMap", baseMap);

        if (mat.HasProperty("_BaseColor"))
        {
            // Base Color alpha needs opposite treatment depending on whether a map is present:
            //
            //  - WITH a base map, the map supplies the real alpha and the colour property is only
            //    an RGB tint whose alpha is meaningless leftover data (M_Foliage's "_Grass_Color"
            //    is (1,1,1,0)). HDRP multiplies the two before the alpha test, so carrying that 0
            //    over clips every pixel - this is what rendered all foliage as bare branches.
            //
            //  - WITHOUT a base map, the colour property IS the surface, so its alpha is the
            //    author's intent. Collision hull meshes rely on exactly this: "Collision.mat" is
            //    grey with alpha 0 purely so the hulls stay invisible. Forcing alpha to 1 there
            //    makes every convex hull pop into view as a big box around the vehicle.
            if (baseMap != null)
                baseColor.a = 1f;

            mat.SetColor("_BaseColor", baseColor);

            // An untextured, fully transparent material is an "invisible on purpose" marker
            // (collision hulls, triggers). HDRP ignores alpha on Opaque surfaces, so preserve the
            // intent explicitly by alpha-clipping it away instead of trusting the alpha value.
            if (baseMap == null && baseColor.a <= 0.001f)
            {
                HDMaterial.SetAlphaClipping(mat, true);
                HDMaterial.SetAlphaCutoff(mat, 0.5f);
                _warnings.Add($"[Invisible] {mat.name}: source was untextured with alpha 0 " +
                              "(collision hull / helper geometry) - kept invisible via alpha clipping.");
            }
        }

        if (normalMap != null && mat.HasProperty("_NormalMap"))
        {
            mat.SetTexture("_NormalMap", normalMap);
            mat.EnableKeyword("_NORMALMAP");
        }
    }

    private static void SetFloatIfPresent(Material mat, string name, float value)
    {
        if (mat.HasProperty(name)) mat.SetFloat(name, value);
    }

    private static void BackupMaterial(string path)
    {
        string dir = Path.GetDirectoryName(path)?.Replace('\\', '/');
        if (string.IsNullOrEmpty(dir)) return;

        string backupDir = dir + "/" + BackupFolderName;
        if (!AssetDatabase.IsValidFolder(backupDir))
            AssetDatabase.CreateFolder(dir, BackupFolderName);

        string backupPath = backupDir + "/" + Path.GetFileName(path);
        if (!File.Exists(backupPath))
            AssetDatabase.CopyAsset(path, backupPath);
    }

    // NOTE: Material.HasProperty only tells you the name exists - it says nothing about the
    // property's TYPE. These shaders reuse names across types (e.g. M_Generic's "_Metallic" is a
    // texture, not a float; "_Mat1_UV" is a Range, not a vector), so reading with the wrong
    // getter throws "doesn't have a float/color property" and silently yields a default.
    // Always resolve the declared type first.
    private static bool TryGetPropertyType(Material mat, string name, out ShaderPropertyType type)
    {
        type = default;
        if (mat == null || mat.shader == null) return false;

        int idx = mat.shader.FindPropertyIndex(name);
        if (idx < 0) return false;

        type = mat.shader.GetPropertyType(idx);
        return true;
    }

    private static Texture GetTextureOrNull(this Material mat, string name)
        => TryGetPropertyType(mat, name, out var t) && t == ShaderPropertyType.Texture
            ? mat.GetTexture(name) : null;

    private static Color GetColorOrDefault(this Material mat, string name, Color defaultValue)
    {
        if (!TryGetPropertyType(mat, name, out var t)) return defaultValue;
        if (t == ShaderPropertyType.Color) return mat.GetColor(name);
        if (t == ShaderPropertyType.Vector) return mat.GetVector(name);
        return defaultValue;
    }

    private static float GetFloatOrDefault(this Material mat, string name, float defaultValue)
    {
        if (!TryGetPropertyType(mat, name, out var t)) return defaultValue;
        if (t == ShaderPropertyType.Float || t == ShaderPropertyType.Range) return mat.GetFloat(name);
        if (t == ShaderPropertyType.Int) return mat.GetInteger(name);
        return defaultValue;
    }

    /// <summary>
    /// Tiling helper. These shaders express tiling either as a Vector, or - as with
    /// M_BlendMaster's "_Mat1_UV" - as a single Range value meaning uniform tiling on both axes.
    /// </summary>
    private static Vector2 GetVector2OrDefault(this Material mat, string name, Vector2 defaultValue)
    {
        if (!TryGetPropertyType(mat, name, out var t)) return defaultValue;

        if (t == ShaderPropertyType.Vector)
        {
            Vector4 v = mat.GetVector(name);
            return new Vector2(v.x, v.y);
        }

        if (t == ShaderPropertyType.Float || t == ShaderPropertyType.Range)
        {
            float s = mat.GetFloat(name);
            return new Vector2(s, s);
        }

        return defaultValue;
    }
}
