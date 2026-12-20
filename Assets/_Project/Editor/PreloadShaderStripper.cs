using System.Collections.Generic;
using UnityEditor.Build;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace Supermarket.Editor
{
    /// <summary>
    /// Strips shader variants that are not in the preloaded ShaderVariantCollection.
    /// </summary>
    public class PreloadShaderStripper : IPreprocessShaders
    {
        private static ShaderVariantCollection _preloadCollection;
        private static HashSet<ShaderVariantKey> _allowedVariants;
        private static int _strippedCount;
        private static int _keptCount;

        public int callbackOrder => 0;

        public void OnProcessShader(Shader shader, ShaderSnippetData snippet, IList<ShaderCompilerData> data)
        {
            if (!IsModularHousesShader(shader))
                return;

            if (_allowedVariants == null)
                BuildAllowedVariantsSet();

            if (_allowedVariants == null || _allowedVariants.Count == 0)
                return;

            for (int i = data.Count - 1; i >= 0; i--)
            {
                var key = new ShaderVariantKey(shader, snippet.passType, data[i].shaderKeywordSet);

                if (!_allowedVariants.Contains(key))
                {
                    data.RemoveAt(i);
                    _strippedCount++;
                }
                else
                {
                    _keptCount++;
                }
            }
        }

        private static bool IsModularHousesShader(Shader shader)
        {
            var path = UnityEditor.AssetDatabase.GetAssetPath(shader);
            return path.Contains("Modular Houses");
        }

        private static void BuildAllowedVariantsSet()
        {
            _allowedVariants = new HashSet<ShaderVariantKey>();
            _strippedCount = 0;
            _keptCount = 0;

            var graphicsSettings = GraphicsSettings.GetGraphicsSettings();
            var preloadedShadersProperty = new UnityEditor.SerializedObject(graphicsSettings)
                .FindProperty("m_PreloadedShaders");

            for (int i = 0; i < preloadedShadersProperty.arraySize; i++)
            {
                var collection = preloadedShadersProperty.GetArrayElementAtIndex(i)
                    .objectReferenceValue as ShaderVariantCollection;

                if (collection == null)
                    continue;

                _preloadCollection = collection;
                AddCollectionVariants(collection);
            }

            if (_preloadCollection != null)
                Debug.Log($"[PreloadShaderStripper] Loaded {_allowedVariants.Count} allowed variants from {_preloadCollection.name}");
        }

        private static void AddCollectionVariants(ShaderVariantCollection collection)
        {
            var serialized = new UnityEditor.SerializedObject(collection);
            var shadersProperty = serialized.FindProperty("m_Shaders");

            for (int i = 0; i < shadersProperty.arraySize; i++)
            {
                var shaderEntry = shadersProperty.GetArrayElementAtIndex(i);
                var shaderRef = shaderEntry.FindPropertyRelative("first").objectReferenceValue as Shader;

                if (shaderRef == null)
                    continue;

                var variantsProperty = shaderEntry.FindPropertyRelative("second.variants");

                for (int j = 0; j < variantsProperty.arraySize; j++)
                {
                    var variant = variantsProperty.GetArrayElementAtIndex(j);
                    var keywords = variant.FindPropertyRelative("keywords").stringValue;
                    var passType = (PassType)variant.FindPropertyRelative("passType").intValue;

                    var key = new ShaderVariantKey(shaderRef, passType, keywords);
                    _allowedVariants.Add(key);
                }
            }
        }

        [UnityEditor.Callbacks.PostProcessBuild]
        private static void OnPostProcessBuild(UnityEditor.BuildTarget target, string path)
        {
            if (_allowedVariants != null && _allowedVariants.Count > 0)
            {
                Debug.Log($"[PreloadShaderStripper] Build complete. Kept: {_keptCount}, Stripped: {_strippedCount}");
            }

            _allowedVariants = null;
            _preloadCollection = null;
        }

        private readonly struct ShaderVariantKey
        {
            private readonly int _shaderInstanceId;
            private readonly PassType _passType;
            private readonly string _keywords;

            public ShaderVariantKey(Shader shader, PassType passType, ShaderKeywordSet keywordSet)
            {
                _shaderInstanceId = shader.GetInstanceID();
                _passType = passType;
                _keywords = GetSortedKeywords(shader, keywordSet);
            }

            public ShaderVariantKey(Shader shader, PassType passType, string keywords)
            {
                _shaderInstanceId = shader.GetInstanceID();
                _passType = passType;
                _keywords = NormalizeKeywords(keywords);
            }

            private static string GetSortedKeywords(Shader shader, ShaderKeywordSet keywordSet)
            {
                var keywords = new List<string>();
                foreach (var kw in keywordSet.GetShaderKeywords())
                {
                    if (kw.IsValid())
                        keywords.Add(kw.name);
                }
                keywords.Sort();
                return string.Join(" ", keywords);
            }

            private static string NormalizeKeywords(string keywords)
            {
                if (string.IsNullOrEmpty(keywords))
                    return string.Empty;

                var parts = keywords.Split(' ');
                System.Array.Sort(parts);
                return string.Join(" ", parts);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = 17;
                    hash = hash * 31 + _shaderInstanceId;
                    hash = hash * 31 + (int)_passType;
                    hash = hash * 31 + (_keywords?.GetHashCode() ?? 0);
                    return hash;
                }
            }

            public override bool Equals(object obj)
            {
                if (obj is ShaderVariantKey other)
                {
                    return _shaderInstanceId == other._shaderInstanceId
                        && _passType == other._passType
                        && _keywords == other._keywords;
                }
                return false;
            }
        }
    }
}
