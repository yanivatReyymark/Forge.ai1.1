using UnityEditor;
using UnityEngine;
using JBooth.MicroSplat;

namespace Realscape.Extraction
{
    //================================================================================
    // Automates the MicroSplat template-material setup that is otherwise done by hand in
    // the material inspector (one shader regeneration for everything that changed) :
    //
    //   Tessellation
    //     1. Features : Displacement Mode = Tessellation      (keyword _TESSDISTANCE)
    //     2. Per-Texture : Tess Offset enabled               (keyword _PERTEXTESSOFFSET)
    //     3. Settings : displacement amount + min/max distance (_TessData1.y, _TessData2.xy)
    //     4. Per-Texture : "Compute All" - ideal Tess Offset per texture written into the
    //        MicroSplatPropData (row 6, channel B = -mean height, exactly like the button)
    //
    //   Global Tint (distance fade) - see MicroSplatGlobalTintLite
    //     5. Features : Global Tint enabled                   (keyword _GLOBALTINT)
    //     6. Settings : fade start / end distances + near / far strength (_GlobalTintFade)
    //
    // Lives in the Editor folder because MicroSplat's editor code is an editor-only assembly;
    // MicroSplatIntegration (runtime assembly) reaches it through reflection.
    //================================================================================
    public static class MicroSplatMaterialSetup
    {
        const string tessellationKeyword = "_TESSDISTANCE";
        const string perTexOffsetKeyword = "_PERTEXTESSOFFSET";
        const string globalTintKeyword = "_GLOBALTINT";
        const int tessPropRow = 6;                      // displace (R), up bias (G), offset (B)
        const int offsetChannel = 2;                    // Channel.B
        static readonly Color tessPropDefaults = new Color(1.0f, 0.0f, 0.0f, 0.5f);

        // Returns true when the template material was changed (keywords / shader / values)
        public static bool Apply(Material templateMaterial,
                                 bool tessellation, float tessDisplacement, float tessMinDistance, float tessMaxDistance,
                                 bool globalTint, float tintFadeStart, float tintFadeEnd, float tintNearStrength, float tintFarStrength)
        {
            if (templateMaterial == null)
                return false;

            MicroSplatKeywords keywords = MicroSplatUtilities.FindOrCreateKeywords(templateMaterial);
            if (keywords == null)
            {
                Debug.LogWarning("[MicroSplatMaterialSetup] No MicroSplat keywords asset for material '" + templateMaterial.name + "'.");
                return false;
            }

            //---- feature keywords -> one shader regeneration when anything changed
            bool recompile = false;
            if (tessellation)
            {
                if (!keywords.IsKeywordEnabled(tessellationKeyword))
                {
                    keywords.DisableKeyword("_TESSONLYDISPLACE"); // the displacement modes are exclusive
                    keywords.DisableKeyword("_TESSEDGE");
                    keywords.EnableKeyword(tessellationKeyword);
                    recompile = true;
                }
                if (!keywords.IsKeywordEnabled(perTexOffsetKeyword))
                {
                    keywords.EnableKeyword(perTexOffsetKeyword);
                    recompile = true;
                }
            }
            if (globalTint && !keywords.IsKeywordEnabled(globalTintKeyword))
            {
                keywords.EnableKeyword(globalTintKeyword);
                recompile = true;
            }

            if (recompile)
            {
                EditorUtility.SetDirty(keywords);
                new MicroSplatShaderGUI.MicroSplatCompiler().Compile(templateMaterial);
                Debug.Log("[MicroSplatMaterialSetup] Updated the features of '" + templateMaterial.name + "' (" +
                          (tessellation ? "tessellation + per-texture Tess Offset " : "") + (globalTint ? "global tint" : "") + ") and regenerated its shader.");
            }

            bool changed = recompile;

            //---- tessellation values + ideal per-texture offsets
            if (tessellation)
            {
                if (templateMaterial.HasProperty("_TessData1") && templateMaterial.HasProperty("_TessData2"))
                {
                    Vector4 td1 = templateMaterial.GetVector("_TessData1"); // tess, displacement, mipBias, edge length
                    Vector4 td2 = templateMaterial.GetVector("_TessData2"); // min distance, max distance, shaping, up bias
                    if (td1.y != tessDisplacement || td2.x != tessMinDistance || td2.y != tessMaxDistance)
                    {
                        td1.y = tessDisplacement;
                        td2.x = tessMinDistance;
                        td2.y = tessMaxDistance;
                        templateMaterial.SetVector("_TessData1", td1);
                        templateMaterial.SetVector("_TessData2", td2);
                        changed = true;
                    }
                }
                else
                {
                    Debug.LogWarning("[MicroSplatMaterialSetup] '_TessData1/_TessData2' not found on '" + templateMaterial.name + "' after compile - tessellation settings not applied.");
                }

                changed |= ComputeIdealOffsets(templateMaterial);
            }

            //---- global tint fade distances + strengths
            if (globalTint)
            {
                if (templateMaterial.HasProperty("_GlobalTintFade"))
                {
                    Vector4 fade = templateMaterial.GetVector("_GlobalTintFade"); // start, end, near strength, far strength
                    if (fade.x != tintFadeStart || fade.y != tintFadeEnd || fade.z != tintNearStrength || fade.w != tintFarStrength)
                    {
                        fade.x = tintFadeStart;
                        fade.y = tintFadeEnd;
                        fade.z = tintNearStrength;
                        fade.w = tintFarStrength;
                        templateMaterial.SetVector("_GlobalTintFade", fade);
                        changed = true;
                    }
                }
                else
                {
                    Debug.LogWarning("[MicroSplatMaterialSetup] '_GlobalTintFade' not found on '" + templateMaterial.name + "' after compile - is the MicroSplatGlobalTintLite module present?");
                }
            }

            if (changed)
                EditorUtility.SetDirty(templateMaterial);
            return changed;
        }

