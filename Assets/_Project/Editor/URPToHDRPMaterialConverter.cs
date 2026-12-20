using UnityEngine;
using UnityEditor;
using System.Collections.Generic;
using System.IO;

/// <summary>
/// Batch-converts standard "Universal Render Pipeline/Lit" materials to "HDRP/Lit" for the
/// URP -> HDRP migration (see CLAUDE.md, Render Pipeline Migration section).
///
/// Unity's built-in Render Pipeline Converter only handles Built-in -> URP / Built-in -> HDRP,
/// not URP -> HDRP directly, so this fills that gap for the ~90 vehicle materials
/// (Assets/Ezereal Assets, Assets/_Project/Models/Truck_LowPoly) that use plain URP/Lit.
///
/// NOT handled by this tool (do these manually):
/// - Occlusion (_OcclusionMap): HDRP/Lit expects a packed Mask Map (R=Metallic, G=Occlusion,
///   B=Detail Mask, A=Smoothness), not a standalone AO texture. Any material with an
///   Occlusion Map is logged as a warning and left for manual repacking.
/// - Assets/Modular Houses (M_BlendMaster etc.) - out of scope, see CLAUDE.md.
///
/// Run this only after the HDRP package has been resolved by the Editor (Shader.Find needs
/// "HDRP/Lit" to exist). A backup copy of every converted material is written next to the
/// original, under a sibling "_URP_Backup" folder, before any property is changed.
/// </summary>
public static class URPToHDRPMaterialConverter
{
    // Project-wide. Safe to scan everything: ConvertMaterial only touches materials whose shader
    // is literally "Universal Render Pipeline/Lit", and backup folders are skipped explicitly.
    // Package materials are not included because AssetDatabase.FindAssets over "Assets" ignores
    // the Packages tree.
    private static readonly string[] TargetFolders = { "Assets" };

    private const string UrpLitShaderName = "Universal Render Pipeline/Lit";
    private const string HdrpLitShaderName = "HDRP/Lit";
    private const string BackupFolderName = "_URP_Backup";

    private static Shader _hdrpLit;
    private static int _convertedCount;
    private static int _skippedCount;
    private static List<string> _warnings;

    [MenuItem("Tools/RenderPipeline/Migrate Vehicle Materials to HDRP Lit")]
    public static void ConvertVehicleMaterials()
    {
        _hdrpLit = Shader.Find(HdrpLitShaderName);

        if (_hdrpLit == null)
        {
            Debug.LogError($"URPToHDRPMaterialConverter: Could not find '{HdrpLitShaderName}' shader. " +
                            "Make sure the HDRP package has finished resolving/importing before running this.");
            return;
        }

        _convertedCount = 0;
        _skippedCount = 0;
        _warnings = new List<string>();

        string[] guids = AssetDatabase.FindAssets("t:Material", TargetFolders);

        if (guids.Length == 0)
        {
            Debug.LogWarning($"URPToHDRPMaterialConverter: No materials found in {string.Join(", ", TargetFolders)}");
            return;
        }

        try
        {
            AssetDatabase.StartAssetEditing();

            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);

                // Backups live inside the searched folders; never convert them, or a second
                // run would overwrite the only pristine copy of the original URP materials.
                if (path.Contains(BackupFolderName) || path.Contains("_PreHDRP_Backup"))
                {
                    _skippedCount++;
                    continue;
                }

                Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);

                if (mat == null) continue;

                EditorUtility.DisplayProgressBar(
                    "Converting URP materials to HDRP",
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

        Debug.Log($"URPToHDRPMaterialConverter: Converted {_convertedCount} materials, skipped {_skippedCount}.");

        foreach (string warning in _warnings)
            Debug.LogWarning(warning);
    }

