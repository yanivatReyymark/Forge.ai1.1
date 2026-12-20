using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;
using JBooth.MicroSplat;

namespace Realscape.Extraction
{
    //================================================================================
    // MicroSplat feature module : "Global Tint (distance fade)".
    //
    // MicroSplat builds every generated shader from all FeatureDescriptor subclasses in the
    // project, so this class injects itself at generation time. The MicroSplat template already
    // contains the call site
    //     #if _GLOBALTINT && !_PERTEXGLOBALTINTSTRENGTH
    //        BLEND_GLOBAL_TINT(albedo.rgb, config, camDist, globalSlopeFilter, noiseUV)
    //     #endif
    // (used by the paid Global Texturing module). This module defines the _GLOBALTINT feature
    // and the BLEND_GLOBAL_TINT macro itself : a per-pixel lerp from the splat albedo to a
    // terrain-space tint texture (the source imagery : satellite / drone orthophoto) driven by camera distance.
    //
    // Per terrain texture : MicroSplatGlobalTintTile (runtime component) keeps _GlobalTintTex
    // set on each terrain's material instance. Do not install the official Global Texturing
    // module next to this one - both define _GLOBALTINT.
    //================================================================================
    public class MicroSplatGlobalTintLite : FeatureDescriptor
    {
        const string sDefine = "__MICROSPLAT_GLOBALTINT_LITE__";

        static MicroSplatGlobalTintLite()
        {
            MicroSplatDefines.InitDefine(sDefine);
        }

        [UnityEditor.Callbacks.PostProcessScene(0)]
        public static void OnPostprocessScene()
        {
            MicroSplatDefines.InitDefine(sDefine);
        }

        public override string ModuleName() { return "Global Tint (distance fade)"; }
        public override string GetVersion() { return "3.9"; }

        public enum DefineFeature
        {
            _GLOBALTINT = 0,
            kNumFeatures,
        }

        public bool globalTint;

        static readonly GUIContent CGlobalTint = new GUIContent("Global Tint (distance fade)",
            "Lerp the splat albedo towards a terrain-space tint texture (the source imagery : satellite / drone orthophoto) with camera distance.\nThe texture is set per terrain by the MicroSplatGlobalTintTile component.");
        static readonly GUIContent CGlobalTintTex = new GUIContent("Tint Texture", "Terrain-space color texture (set per terrain by MicroSplatGlobalTintTile - this is only the template default).");

        //---- feature names (same scheme as the built-in modules)

        static Dictionary<DefineFeature, string> sFeatureNames = new Dictionary<DefineFeature, string>();

        public static string GetFeatureName(DefineFeature feature)
        {
            string value;
            if (sFeatureNames.TryGetValue(feature, out value))
                return value;
            string name = System.Enum.GetName(typeof(DefineFeature), feature);
            sFeatureNames[feature] = name;
            return name;
        }

        public static bool HasFeature(string[] keywords, DefineFeature feature)
        {
            string f = GetFeatureName(feature);
            for (int i = 0; i < keywords.Length; i++)
            {
                if (keywords[i] == f)
                    return true;
            }
            return false;
        }

        //---- GUI

        public override void DrawFeatureGUI(MicroSplatKeywords keywords)
        {
            globalTint = EditorGUILayout.Toggle(CGlobalTint, globalTint);
        }

        public override void DrawShaderGUI(MicroSplatShaderGUI shaderGUI, MicroSplatKeywords keywords, Material mat, MaterialEditor materialEditor, MaterialProperty[] props)
        {
            if (!globalTint)
                return;
            if (!MicroSplatUtilities.DrawRollup("Global Tint (distance fade)"))
                return;

            Object[] targets = { mat };
            MaterialProperty texture = MaterialEditor.GetMaterialProperty(targets, "_GlobalTintTex");
            MaterialProperty fade = MaterialEditor.GetMaterialProperty(targets, "_GlobalTintFade");

            if (texture != null && texture.name == "_GlobalTintTex")
                materialEditor.TexturePropertySingleLine(CGlobalTintTex, texture);

            if (fade != null && fade.name == "_GlobalTintFade")
            {
                Vector4 value = fade.vectorValue;
                EditorGUI.BeginChangeCheck();
                value.x = EditorGUILayout.FloatField(new GUIContent("Fade Start (m)", "Camera distance where the tint starts to show"), value.x);
                value.y = EditorGUILayout.FloatField(new GUIContent("Fade End (m)", "Camera distance where the tint reaches full strength"), value.y);
                value.z = EditorGUILayout.Slider(new GUIContent("Near Strength", "Tint amount up to the fade start (0 = splats only, 1 = pure tint texture)"), value.z, 0.0f, 1.0f);
                value.w = EditorGUILayout.Slider(new GUIContent("Far Strength", "Tint amount from the fade end on (0 = splats only, 1 = pure tint texture)"), value.w, 0.0f, 1.0f);
                if (EditorGUI.EndChangeCheck())
                    fade.vectorValue = value;
            }
        }

        //---- keywords

        public override string[] Pack()
        {
            List<string> features = new List<string>();
            if (globalTint)
                features.Add(GetFeatureName(DefineFeature._GLOBALTINT));
            return features.ToArray();
        }

        public override void Unpack(string[] keywords)
        {
            globalTint = HasFeature(keywords, DefineFeature._GLOBALTINT);
        }

        //---- shader generation (code embedded - no .txt lookup needed)

        const string properties =
@"      _GlobalTintTex (""Global Tint Texture"", 2D) = ""black"" {}
      _GlobalTintFade (""Global Tint Fade (start, end, near strength, far strength)"", Vector) = (60, 400, 0, 1)
";

        const string cbuffer =
@"      half4 _GlobalTintFade;
";

        const string functions =
@"      TEXTURE2D(_GlobalTintTex);

      // albedo <- lerp(albedo, tint texture, strength) with strength going from the near value (up to
      // the fade start) to the far value (from the fade end on) : e.g. near 0 / far 1 = splats close
      // up, pure imagery in the distance
      #define BLEND_GLOBAL_TINT(albedo, config, camDist, slopeFilter, noiseUV) \
      { \
         half3 globalTintColor = SAMPLE_TEXTURE2D(_GlobalTintTex, sampler_Diffuse, config.uv).rgb; \
         half globalTintFade = saturate((camDist - _GlobalTintFade.x) / max(_GlobalTintFade.y - _GlobalTintFade.x, 0.001)); \
         globalTintFade = globalTintFade * globalTintFade * (3.0 - 2.0 * globalTintFade); \
         half globalTintAmount = lerp(_GlobalTintFade.z, _GlobalTintFade.w, globalTintFade) * slopeFilter; \
         albedo = lerp(albedo, globalTintColor, globalTintAmount); \
      }
";

        public override void InitCompiler(string[] paths) { }

        public override void WriteProperties(string[] features, StringBuilder sb)
        {
            if (globalTint)
                sb.AppendLine(properties);
        }

        public override void WritePerMaterialCBuffer(string[] features, StringBuilder sb)
        {
            if (globalTint)
                sb.AppendLine(cbuffer);
        }

        public override void WriteFunctions(string[] features, StringBuilder sb)
        {
            if (globalTint)
                sb.AppendLine(functions);
        }

        public override void ComputeSampleCounts(string[] features, ref int arraySampleCount, ref int textureSampleCount, ref int maxSamples, ref int tessellationSamples, ref int depTexReadLevel)
        {
            if (globalTint)
                textureSampleCount++;
        }
    }
}
