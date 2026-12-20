using UnityEngine;
using UnityEditor;
using System.Collections.Generic;
using System.IO;

public static class ShaderMigrator
{
    private const string MaterialsPath = "Assets/Modular Houses/Materials";

    private static Shader _urpLit;
    private static Shader _skyboxPanoramic;

    private static int _convertedCount;
    private static int _skippedCount;
    private static List<string> _warnings;

    [MenuItem("Tools/Migrate Modular Houses to URP Lit")]
    public static void MigrateModularHouses()
    {
        _urpLit = Shader.Find("Universal Render Pipeline/Lit");
        _skyboxPanoramic = Shader.Find("Skybox/Panoramic");

        if (_urpLit == null)
        {
            Debug.LogError("ShaderMigrator: Could not find 'Universal Render Pipeline/Lit' shader");
            return;
        }

        if (_skyboxPanoramic == null)
        {
            Debug.LogError("ShaderMigrator: Could not find 'Skybox/Panoramic' shader");
            return;
        }

        _convertedCount = 0;
        _skippedCount = 0;
        _warnings = new List<string>();

        string[] guids = AssetDatabase.FindAssets("t:Material", new[] { MaterialsPath });

        if (guids.Length == 0)
        {
            Debug.LogWarning($"ShaderMigrator: No materials found in {MaterialsPath}");
            return;
        }

        try
        {
            AssetDatabase.StartAssetEditing();

            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);

                if (mat == null) continue;

                EditorUtility.DisplayProgressBar(
                    "Migrating Shaders",
                    $"Processing {mat.name}",
                    (float)i / guids.Length);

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

        Debug.Log($"ShaderMigrator: Converted {_convertedCount} materials, skipped {_skippedCount}");

        foreach (string warning in _warnings)
        {
            Debug.LogWarning(warning);
        }
    }

    private static void ConvertMaterial(Material mat, string path)
    {
        if (mat.shader == null)
        {
            _skippedCount++;
            return;
        }

        string shaderName = mat.shader.name;

        if (shaderName.Contains("M_BlendMaster"))
        {
            ConvertBlendMaster(mat);
            _warnings.Add($"[M_BlendMaster] {mat.name}: Vertex blending lost, using Mat1 layer only");
        }
        else if (shaderName.Contains("M_Foliage"))
        {
            ConvertFoliage(mat);
        }
        else if (shaderName.Contains("M_Generic"))
        {
            ConvertGeneric(mat);
        }
        else if (shaderName.Contains("M_Glass"))
        {
            ConvertGlass(mat);
        }
        else if (shaderName.Contains("M_Standart"))
        {
            ConvertStandart(mat);
        }
        else if (shaderName.Contains("M_Emissive"))
        {
            ConvertEmissive(mat);
        }
        else if (shaderName.Contains("M_SkyMaster"))
        {
            ConvertSkyMaster(mat);
        }
        else if (shaderName.Contains("Universal Render Pipeline"))
        {
            _skippedCount++;
            return;
        }
        else
        {
            _skippedCount++;
            _warnings.Add($"[Unknown] {mat.name}: Shader '{shaderName}' not recognized, skipped");
            return;
        }

        EditorUtility.SetDirty(mat);
        _convertedCount++;
    }

    private static void ConvertBlendMaster(Material mat)
    {
        Texture baseMap = mat.GetTextureOrNull("_Mat1_BaseTexture");
        Color baseColor = mat.GetColorOrDefault("_Mat1_Color", Color.white);
        Texture normalMap = mat.GetTextureOrNull("_Mat1_Base_Normal");
        float metallic = mat.GetFloatOrDefault("_Mat1_Metallic", 0f);
        float roughness = mat.GetFloatOrDefault("_Mat1_Roughness", 0.5f);
        Texture aoMap = mat.GetTextureOrNull("_AO");
        Vector2 uvScale = mat.GetVector2OrDefault("_Mat1_UV", Vector2.one);

        mat.shader = _urpLit;

        SetBaseProperties(mat, baseMap, baseColor, normalMap);
        mat.SetFloat("_Metallic", metallic);
        mat.SetFloat("_Smoothness", 1f - roughness);

        if (aoMap != null)
            mat.SetTexture("_OcclusionMap", aoMap);

        mat.SetTextureScale("_BaseMap", uvScale);
    }

    private static void ConvertFoliage(Material mat)
    {
        Texture baseMap = mat.GetTextureOrNull("_Albedo");
        Color baseColor = mat.GetColorOrDefault("_Grass_Color", Color.white);
        Texture normalMap = mat.GetTextureOrNull("_NormalMap");
        float alphaClip = mat.GetFloatOrDefault("_AlphaClip", 0.5f);

        mat.shader = _urpLit;

        SetBaseProperties(mat, baseMap, baseColor, normalMap);

        // Double-sided rendering
        mat.SetFloat("_Cull", 0);

        // Alpha clipping
        mat.SetFloat("_AlphaClip", 1);
        mat.SetFloat("_Cutoff", alphaClip);

        mat.EnableKeyword("_ALPHATEST_ON");
        mat.SetOverrideTag("RenderType", "TransparentCutout");
        mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.AlphaTest;
    }

