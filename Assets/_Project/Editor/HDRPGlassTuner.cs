using UnityEngine;
using UnityEditor;
using UnityEngine.Rendering.HighDefinition;
using System.Collections.Generic;

/// <summary>
/// Post-migration pass that gives the transparent (glass) materials physically sensible HDRP
/// values. See CLAUDE.md, Render Pipeline Migration.
///
/// The URP -> HDRP converters copy source values faithfully, which is correct as a conversion
/// but leaves glass looking wrong, because the authored URP values were never physically
/// meaningful - several glass materials carried metallic 0.45-0.87. URP's simpler lighting hid
/// that; HDRP does not, and a near-metallic transparent surface reads as an opaque milky sheet
/// draped over the object.
///
/// Run this AFTER either migration menu item. Re-running a migration resets these values, so
/// run this again afterwards. It is idempotent and safe to run repeatedly.
/// </summary>
public static class HDRPGlassTuner
{
    // Glass is a dielectric: metallic must be 0, or it reflects like polished metal.
    private const float GlassMetallic = 0f;

    // Smooth enough to give a clean specular highlight and sky reflection.
    private const float GlassSmoothness = 0.9f;

    // Sensible opacity window for untextured glass. Anything above this stops reading as glass;
    // several house windows came across at 0.87-0.92, i.e. nearly solid.
    private const float MinAlpha = 0.05f;
    private const float MaxAlpha = 0.25f;

    [MenuItem("Tools/RenderPipeline/Tune HDRP Glass Materials")]
    public static void TuneGlass()
    {
        var changed = new List<string>();
        var skipped = new List<string>();

        string[] guids = AssetDatabase.FindAssets("t:Material", new[] { "Assets" });

        try
        {
            AssetDatabase.StartAssetEditing();

            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (path.Contains("_URP_Backup") || path.Contains("_PreHDRP_Backup")) continue;

                var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (mat == null || mat.shader == null || mat.shader.name != "HDRP/Lit") continue;
                if (!mat.HasProperty("_SurfaceType") || mat.GetFloat("_SurfaceType") < 0.5f) continue;

                float oldMetallic = mat.GetFloat("_Metallic");
                float oldSmooth = mat.GetFloat("_Smoothness");
                Color c = mat.GetColor("_BaseColor");
                float oldAlpha = c.a;

                mat.SetFloat("_Metallic", GlassMetallic);
                mat.SetFloat("_Smoothness", GlassSmoothness);

                // Only clamp alpha when the colour itself defines opacity. When a base map is
                // present it supplies the real per-pixel alpha, and overriding the tint's alpha
                // would uniformly wash out geometry the artist masked deliberately.
                bool hasMap = mat.GetTexture("_BaseColorMap") != null;
                if (!hasMap)
                {
                    c.a = Mathf.Clamp(oldAlpha, MinAlpha, MaxAlpha);
                    mat.SetColor("_BaseColor", c);
                }

                // Keep the specular highlight visible through the blend, otherwise very
                // transparent glass loses its reflection entirely and reads as a hole.
                if (mat.HasProperty("_EnableBlendModePreserveSpecularLighting"))
                    mat.SetFloat("_EnableBlendModePreserveSpecularLighting", 1f);

                HDMaterial.ValidateMaterial(mat);
                EditorUtility.SetDirty(mat);

                changed.Add($"{mat.name}: metallic {oldMetallic:F2}->{GlassMetallic:F2}, " +
                            $"smoothness {oldSmooth:F2}->{GlassSmoothness:F2}, " +
                            (hasMap ? $"alpha {oldAlpha:F2} kept (base map drives alpha)"
                                    : $"alpha {oldAlpha:F2}->{c.a:F2}"));
            }
        }
        finally
        {
            AssetDatabase.StopAssetEditing();
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Debug.Log($"HDRPGlassTuner: tuned {changed.Count} transparent material(s).");
        foreach (string s in changed) Debug.Log("   " + s);
        foreach (string s in skipped) Debug.LogWarning("   skipped " + s);
    }
}