        // "Compute All" : ideal Tess Offset of every texture of the array into the prop data
        static bool ComputeIdealOffsets(Material templateMaterial)
        {
            MicroSplatPropData propData = MicroSplatShaderGUI.FindOrCreatePropTex(templateMaterial);
            Texture2DArray diffuseArray = templateMaterial.GetTexture("_Diffuse") as Texture2DArray;
            if (propData == null || diffuseArray == null)
            {
                Debug.LogWarning("[MicroSplatMaterialSetup] Prop data or diffuse texture array missing on '" + templateMaterial.name + "' - Tess Offsets not computed.");
                return false;
            }

            // same initialization the per-texture GUI does on first use (row 6 defaults, row 15 = init flag)
            if (propData.GetValue(tessPropRow, 15) == new Color(0, 0, 0, 0))
            {
                for (int i = 0; i < propData.maxTextures; ++i)
                    propData.SetValue(i, tessPropRow, tessPropDefaults);
                propData.SetValue(tessPropRow, 15, Color.white);
            }

            bool changed = false;
            for (int i = 0; i < diffuseArray.depth && i < propData.maxTextures; ++i)
            {
                float offset = IdealOffset(diffuseArray, i);
                if (!Mathf.Approximately(propData.GetValue(i, tessPropRow)[offsetChannel], offset))
                {
                    propData.SetValue(i, tessPropRow, offsetChannel, offset);
                    changed = true;
                }
            }
            EditorUtility.SetDirty(propData);
            Debug.Log("[MicroSplatMaterialSetup] Computed the ideal Tess Offset of " + diffuseArray.depth + " texture(s).");
            return changed;
        }

        // Identical to MicroSplatTessellation.IdealOffset(Texture2DArray, int) : -mean(height),
        // the height being the alpha of the diffuse array slice (read through the ExtractHeight shader)
        static float IdealOffset(Texture2DArray array, int index)
        {
            Shader extract = Shader.Find("Hidden/MicroSplat/ExtractHeight");
            if (extract == null)
            {
                Debug.LogWarning("[MicroSplatMaterialSetup] 'Hidden/MicroSplat/ExtractHeight' shader not found (tessellation module missing?).");
                return 0.0f;
            }

            Material material = new Material(extract);
            material.SetInt("index", index);
            RenderTexture rt = new RenderTexture(128, 128, 0, RenderTextureFormat.ARGB32);
            Graphics.Blit(array, rt, material);

            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = rt;
            Texture2D tex = new Texture2D(128, 128);
            tex.ReadPixels(new Rect(0, 0, 128, 128), 0, 0);
            tex.Apply();
            RenderTexture.active = previous;
            rt.Release();
            Object.DestroyImmediate(rt);
            Object.DestroyImmediate(material);

            Color[] colors = tex.GetPixels();
            Object.DestroyImmediate(tex);
            float h = 0.0f;
            for (int i = 0; i < colors.Length; ++i)
                h += colors[i].a;
            h /= colors.Length;
            return -h;
        }
    }
}