    private static void ConvertGeneric(Material mat)
    {
        Texture baseMap = mat.GetTextureOrNull("_Albedo");
        Color baseColor = mat.GetColorOrDefault("_Color", Color.white);
        Texture normalMap = mat.GetTextureOrNull("_NormalMap");
        Texture metallicMap = mat.GetTextureOrNull("_Metallic");
        float metallic = mat.GetFloatOrDefault("_Metallic", 0f);
        float roughness = mat.GetFloatOrDefault("_Roughness", 0.5f);

        mat.shader = _urpLit;

        SetBaseProperties(mat, baseMap, baseColor, normalMap);

        if (metallicMap != null)
            mat.SetTexture("_MetallicGlossMap", metallicMap);
        else
            mat.SetFloat("_Metallic", metallic);

        mat.SetFloat("_Smoothness", 1f - roughness);
    }

    private static void ConvertGlass(Material mat)
    {
        Color color = mat.GetColorOrDefault("_Color", Color.white);
        float metallic = mat.GetFloatOrDefault("_Metallic", 0f);
        float gloss = mat.GetFloatOrDefault("_Gloss", 0.9f);
        float opacity = mat.GetFloatOrDefault("_Opacity", 0.3f);

        mat.shader = _urpLit;

        color.a = opacity;
        mat.SetColor("_BaseColor", color);
        mat.SetFloat("_Metallic", metallic);
        mat.SetFloat("_Smoothness", gloss);

        // Transparent surface
        mat.SetFloat("_Surface", 1);
        mat.SetFloat("_Blend", 0);

        mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        mat.SetOverrideTag("RenderType", "Transparent");
        mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;

        // Set blend modes for transparency
        mat.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
        mat.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        mat.SetFloat("_ZWrite", 0);
    }

    private static void ConvertStandart(Material mat)
    {
        Texture baseMap = mat.GetTextureOrNull("_Albedo");
        if (baseMap == null) baseMap = mat.GetTextureOrNull("_MainTex");
        Color baseColor = mat.GetColorOrDefault("_Color", Color.white);
        Texture normalMap = mat.GetTextureOrNull("_NormalMap");
        if (normalMap == null) normalMap = mat.GetTextureOrNull("_BumpMap");
        float metallic = mat.GetFloatOrDefault("_Metallic", 0f);
        float roughness = mat.GetFloatOrDefault("_Roughness", 0.5f);
        float smoothness = mat.GetFloatOrDefault("_Smoothness", -1f);

        mat.shader = _urpLit;

        SetBaseProperties(mat, baseMap, baseColor, normalMap);
        mat.SetFloat("_Metallic", metallic);

        if (smoothness >= 0)
            mat.SetFloat("_Smoothness", smoothness);
        else
            mat.SetFloat("_Smoothness", 1f - roughness);
    }

    private static void ConvertEmissive(Material mat)
    {
        Texture baseMap = mat.GetTextureOrNull("_Albedo");
        Color emissionColor = mat.GetColorOrDefault("_Color0", Color.white);
        float emissivePower = mat.GetFloatOrDefault("_EmissivePower", 1f);
        Texture emissionMap = mat.GetTextureOrNull("_Mask");

        mat.shader = _urpLit;

        if (baseMap != null)
            mat.SetTexture("_BaseMap", baseMap);

        mat.SetColor("_BaseColor", Color.white);

        // Emission
        mat.EnableKeyword("_EMISSION");
        mat.SetColor("_EmissionColor", emissionColor * emissivePower);

        if (emissionMap != null)
            mat.SetTexture("_EmissionMap", emissionMap);

        mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive;
    }

    private static void ConvertSkyMaster(Material mat)
    {
        Texture skyboxTex = mat.GetTextureOrNull("_Skybox");
        float exposure = mat.GetFloatOrDefault("_Exposure", 1f);

        mat.shader = _skyboxPanoramic;

        if (skyboxTex != null)
            mat.SetTexture("_MainTex", skyboxTex);

        mat.SetFloat("_Exposure", exposure);
    }

    private static void SetBaseProperties(Material mat, Texture baseMap, Color baseColor, Texture normalMap)
    {
        if (baseMap != null)
            mat.SetTexture("_BaseMap", baseMap);

        mat.SetColor("_BaseColor", baseColor);

        if (normalMap != null)
        {
            mat.SetTexture("_BumpMap", normalMap);
            mat.EnableKeyword("_NORMALMAP");
        }
    }

    // Extension helpers to safely get properties that may not exist
    private static Texture GetTextureOrNull(this Material mat, string name)
    {
        return mat.HasProperty(name) ? mat.GetTexture(name) : null;
    }

    private static Color GetColorOrDefault(this Material mat, string name, Color defaultValue)
    {
        return mat.HasProperty(name) ? mat.GetColor(name) : defaultValue;
    }

    private static float GetFloatOrDefault(this Material mat, string name, float defaultValue)
    {
        return mat.HasProperty(name) ? mat.GetFloat(name) : defaultValue;
    }

    private static Vector2 GetVector2OrDefault(this Material mat, string name, Vector2 defaultValue)
    {
        if (!mat.HasProperty(name)) return defaultValue;
        Vector4 v = mat.GetVector(name);
        return new Vector2(v.x, v.y);
    }
}
