using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Shrinks photogrammetry environment scenes by moving data that was serialized *into* the .unity
/// file back out into ordinary assets, and by dropping authoring data the runtime does not need.
///
/// Why this exists
/// ---------------
/// Environments exported from an external photogrammetry pipeline arrive with almost everything
/// inlined into the scene. Measured on the two in this project:
///
///   Taiwan-1.14.0.unity   3.9 GB   1,640 embedded textures = 3,774 MB (99.2% of the file)
///   GivatNili060826.unity  99 MB   16 embedded TerrainData + their internal textures
///
/// Taiwan's textures break down by who holds them:
///   751 on Materials .............. the tile albedos, genuinely needed at runtime
///   849 on MonoBehaviours ......... 1,509 MB on 20 components whose fields are
///                                   pointCloudAsset / photogrametryManifold / elevation /
///                                   groundTexture - the photogrammetry *source*, one per chunk.
///                                   The terrain is already baked, so the runtime never reads it,
///                                   and the script that declared those fields is not in this
///                                   project, so Unity shows them as missing scripts and cannot
///                                   read them either. Realscape regenerates the scene from the
///                                   originals, so removing them here loses nothing.
///    40 on TerrainLayer/TerrainData
///
/// Each operation is a separate menu item on purpose: they are independently verifiable, and the
/// destructive one should be confirmed visually before the slow one is run.
///
/// None of these back the scene up - a multi-GB copy per run is not practical. Commit or copy the
/// scene first.
/// </summary>
public static class SceneSlimmer
{
    private const string OutputRoot = "Assets/_Project/Extracted";
    private const int MaxTextureSize = 1024;
    private const string Menu = "Tools/RenderPipeline/Slim Scene/";

    // =======================================================================================
    // 1. Report
    // =======================================================================================

    [MenuItem(Menu + "1 - Report (no changes)", priority = 200)]
    public static void Report()
    {
        if (!TryGetScene(out Scene scene)) return;

        var missing = CountMissingScripts(scene);
        var terrains = UnityEngine.Object.FindObjectsByType<Terrain>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        int embeddedTerrain = terrains.Count(t => t.terrainData != null &&
                                                  string.IsNullOrEmpty(AssetDatabase.GetAssetPath(t.terrainData)));

        var slots = CollectTextureSlots(scene);
        var embeddedTex = slots.Where(s => IsEmbedded(s.Texture, scene.path))
                               .GroupBy(s => s.Texture.GetInstanceID())
                               .Select(g => (Texture2D)g.First().Texture)
                               .ToList();

        long rawBytes = embeddedTex.Sum(t => (long)t.width * t.height * BytesPerPixel(t.format));

        Debug.Log(
            $"[SlimScene] {scene.path}  ({new FileInfo(scene.path).Length / 1048576} MB on disk)\n" +
            $"  missing-script components : {missing.total} on {missing.objects} GameObjects\n" +
            $"  Terrains                  : {terrains.Length}, of which {embeddedTerrain} have TerrainData embedded in the scene\n" +
            $"  embedded textures reachable from materials/components : {embeddedTex.Count} (~{rawBytes / 1048576} MB raw)\n" +
            (embeddedTex.Count > 0
                ? "    resolutions: " + string.Join(", ", embeddedTex.GroupBy(t => (t.width, t.height))
                        .OrderByDescending(g => g.Count()).Take(6)
                        .Select(g => $"{g.Key.width}x{g.Key.height} x{g.Count()}")) + "\n" +
                  "    no mipmaps : " + embeddedTex.Count(t => t.mipmapCount <= 1) + "\n"
                : "") +
            "  NOTE: textures held by missing-script components are invisible to this count - " +
            "Unity cannot read the fields. Step 2 releases them.");
    }

    // =======================================================================================
    // 2. Drop the photogrammetry source (missing-script components)
    // =======================================================================================