    private static void ConvertMaterial(Material mat, string path)
    {
        if (mat.shader == null || !mat.shader.name.Contains(UrpLitShaderName))
        {
            _skippedCount++;
            return;
        }

        BackupMaterial(path);

        // --- Read every value we need from the URP/Lit material BEFORE switching shaders ---
        Texture baseMap = mat.GetTextureOrNull("_BaseMap");
        Vector2 baseMapScale = mat.HasProperty("_BaseMap") ? mat.GetTextureScale("_BaseMap") : Vector2.one;
        Vector2 baseMapOffset = mat.HasProperty("_BaseMap") ? mat.GetTextureOffset("_BaseMap") : Vector2.zero;
        Color baseColor = mat.GetColorOrDefault("_BaseColor", Color.white);

        float metallic = mat.GetFloatOrDefault("_Metallic", 0f);
        float smoothness = mat.GetFloatOrDefault("_Smoothness", 0.5f);

        Texture normalMap = mat.GetTextureOrNull("_BumpMap");
        float normalScale = mat.GetFloatOrDefault("_BumpScale", 1f);

        bool emissionOn = mat.IsKeywordEnabled("_EMISSION");
        Texture emissionMap = mat.GetTextureOrNull("_EmissionMap");
        Color emissionColor = mat.GetColorOrDefault("_EmissionColor", Color.black);

        float cutoff = mat.GetFloatOrDefault("_Cutoff", 0.5f);
        bool alphaClipOn = mat.GetFloatOrDefault("_AlphaClip", 0f) > 0.5f;

        float surface = mat.GetFloatOrDefault("_Surface", 0f); // 0 = Opaque, 1 = Transparent
        float cull = mat.GetFloatOrDefault("_Cull", 2f); // UnityEngine.Rendering.CullMode: 0=Off,1=Front,2=Back

        Texture occlusionMap = mat.GetTextureOrNull("_OcclusionMap");

        // --- Switch shader ---
        mat.shader = _hdrpLit;

        // --- Base color / albedo ---
        if (baseMap != null && mat.HasProperty("_BaseColorMap"))
        {
            mat.SetTexture("_BaseColorMap", baseMap);
            mat.SetTextureScale("_BaseColorMap", baseMapScale);
            mat.SetTextureOffset("_BaseColorMap", baseMapOffset);
        }
        if (mat.HasProperty("_BaseColor"))
            mat.SetColor("_BaseColor", baseColor);

        // --- Metallic / smoothness ---
        if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", metallic);
        if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);

        // --- Normal map ---
        if (normalMap != null && mat.HasProperty("_NormalMap"))
        {
            mat.SetTexture("_NormalMap", normalMap);
            if (mat.HasProperty("_NormalScale")) mat.SetFloat("_NormalScale", normalScale);
            mat.EnableKeyword("_NORMALMAP");
        }

        // --- Emission ---
        if (emissionOn && mat.HasProperty("_EmissiveColor"))
        {
            mat.SetColor("_EmissiveColor", emissionColor);
            if (emissionMap != null && mat.HasProperty("_EmissiveColorMap"))
                mat.SetTexture("_EmissiveColorMap", emissionMap);

            mat.EnableKeyword("_EMISSIVE_COLOR_MAP");
            mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
        }

        // --- Alpha clip ---
        if (alphaClipOn && mat.HasProperty("_AlphaCutoffEnable"))
        {
            mat.SetFloat("_AlphaCutoffEnable", 1f);
            if (mat.HasProperty("_AlphaCutoff")) mat.SetFloat("_AlphaCutoff", cutoff);
            mat.EnableKeyword("_ALPHATEST_ON");
        }

        // --- Surface type (opaque/transparent) - best effort, verify manually ---
        if (surface > 0.5f && mat.HasProperty("_SurfaceType"))
        {
            mat.SetFloat("_SurfaceType", 1f);
            mat.SetOverrideTag("RenderType", "Transparent");
            mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            _warnings.Add($"[Transparent] {mat.name}: surface set to Transparent in HDRP/Lit - " +
                          "double-check blend mode (Alpha/Additive/Premultiply) in the Inspector.");
        }

        // --- Cull mode - best effort ---
        if (mat.HasProperty("_CullMode"))
            mat.SetFloat("_CullMode", cull);

        // --- Occlusion: NOT migrated, HDRP needs a packed Mask Map ---
        if (occlusionMap != null)
        {
            _warnings.Add($"[MaskMap] {mat.name}: had an Occlusion Map ('{occlusionMap.name}') that was " +
                          "NOT migrated. HDRP/Lit reads AO from the packed Mask Map (R=Metallic, G=AO, " +
                          "B=Detail Mask, A=Smoothness) - repack this texture manually and assign it to Mask Map.");
        }

        // Rebuild keywords, render queue and pass state for HDRP. Setting properties alone is
        // not enough: without this the material renders with stale/absent keywords.
        UnityEngine.Rendering.HighDefinition.HDMaterial.ValidateMaterial(mat);

        EditorUtility.SetDirty(mat);
        _convertedCount++;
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

    // Extension helpers (mirrors the pattern used in ShaderMigrator.cs)
    private static Texture GetTextureOrNull(this Material mat, string name)
        => mat.HasProperty(name) ? mat.GetTexture(name) : null;

    private static Color GetColorOrDefault(this Material mat, string name, Color defaultValue)
        => mat.HasProperty(name) ? mat.GetColor(name) : defaultValue;

    private static float GetFloatOrDefault(this Material mat, string name, float defaultValue)
        => mat.HasProperty(name) ? mat.GetFloat(name) : defaultValue;
}