    [MenuItem(Menu + "2 - Remove Missing-Script Components", priority = 201)]
    public static void RemoveMissingScripts()
    {
        if (!TryGetScene(out Scene scene)) return;

        int removed = 0, touched = 0;
        foreach (var root in scene.GetRootGameObjects())
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                int n = GameObjectUtility.RemoveMonoBehavioursWithMissingScript(t.gameObject);
                if (n > 0) { removed += n; touched++; }
            }
        }

        if (removed == 0) { Debug.Log("[SlimScene] No missing-script components found."); return; }

        // The textures those components held are now referenced by nothing. Unity drops
        // unreferenced embedded objects when it writes the scene, so the space comes back on save
        // rather than immediately.
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);

        Debug.Log($"[SlimScene] removed {removed} missing-script components from {touched} GameObjects.\n" +
                  $"    scene is now {new FileInfo(scene.path).Length / 1048576} MB");
    }

    // =======================================================================================
    // 3. Pull TerrainData out of the scene
    // =======================================================================================

    [MenuItem(Menu + "3 - Extract TerrainData to Assets", priority = 202)]
    public static void ExtractTerrainData()
    {
        if (!TryGetScene(out Scene scene)) return;

        string dir = $"{OutputRoot}/{Path.GetFileNameWithoutExtension(scene.path)}/Terrain";
        Directory.CreateDirectory(dir);

        var terrains = UnityEngine.Object.FindObjectsByType<Terrain>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        int moved = 0, layersSaved = 0, layersShared = 0;

        // Seeded from disk so a re-run cannot reuse - and overwrite - a name it wrote last time.
        var used = new HashSet<string>(Directory.Exists(dir)
            ? Directory.GetFiles(dir).Where(f => !f.EndsWith(".meta")).Select(Path.GetFileNameWithoutExtension)
            : Enumerable.Empty<string>());

        // TerrainLayers must become assets FIRST.
        //
        // A TerrainData that lives in an .asset file cannot reference an object that lives in the
        // scene. Moving the TerrainData while its layers were still scene-embedded silently nulled
        // every layer slot - the terrain kept its heightmap and splatmap and still reported
        // "layers=2", but both entries were null and the surface lost its textures. Recovering the
        // pairing afterwards meant reading the original scene back out of git and matching layers
        // to chunks by average texture colour. Do it in this order and none of that arises.
        var layerAssets = new Dictionary<TerrainLayer, TerrainLayer>();
        var bySignature = new Dictionary<string, TerrainLayer>();

        try
        {
            AssetDatabase.StartAssetEditing();

            foreach (var terrain in terrains)
            {
                var data = terrain.terrainData;
                if (data == null) continue;

                var layers = data.terrainLayers;
                for (int i = 0; i < layers.Length; i++)
                {
                    var layer = layers[i];
                    if (layer == null || !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(layer))) continue;
                    if (layerAssets.ContainsKey(layer)) continue;

                    // Environments generated per chunk repeat one shared layer (a vegetation layer,
                    // typically) once per chunk. Identical layers collapse to a single asset.
                    string signature = LayerSignature(layer);
                    if (bySignature.TryGetValue(signature, out var shared))
                    {
                        layerAssets[layer] = shared;
                        layersShared++;
                        continue;
                    }

                    var copy = UnityEngine.Object.Instantiate(layer);
                    copy.name = SafeName(string.IsNullOrEmpty(layer.name) ? $"Layer_{terrain.name}_{i}" : $"Layer_{layer.name}_{terrain.name}", used, layersSaved);
                    AssetDatabase.CreateAsset(copy, $"{dir}/{copy.name}.terrainlayer");
                    layerAssets[layer] = copy;
                    bySignature[signature] = copy;
                    layersSaved++;
                }
            }

            // Re-point before the TerrainData moves.
            foreach (var terrain in terrains)
            {
                var data = terrain.terrainData;
                if (data == null) continue;

                var layers = data.terrainLayers;
                bool changed = false;
                for (int i = 0; i < layers.Length; i++)
                    if (layers[i] != null && layerAssets.TryGetValue(layers[i], out var asset)) { layers[i] = asset; changed = true; }

                if (changed) { data.terrainLayers = layers; EditorUtility.SetDirty(data); }
            }

            foreach (var terrain in terrains)
            {
                var data = terrain.terrainData;
                if (data == null || !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(data))) continue;

                string name = SafeName(string.IsNullOrEmpty(data.name) ? terrain.name : data.name, used, moved);

                // CreateAsset moves this very instance into the new file, so every reference to it
                // - the Terrain, the TerrainCollider, and the alphamap/heightmap textures it owns
                // internally - follows automatically. No re-pointing needed.
                AssetDatabase.CreateAsset(data, $"{dir}/{name}.asset");
                moved++;
            }
        }
        finally
        {
            AssetDatabase.StopAssetEditing();
        }

        int nullSlots = terrains.Where(t => t.terrainData != null)
                                .Sum(t => t.terrainData.terrainLayers.Count(l => l == null));
        if (nullSlots > 0)
            Debug.LogError($"[SlimScene] {nullSlots} terrain layer slots came out null - the surface will render untextured. " +
                           "Restore the scene and re-run; do not save over it.");
        else
            Debug.Log($"[SlimScene] terrain layers: {layersSaved} saved as assets, {layersShared} collapsed onto a shared one, 0 null slots.");

        if (moved == 0) { Debug.Log("[SlimScene] No embedded TerrainData found."); return; }

        AssetDatabase.SaveAssets();
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);

        Debug.Log($"[SlimScene] moved {moved} TerrainData out to {dir}\n" +
                  $"    scene is now {new FileInfo(scene.path).Length / 1048576} MB");
    }

    // =======================================================================================
    // 4. Extract and compress the remaining embedded textures
    // =======================================================================================

    [MenuItem(Menu + "4 - Extract and Compress Textures", priority = 203)]
    public static void ExtractTextures()
    {
        if (!TryGetScene(out Scene scene)) return;

        var groups = CollectTextureSlots(scene)
            .Where(s => IsEmbedded(s.Texture, scene.path))
            .GroupBy(s => s.Texture.GetInstanceID())
            .ToList();

        if (groups.Count == 0) { Debug.Log("[SlimScene] No embedded textures found."); return; }

        string dir = $"{OutputRoot}/{Path.GetFileNameWithoutExtension(scene.path)}/Textures";
        Directory.CreateDirectory(dir);

        var byHash = new Dictionary<string, string>();
        var written = new Dictionary<int, string>();

        // Seeded from what is already on disk, not empty.
        //
        // Unnamed textures fall back to "asset_00000", "asset_00001", ... counted from zero. With a
        // fresh set each run, a second pass restarts that counter and File.WriteAllBytes silently
        // overwrites the files the first pass wrote. That is exactly what happened on Taiwan: run 1
        // extracted the 20 terrain-layer textures as asset_00000..asset_00019, run 2 overwrote them
        // with material textures, and the terrain kept pointing at those names - so it rendered
        // fragments of unrelated imagery over black. Nothing errored.
        var used = new HashSet<string>(Directory.Exists(dir)
            ? Directory.GetFiles(dir).Where(f => !f.EndsWith(".meta")).Select(Path.GetFileNameWithoutExtension)
            : Enumerable.Empty<string>());

        int created = 0, deduped = 0, failed = 0;

        try
        {
            AssetDatabase.StartAssetEditing();

            for (int i = 0; i < groups.Count; i++)
            {
                var src = (Texture2D)groups[i].First().Texture;

                if (EditorUtility.DisplayCancelableProgressBar("Extracting textures",
                        $"{i + 1} / {groups.Count}   {src.width}x{src.height} {src.format}",
                        (float)i / groups.Count))
                {
                    Debug.LogWarning("[SlimScene] cancelled - re-run to finish, extracted textures are skipped.");
                    break;
                }

                try
                {
                    byte[] bytes = Encode(src, out string ext);
                    if (bytes == null) { failed++; continue; }

                    string hash = Hash(bytes);
                    if (byHash.TryGetValue(hash, out string existing))
                    {
                        written[src.GetInstanceID()] = existing;
                        deduped++;
                        continue;
                    }

                    string path = $"{dir}/{SafeName(src.name, used, i)}{ext}";
                    File.WriteAllBytes(path, bytes);
                    byHash[hash] = path;
                    written[src.GetInstanceID()] = path;
                    created++;
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[SlimScene] '{src.name}' {src.width}x{src.height} {src.format}: {e.Message}");
                    failed++;
                }
            }
        }
        finally
        {
            AssetDatabase.StopAssetEditing();
            EditorUtility.ClearProgressBar();
        }

        AssetDatabase.Refresh();
        ApplyImportSettings(byHash.Values.ToList());

        foreach (var group in groups)
        {
            var src = (Texture2D)group.First().Texture;
            if (!written.TryGetValue(src.GetInstanceID(), out string path)) continue;

            var replacement = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (replacement == null) continue;

            foreach (var slot in group) slot.Assign(replacement);
        }

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();

        Debug.Log($"[SlimScene] textures: created={created} deduped={deduped} failed={failed}\n" +
                  $"    scene is now {new FileInfo(scene.path).Length / 1048576} MB\n    assets in {dir}");
    }

    // =======================================================================================
    // Slot collection
    // =======================================================================================

    private abstract class TextureSlot
    {
        public Texture2D Texture;
        public abstract void Assign(Texture2D replacement);
    }

    private class MaterialSlot : TextureSlot
    {
        public Material Material; public string Property;
        public override void Assign(Texture2D r) { Material.SetTexture(Property, r); EditorUtility.SetDirty(Material); }
    }

    private class LayerSlot : TextureSlot
    {
        public TerrainLayer Layer; public int Which;
        public override void Assign(Texture2D r)
        {
            if (Which == 0) Layer.diffuseTexture = r;
            else if (Which == 1) Layer.normalMapTexture = r;
            else Layer.maskMapTexture = r;
            EditorUtility.SetDirty(Layer);
        }
    }

    /// <summary>A plain serialized object-reference field on any component.</summary>
    private class PropertySlot : TextureSlot
    {
        public UnityEngine.Object Owner; public string PropertyPath;
        public override void Assign(Texture2D r)
        {
            var so = new SerializedObject(Owner);
            var p = so.FindProperty(PropertyPath);
            if (p == null) return;
            p.objectReferenceValue = r;
            so.ApplyModifiedPropertiesWithoutUndo();
        }
    }

    private static List<TextureSlot> CollectTextureSlots(Scene scene)
    {
        var slots = new List<TextureSlot>();
        var roots = scene.GetRootGameObjects();

        // Materials and terrain layers hold their textures in shader properties / typed fields,
        // which do not show up as serialized object references on the component.
        //
        // These are gathered by walking Renderers and Terrains directly rather than through
        // EditorUtility.CollectDependencies. On the Taiwan scene CollectDependencies returned
        // 8 materials while the renderers actually held 793 distinct ones, 792 of them embedded -
        // so the first run extracted 20 textures instead of ~770 and reported success.
        var sources = new List<UnityEngine.Object>();
        foreach (var root in roots)
        {
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
                sources.AddRange(r.sharedMaterials.Where(m => m != null));

            foreach (var terrain in root.GetComponentsInChildren<Terrain>(true))
            {
                if (terrain.terrainData == null) continue;
                sources.AddRange(terrain.terrainData.terrainLayers.Where(l => l != null));
                if (terrain.materialTemplate != null) sources.Add(terrain.materialTemplate);
            }
        }

        foreach (var dep in sources.Distinct())
        {
            if (dep is Material mat && mat.shader != null)
            {
                int count = mat.shader.GetPropertyCount();
                for (int i = 0; i < count; i++)
                {
                    // Enumerating from the shader gives the declared type. Material.HasProperty
                    // would not - it matches on name whatever the type, which has already cost
                    // this project two rounds of silently wrong values.
                    if (mat.shader.GetPropertyType(i) != UnityEngine.Rendering.ShaderPropertyType.Texture) continue;
                    string prop = mat.shader.GetPropertyName(i);
                    if (mat.GetTexture(prop) is Texture2D tex && tex != null)
                        slots.Add(new MaterialSlot { Texture = tex, Material = mat, Property = prop });
                }
            }
            else if (dep is TerrainLayer layer)
            {
                if (layer.diffuseTexture != null) slots.Add(new LayerSlot { Texture = layer.diffuseTexture, Layer = layer, Which = 0 });
                if (layer.normalMapTexture != null) slots.Add(new LayerSlot { Texture = layer.normalMapTexture, Layer = layer, Which = 1 });
                if (layer.maskMapTexture != null) slots.Add(new LayerSlot { Texture = layer.maskMapTexture, Layer = layer, Which = 2 });
            }
        }

        // Everything else: a generic walk over every serialized field of every component. This is
        // what catches textures held directly by scripts, which on Taiwan is the larger share -
        // the earlier material-and-layer-only version saw 771 of 1,640.
        foreach (var root in roots)
        {
            foreach (var component in root.GetComponentsInChildren<Component>(true))
            {
                if (component == null) continue;   // missing script - step 2 handles those

                var so = new SerializedObject(component);
                var it = so.GetIterator();
                while (it.NextVisible(true))
                {
                    if (it.propertyType != SerializedPropertyType.ObjectReference) continue;
                    if (it.objectReferenceValue is not Texture2D tex || tex == null) continue;
                    slots.Add(new PropertySlot { Texture = tex, Owner = component, PropertyPath = it.propertyPath });
                }
            }
        }

        return slots;
    }

    private static bool IsEmbedded(Texture2D tex, string scenePath)
    {
        if (tex == null) return false;
        string path = AssetDatabase.GetAssetPath(tex);
        return string.IsNullOrEmpty(path) || path == scenePath;
    }

    // =======================================================================================
    // Encoding helpers
    // =======================================================================================

    private static readonly TextureFormat[] FloatFormats =
    {
        TextureFormat.RFloat, TextureFormat.RGFloat, TextureFormat.RGBAFloat,
        TextureFormat.RHalf,  TextureFormat.RGHalf,  TextureFormat.RGBAHalf
    };

    private static byte[] Encode(Texture2D src, out string extension)
    {
        bool isFloat = Array.IndexOf(FloatFormats, src.format) >= 0;
        extension = isFloat ? ".exr" : ".png";

        Texture2D readable = MakeReadable(src, isFloat);
        if (readable == null) return null;

        try
        {
            return isFloat ? readable.EncodeToEXR(Texture2D.EXRFlags.CompressZIP) : readable.EncodeToPNG();
        }
        finally
        {
            if (readable != src) UnityEngine.Object.DestroyImmediate(readable);
        }
    }

    /// <summary>
    /// Returns an uncompressed, CPU-readable copy that EncodeToPNG/EXR accept.
    ///
    /// Readable is not enough: textures embedded in a scene are usually readable *and* still
    /// block-compressed (DXT/BC), and EncodeTo refuses compressed formats outright. IsfaiaHDRP's
    /// scene failed 1,794 of 1,851 textures that way. Those go through the GPU blit like
    /// non-readable ones - the GPU decompresses on sampling.
    ///
    /// The blit preserves the stored bytes: Linear read/write for linear data, sRGB read/write for
    /// sRGB textures. An sRGB texture is linearised when sampled, so writing it into a Linear target
    /// would store linear values and every extracted colour map would come out darker.
    /// </summary>
    private static Texture2D MakeReadable(Texture2D src, bool isFloat)
    {
        var format = src.graphicsFormat;
        bool compressed = UnityEngine.Experimental.Rendering.GraphicsFormatUtility.IsCompressedFormat(format);
        if (src.isReadable && !compressed) return src;

        bool srgb = !isFloat && UnityEngine.Experimental.Rendering.GraphicsFormatUtility.IsSRGBFormat(format);

        var rt = RenderTexture.GetTemporary(src.width, src.height, 0,
            isFloat ? RenderTextureFormat.ARGBFloat : RenderTextureFormat.ARGB32,
            srgb ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear);
        var previous = RenderTexture.active;

        try
        {
            Graphics.Blit(src, rt);
            RenderTexture.active = rt;
            var copy = new Texture2D(src.width, src.height,
                isFloat ? TextureFormat.RGBAFloat : TextureFormat.RGBA32, false);
            copy.ReadPixels(new Rect(0, 0, src.width, src.height), 0, 0);
            copy.Apply();
            return copy;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[SlimScene] readback failed for '{src.name}': {e.Message}");
            return null;
        }
        finally
        {
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(rt);
        }
    }

    private static void ApplyImportSettings(List<string> paths)
    {
        try
        {
            AssetDatabase.StartAssetEditing();
            for (int i = 0; i < paths.Count; i++)
            {
                EditorUtility.DisplayProgressBar("Applying import settings", $"{i + 1} / {paths.Count}",
                    (float)i / Mathf.Max(1, paths.Count));

                if (AssetImporter.GetAtPath(paths[i]) is not TextureImporter ti) continue;
                ti.textureType = TextureImporterType.Default;
                ti.mipmapEnabled = true;
                ti.maxTextureSize = MaxTextureSize;
                ti.textureCompression = TextureImporterCompression.Compressed;
                ti.compressionQuality = 50;
                ti.sRGBTexture = paths[i].EndsWith(".png", StringComparison.OrdinalIgnoreCase);

                // Write the .meta and let the single Refresh below do the reimport. SaveAndReimport
                // here would import each texture synchronously - tolerable for a handful, but this
                // runs over ~1,600 of them on the larger environments.
                ti.SaveAndReimport();
            }
        }
        finally
        {
            AssetDatabase.StopAssetEditing();
            EditorUtility.ClearProgressBar();
        }

        AssetDatabase.Refresh();
    }

    // =======================================================================================

    private static bool TryGetScene(out Scene scene)
    {
        scene = EditorSceneManager.GetActiveScene();

        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogError("[SlimScene] Exit play mode first - saving a scene throws while playing.");
            return false;
        }
        if (!scene.IsValid() || string.IsNullOrEmpty(scene.path))
        {
            Debug.LogError("[SlimScene] Open and save the target scene first.");
            return false;
        }
        return true;
    }

    private static (int total, int objects) CountMissingScripts(Scene scene)
    {
        int total = 0, objects = 0;
        foreach (var root in scene.GetRootGameObjects())
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                int n = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject);
                if (n > 0) { total += n; objects++; }
            }
        }
        return (total, objects);
    }

    /// <summary>
    /// Identity for deduplication. Deliberately compares the referenced textures and the tiling,
    /// not the layer's name: chunked exports give every chunk its own copy of the same layer.
    /// </summary>
    private static string LayerSignature(TerrainLayer l) =>
        string.Join("|",
            l.diffuseTexture ? l.diffuseTexture.GetInstanceID().ToString() : "-",
            l.normalMapTexture ? l.normalMapTexture.GetInstanceID().ToString() : "-",
            l.maskMapTexture ? l.maskMapTexture.GetInstanceID().ToString() : "-",
            l.tileSize, l.tileOffset, l.specular, l.metallic, l.smoothness, l.normalScale);

    private static string Hash(byte[] bytes)
    {
        using var md5 = MD5.Create();
        return Convert.ToBase64String(md5.ComputeHash(bytes));
    }

    private static string SafeName(string raw, HashSet<string> used, int index)
    {
        string name = string.IsNullOrWhiteSpace(raw) ? $"asset_{index:D5}" : raw;
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');

        string candidate = name;
        int suffix = 1;
        while (!used.Add(candidate)) candidate = $"{name}_{suffix++}";
        return candidate;
    }

    private static int BytesPerPixel(TextureFormat f) => f switch
    {
        TextureFormat.RGBA32 or TextureFormat.ARGB32 or TextureFormat.BGRA32 or TextureFormat.RFloat => 4,
        TextureFormat.RGB24 => 3,
        TextureFormat.RGBAHalf or TextureFormat.RGFloat => 8,
        TextureFormat.RGBAFloat => 16,
        TextureFormat.RHalf => 2,
        _ => 4
    };
}
