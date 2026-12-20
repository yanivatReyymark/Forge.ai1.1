using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Turns a raw environment exported from Realscape into a scene the simulation can actually drive
/// in. Everything here was worked out by hand on GivatNili060826; this is that sequence made
/// repeatable, because the photogrammetry pipeline produces a new environment regularly and every
/// one of them arrives in the same raw state.
///
/// The five things a raw import is missing, and why each one bites:
///
///   1. Terrain layer     - the sensor custom pass classifies terrain from its splatmap and is
///                          restricted to the Terrain layer. Chunk roots must be on it and their
///                          children must NOT be, or the terrain pass repaints roads and buildings
///                          as ground.
///   2. Colliders         - road and tunnel meshes arrive with none. The truck drove 1.55 m under
///                          the road surface and fell through tunnel junctions.
///   3. MaterialTag       - untagged geometry falls back to the sensor material's own values,
///                          which are the ground class. Every surface reads as ground.
///   4. Spawn point       - the vehicle needs somewhere valid to start.
///   5. Terrain distances - imports arrive with tree/detail distances at 5000, which stalls play.
///
/// Plus the simulation rig: a map does NOT get one - the lobby owns it - so any copy that arrived
/// with the scene is parked inactive (LobbySetup.ParkRig).
///
/// Run order matters: SceneSlimmer first (a multi-GB scene saves too slowly to iterate on), then
/// this.
/// </summary>
public static class EnvironmentPreparer
{

    // Terrain view distances. The defaults on import are 5000, which makes the editor unusable.
    private const float TreeDistance = 150f;
    private const float DetailObjectDistance = 60f;
    private const float HeightmapPixelError = 10f;

    // ---------------------------------------------------------------------------------------
    // Material classification
    // ---------------------------------------------------------------------------------------

    private struct SensorClass
    {
        public Color Segmentation;
        public float NIR;
        public float TemperatureC;
        public float Emissivity;

        public SensorClass(float r, float g, float b, float nir, float tempC, float emissivity)
        {
            Segmentation = new Color(r, g, b, 1f);
            NIR = nir; TemperatureC = tempC; Emissivity = emissivity;
        }
    }

    // Values lifted from the hand-tagged GivatNili060826 so the classes stay consistent between
    // environments - segmentation output is only comparable across scenes if the class colours are.
    private static readonly SensorClass Road     = new SensorClass(1.00f, 0.00f, 0.00f, 0.15f, 35f, 0.93f);
    private static readonly SensorClass Building = new SensorClass(0.00f, 0.35f, 1.00f, 0.40f, 25f, 0.92f);
    private static readonly SensorClass Metal    = new SensorClass(0.60f, 0.30f, 0.10f, 0.60f, 28f, 0.20f);
    private static readonly SensorClass Fence    = new SensorClass(1.00f, 0.40f, 0.70f, 0.60f, 26f, 0.25f);
    private static readonly SensorClass Light    = new SensorClass(1.00f, 0.85f, 0.00f, 0.55f, 34f, 0.85f);
    private static readonly SensorClass Vegetation = new SensorClass(0.05f, 0.58f, 0.00f, 0.85f, 24f, 0.96f);
    private static readonly SensorClass Container = new SensorClass(1.00f, 0.50f, 0.00f, 0.55f, 30f, 0.85f);

    /// <summary>
    /// Matched against the material name, first hit wins, case-insensitive. Order matters:
    /// put the specific patterns above the generic ones.
    /// </summary>
    private static readonly (string pattern, SensorClass cls)[] Rules =
    {
        ("road",       Road),
        ("asphalt",    Road),
        ("street",     Road),
        ("tunnel light", Light),
        ("lamp",       Light),
        ("tunnel",     Building),
        ("concrete",   Building),
        ("fence",      Fence),
        ("rusted",     Metal),
        ("metal",      Metal),
        ("radio",      Metal),
        ("airduct",    Metal),
        ("container",  Container),
        ("tree",       Vegetation),
        ("veg",        Vegetation),
        ("grass",      Vegetation),
        ("foliage",    Vegetation),
        ("leaf",       Vegetation),
    };

    /// <summary>
    /// Anything the rules do not name. Building rather than ground on purpose: an untagged surface
    /// already reads as ground, so defaulting to ground would make the tool look like it worked
    /// while changing nothing. Building is wrong loudly instead of quietly.
    /// </summary>
    private static readonly SensorClass Fallback = Building;

    // ---------------------------------------------------------------------------------------
    // Menu
    // ---------------------------------------------------------------------------------------

    [MenuItem("Tools/Scene/Prepare Imported Environment/Report (no changes)", priority = 100)]
    private static void Report() => Run(dryRun: true);

    [MenuItem("Tools/Scene/Prepare Imported Environment/Prepare", priority = 101)]
    private static void Prepare() => Run(dryRun: false);

    public static void PrepareActiveScene() => Run(dryRun: false);
    public static void ReportActiveScene() => Run(dryRun: true);

    // Step 5 on its own. Prepare does four other things - colliders, MaterialTags, the rig copy -
    // that are already done on the shipped environments and take minutes to redo. Moving the spawn
    // point should not cost that, or it does not get re-run when it needs to be.

    [MenuItem("Tools/Scene/Place Spawn On Road/Current scene", priority = 110)]
    private static void PlaceSpawnHere() => PlaceSpawn(EditorSceneManager.GetActiveScene(), save: true);

    [MenuItem("Tools/Scene/Place Spawn On Road/Report current scene (no changes)", priority = 111)]
    private static void ReportSpawnHere() => PlaceSpawn(EditorSceneManager.GetActiveScene(), save: false);

    [MenuItem("Tools/Scene/Place Spawn On Road/All environment scenes", priority = 112)]
    private static void PlaceSpawnEverywhere()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogError("[Spawn] Exit play mode first.");
            return;
        }

        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        string reopen = EditorSceneManager.GetActiveScene().path;

        foreach (var environment in EnvironmentCatalog.Environments)
        {
            string path = ScenePath(environment.SceneName);
            if (path == null)
            {
                Debug.LogWarning($"[Spawn] '{environment.SceneName}' is not in Build Settings - skipped.");
                continue;
            }

            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            PlaceSpawn(scene, save: true);
        }

        if (!string.IsNullOrEmpty(reopen)) EditorSceneManager.OpenScene(reopen, OpenSceneMode.Single);
    }

    private static string ScenePath(string sceneName)
    {
        foreach (var guid in AssetDatabase.FindAssets($"t:Scene {sceneName}"))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (System.IO.Path.GetFileNameWithoutExtension(path) == sceneName) return path;
        }
        return null;
    }

    private static void PlaceSpawn(Scene scene, bool save)
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogError("[Spawn] Exit play mode first.");
            return;
        }

        if (!scene.IsValid() || string.IsNullOrEmpty(scene.path))
        {
            Debug.LogError("[Spawn] Open and save the environment scene first.");
            return;
        }

        string result = StepSpawnPoint(scene, dryRun: !save);

        if (save)
        {
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
        }

        Debug.Log($"[Spawn] {scene.name}\n{result}\n  {(save ? "scene saved." : "report only - nothing was written.")}");
    }

    private static void Run(bool dryRun)
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogError("[Prepare] Exit play mode first.");
            return;
        }

        Scene scene = EditorSceneManager.GetActiveScene();
        if (!scene.IsValid() || string.IsNullOrEmpty(scene.path))
        {
            Debug.LogError("[Prepare] Open and save the environment scene first.");
            return;
        }

        var log = new List<string> { $"[Prepare] {scene.path}   dryRun={dryRun}" };

        log.Add(StepTerrain(scene, dryRun));
        log.Add(StepColliders(scene, dryRun));
        log.Add(StepMaterialTags(scene, dryRun));
        log.Add(StepRig(scene, dryRun));
        log.Add(StepSpawnPoint(scene, dryRun));

        if (!dryRun)
        {
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            log.Add("  scene saved.");
        }
        else log.Add("  report only - nothing was written.");

        Debug.Log(string.Join("\n", log));
    }

    // ---------------------------------------------------------------------------------------
    // 1. Terrain layer and view distances
    // ---------------------------------------------------------------------------------------

    private static string StepTerrain(Scene scene, bool dryRun)
    {
        int terrainLayer = LayerMask.NameToLayer("Terrain");
        if (terrainLayer < 0) return "  1. terrain      : ERROR - no layer named 'Terrain' in this project";

        var terrains = UnityEngine.Object.FindObjectsByType<Terrain>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        int moved = 0, tuned = 0, childrenFixed = 0;

        foreach (var terrain in terrains)
        {
            var go = terrain.gameObject;

            if (go.layer != terrainLayer)
            {
                if (!dryRun) go.layer = terrainLayer;
                moved++;
            }

            // Children must stay off the Terrain layer. Roads and buildings are parented under the
            // chunks, and a terrain pass that reaches them repaints the whole scene as ground.
            foreach (Transform child in go.transform)
                foreach (var t in child.GetComponentsInChildren<Transform>(true))
                    if (t.gameObject.layer == terrainLayer)
                    {
                        if (!dryRun) t.gameObject.layer = 0;
                        childrenFixed++;
                    }

            if (Math.Abs(terrain.treeDistance - TreeDistance) > 0.5f ||
                Math.Abs(terrain.detailObjectDistance - DetailObjectDistance) > 0.5f)
            {
                if (!dryRun)
                {
                    terrain.treeDistance = TreeDistance;
                    terrain.detailObjectDistance = DetailObjectDistance;
                    terrain.heightmapPixelError = HeightmapPixelError;
                    EditorUtility.SetDirty(terrain);
                }
                tuned++;
            }

            if (terrain.GetComponent<TerrainCollider>() == null && !dryRun)
            {
                var tc = go.AddComponent<TerrainCollider>();
                tc.terrainData = terrain.terrainData;
            }
        }

        return $"  1. terrain      : {terrains.Length} chunks, {moved} moved to layer 'Terrain', " +
               $"{childrenFixed} children moved off it, {tuned} had view distances tuned";
    }

    // ---------------------------------------------------------------------------------------
    // 2. Colliders
    // ---------------------------------------------------------------------------------------

    private static string StepColliders(Scene scene, bool dryRun)
    {
        int added = 0, skipped = 0;

        foreach (var root in scene.GetRootGameObjects())
        {
            // Selected by hierarchy, not by name. Name matching missed 'T Junction 000/001' in
            // Givat Nili and the truck fell through the tunnel there.
            if (root.GetComponent<Terrain>() == null) continue;

            foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh == null) { skipped++; continue; }
                if (filter.GetComponent<Collider>() != null) { skipped++; continue; }
                if (filter.GetComponent<MeshRenderer>() == null) { skipped++; continue; }

                if (!dryRun)
                {
                    var mc = filter.gameObject.AddComponent<MeshCollider>();
                    mc.sharedMesh = filter.sharedMesh;
                }
                added++;
            }
        }

        return $"  2. colliders    : {added} MeshColliders added, {skipped} skipped (already had one, or no mesh)";
    }

    // ---------------------------------------------------------------------------------------
    // 3. MaterialTag, one per material
    // ---------------------------------------------------------------------------------------

    private static string StepMaterialTags(Scene scene, bool dryRun)
    {
        // Tagging per material rather than per object: a photogrammetry scene has thousands of
        // renderers sharing a few hundred materials, and the class is a property of the surface.
        var byMaterial = new Dictionary<Material, List<Renderer>>();

        foreach (var root in scene.GetRootGameObjects())
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                if (r is ParticleSystemRenderer) continue;
                foreach (var m in r.sharedMaterials)
                {
                    if (m == null) continue;
                    if (!byMaterial.TryGetValue(m, out var list)) byMaterial[m] = list = new List<Renderer>();
                    if (!list.Contains(r)) list.Add(r);
                }
            }

        int tagged = 0, already = 0, fellBack = 0;
        var unmatched = new List<string>();

        foreach (var kv in byMaterial)
        {
            var material = kv.Key;
            var cls = Classify(material.name, out bool matched);
            if (!matched) { fellBack++; if (unmatched.Count < 15) unmatched.Add(material.name); }

            foreach (var renderer in kv.Value)
            {
                var existing = renderer.GetComponents<MaterialTag>()
                    .FirstOrDefault(t => new SerializedObject(t).FindProperty("_targetMaterial").objectReferenceValue == material);
                if (existing != null) { already++; continue; }

                if (!dryRun) ApplyTag(renderer.gameObject, material, cls);
                tagged++;
            }
        }

        string tail = unmatched.Count > 0
            ? $"\n                    unmatched (defaulted to Building): {string.Join(", ", unmatched)}" +
              (fellBack > unmatched.Count ? $", +{fellBack - unmatched.Count} more" : "")
            : "";

        return $"  3. material tags: {byMaterial.Count} distinct materials, {tagged} tags added, " +
               $"{already} already tagged, {fellBack} materials matched no rule{tail}";
    }

    private static SensorClass Classify(string materialName, out bool matched)
    {
        string name = materialName.ToLowerInvariant();
        foreach (var (pattern, cls) in Rules)
            if (name.Contains(pattern)) { matched = true; return cls; }

        matched = false;
        return Fallback;
    }

    private static void ApplyTag(GameObject go, Material material, SensorClass cls)
    {
        var tag = go.AddComponent<MaterialTag>();
        var so = new SerializedObject(tag);
        so.FindProperty("_targetMaterial").objectReferenceValue = material;
        so.FindProperty("_segmentationColor").colorValue = cls.Segmentation;

        // Presets are written as Custom with explicit values. The preset enums do not cover every
        // class used here, and a preset silently overwrites the explicit values in OnValidate.
        so.FindProperty("_nirPreset").enumValueIndex = (int)MaterialTag.NIRPreset.Custom;
        so.FindProperty("_nirReflectance").floatValue = cls.NIR;
        so.FindProperty("_thermalPreset").enumValueIndex = (int)MaterialTag.ThermalPreset.Custom;
        so.FindProperty("_thermalTemperatureC").floatValue = cls.TemperatureC;
        so.FindProperty("_thermalEmissivity").floatValue = cls.Emissivity;
        so.FindProperty("_includeChildren").boolValue = false;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    // ---------------------------------------------------------------------------------------
    // 4. Simulation rig
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Maps no longer carry the rig - the lobby owns it and loads maps additively. So this step
    /// now does the opposite of what it used to: instead of copying the rig in, it parks any copy
    /// already there (see LobbySetup.ParkRig).
    /// </summary>
    private static string StepRig(Scene target, bool dryRun)
    {
        string parked = LobbySetup.ParkRig(target, dryRun);
        return "  4. rig          :" + parked.TrimStart().Substring("rig:".Length);
    }

    // ---------------------------------------------------------------------------------------
    // 5. Spawn point
    // ---------------------------------------------------------------------------------------

    private static string StepSpawnPoint(Scene scene, bool dryRun)
    {
        var existing = scene.GetRootGameObjects().FirstOrDefault(r => r.name == "Vehicle Spawn Point");

        var terrains = UnityEngine.Object.FindObjectsByType<Terrain>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        if (terrains.Length == 0) return "  5. spawn point  : no terrain to place it on";

        var b = new Bounds(); bool first = true;
        foreach (var t in terrains)
        {
            var bb = new Bounds(t.transform.position + t.terrainData.size * 0.5f, t.terrainData.size);
            if (first) { b = bb; first = false; } else b.Encapsulate(bb);
        }

        var roads = RoadIndex.Build(terrains);

        if (!FindSpawn(b, terrains, roads, out Vector3 position, out Quaternion rotation, out string surface))
            return "  5. spawn point  : no flat, clear, ground-level spot found - run step 2 first, " +
                   "colliders may not be in place";

        if (dryRun)
            return $"  5. spawn point  : would place at {position} on {surface}\n{roads.Describe()}";

        var go = existing != null ? existing : new GameObject("Vehicle Spawn Point");
        if (existing == null) SceneManager.MoveGameObjectToScene(go, scene);
        // The component is what VehicleSpawnPoint.Find looks for. It used to arrive with the rig
        // copy; now that maps carry no rig, a freshly created point must get it here or it is
        // invisible and the vehicle starts at the prefab's fallback coordinate.
        if (go.GetComponent<VehicleSpawnPoint>() == null) go.AddComponent<VehicleSpawnPoint>();
        go.transform.SetPositionAndRotation(position, rotation);

        return $"  5. spawn point  : {(existing != null ? "moved" : "created")} at {position} on {surface}\n{roads.Describe()}";
    }

    private const int GridResolution = 40;
    private const float MaxHeightAboveTerrain = 1.5f;   // a road deck counts, a roof does not
    private const float MinSurfaceFlatness = 0.94f;     // normal.y; ~20 degrees
    private const float RequiredClearance = 6f;         // metres of open space around the vehicle
    private const float RoadClearAhead = 12f;           // road start: room to drive off, not room to circle
    private const float RoadClearSide = 2.5f;
    private const float RoadSeedWeight = 0.6f;          // splatmap road weight that counts as "on a road"

    // ---------------------------------------------------------------------------------------
    // Road detection
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// What counts as a road, in these environments, is not one thing - the four scenes each carry
    /// different evidence and three of the four carry only some of it:
    ///
    ///   GivatNili090826  132 renderers on road-named materials ('Road_MAT'); splatmap has 2 layers
    ///   GivatNili110926   41 renderers ('Israeli Highway connection MAT') AND a 10-layer splatmap
    ///                     whose layers 0/1 are AsphaltPavedRoad / DirtUnpavedRoad
    ///   Taiwan-1.14.0      0 road-named materials, but a 'RoadSystem' root hierarchy
    ///   Isfaia             none of the above
    ///
    /// So detection is layered and every layer is optional. A scene that has none of them falls
    /// through to the old flat-and-clear search, which is what Isfiya gets - the log says so rather
    /// than quietly pretending the vehicle is on a road.
    /// </summary>
    private sealed class RoadIndex
    {
        // Colliders whose renderer sits on a road-named material, or under a road-named hierarchy.
        public readonly Dictionary<Collider, Vector3> ByCollider = new Dictionary<Collider, Vector3>();

        // Terrain layer indices that classify as road, with a preference weight (asphalt beats dirt).
        public readonly Dictionary<Terrain, Dictionary<int, float>> RoadLayers =
            new Dictionary<Terrain, Dictionary<int, float>>();

        // Points known to be on a road, tested before the blind grid. A road is ~6 m wide and the
        // grid steps ~25 m, so without these the grid simply never lands on one.
        public readonly List<Vector3> Seeds = new List<Vector3>();

        public int MaterialHits, HierarchyHits, SplatTerrains;

        private static readonly string[] RoadWords =
            { "road", "asphalt", "highway", "street", "pavement", "paved", "tarmac", "kerb", "curb" };

        // 'Track' is deliberately absent: in all four scenes the roots named Track(n) are terrain
        // chunk groups, not roads, and matching them would class the whole map as road.
        private static readonly string[] HierarchyWords = { "road", "highway", "street" };

        private static bool Matches(string name, string[] words)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string lower = name.ToLowerInvariant();
            foreach (var w in words) if (lower.Contains(w)) return true;
            return false;
        }

        public static RoadIndex Build(Terrain[] terrains)
        {
            var index = new RoadIndex();

            foreach (var renderer in UnityEngine.Object.FindObjectsByType<Renderer>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                var collider = renderer.GetComponent<Collider>();
                if (collider == null) continue;

                bool byMaterial = renderer.sharedMaterials.Any(m => m != null && Matches(m.name, RoadWords));
                bool byHierarchy = !byMaterial && UnderRoadHierarchy(renderer.transform);
                if (!byMaterial && !byHierarchy) continue;

                if (byMaterial) index.MaterialHits++; else index.HierarchyHits++;

                index.ByCollider[collider] = LongAxis(renderer);
                index.Seeds.Add(renderer.bounds.center);
            }

            foreach (var terrain in terrains)
            {
                var data = terrain.terrainData;
                if (data == null) continue;

                var layers = new Dictionary<int, float>();
                for (int i = 0; i < data.terrainLayers.Length; i++)
                {
                    var layer = data.terrainLayers[i];
                    if (layer == null) continue;
                    string n = layer.name.ToLowerInvariant();

                    // Asphalt first: '02_DirtUnpavedRoad' contains both words and is the worse start.
                    if (n.Contains("asphalt") || n.Contains("pavedroad") || n.Contains("highway")) layers[i] = 1f;
                    else if (n.Contains("dirt") || n.Contains("unpaved")) layers[i] = 0.7f;
                    else if (n.Contains("road")) layers[i] = 0.85f;
                }
                if (layers.Count == 0) continue;

                index.RoadLayers[terrain] = layers;
                index.SplatTerrains++;
                index.AddSplatSeeds(terrain, layers);
            }

            return index;
        }

        private static bool UnderRoadHierarchy(Transform t)
        {
            for (var p = t; p != null; p = p.parent)
                if (Matches(p.name, HierarchyWords)) return true;
            return false;
        }

        /// <summary>
        /// The road's own direction, so the vehicle starts pointing along it rather than across it.
        /// Taken from the mesh's local bounds, not the world bounds: a road segment is authored long
        /// on one local axis, and its world AABB of a diagonal segment is square and says nothing.
        /// </summary>
        private static Vector3 LongAxis(Renderer renderer)
        {
            var filter = renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) return Vector3.forward;

            var size = filter.sharedMesh.bounds.size;
            var local = size.x >= size.z ? Vector3.right : Vector3.forward;
            var world = renderer.transform.TransformDirection(local);
            world.y = 0f;
            return world.sqrMagnitude < 1e-4f ? Vector3.forward : world.normalized;
        }

        /// <summary>
        /// Walks the terrain's alphamap once and keeps the cells that are mostly road. Read whole
        /// rather than per-sample: GetAlphamaps(x,y,1,1) allocates a 3D array per call, and the
        /// search makes thousands of samples. One terrain is held at a time.
        /// </summary>
        private void AddSplatSeeds(Terrain terrain, Dictionary<int, float> layers)
        {
            var data = terrain.terrainData;
            int w = data.alphamapWidth, h = data.alphamapHeight;
            float[,,] maps = data.GetAlphamaps(0, 0, w, h);

            int stride = Mathf.Max(1, Mathf.Min(w, h) / 96);   // ~96 samples a side, whatever the resolution
            var origin = terrain.transform.position;
            var size = data.size;
            int taken = 0;

            for (int y = 0; y < h; y += stride)
            for (int x = 0; x < w; x += stride)
            {
                float weight = 0f;
                foreach (var kv in layers)
                {
                    if (kv.Key >= maps.GetLength(2)) continue;
                    weight = Mathf.Max(weight, maps[y, x, kv.Key] * kv.Value);
                }
                if (weight < RoadSeedWeight) continue;

                float wx = origin.x + (float)x / (w - 1) * size.x;
                float wz = origin.z + (float)y / (h - 1) * size.z;
                Seeds.Add(new Vector3(wx, origin.y + size.y, wz));

                // Capped per terrain, not globally: a global cap would be filled by whichever chunk
                // happened to be walked first and the rest of the map would never be considered.
                if (++taken >= 500) return;
            }
        }

        /// <summary>Splatmap road weight at a world point, 0 when this terrain has no road layer.</summary>
        public float SplatWeightAt(Terrain terrain, Vector3 world)
        {
            if (terrain == null || !RoadLayers.TryGetValue(terrain, out var layers)) return 0f;

            var data = terrain.terrainData;
            Vector3 local = world - terrain.transform.position;
            float nx = local.x / data.size.x, nz = local.z / data.size.z;
            if (nx < 0f || nx > 1f || nz < 0f || nz > 1f) return 0f;

            int ax = Mathf.Clamp(Mathf.RoundToInt(nx * (data.alphamapWidth - 1)), 0, data.alphamapWidth - 1);
            int az = Mathf.Clamp(Mathf.RoundToInt(nz * (data.alphamapHeight - 1)), 0, data.alphamapHeight - 1);

            float[,,] cell = data.GetAlphamaps(ax, az, 1, 1);
            float weight = 0f;
            foreach (var kv in layers)
            {
                if (kv.Key >= cell.GetLength(2)) continue;
                weight = Mathf.Max(weight, cell[0, 0, kv.Key] * kv.Value);
            }
            return weight;
        }

        public bool Any => ByCollider.Count > 0 || RoadLayers.Count > 0;

        public string Describe()
        {
            if (!Any)
                return "     road evidence: none (no road-named materials, no road hierarchy, no road " +
                       "splatmap layer) - fell back to flat-and-clear ground";

            return $"     road evidence: {MaterialHits} road-material colliders, " +
                   $"{HierarchyHits} under a road hierarchy, " +
                   $"{SplatTerrains} terrains with a road splat layer, {Seeds.Count} seed points";
        }
    }

    // ---------------------------------------------------------------------------------------
    // Spawn search
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Finds somewhere the vehicle can actually be put down: on a road if the scene gives any
    /// evidence of one, otherwise on ground that is flat, clear and not a rooftop.
    ///
    /// Road candidates come first and are tested with their own clearance rule - a road is a
    /// corridor, so requiring 6 m of open space in all eight directions rejects every real street
    /// with parked cars or walls beside it. They need room along the road and a little to the side.
    /// </summary>
    private static bool FindSpawn(Bounds b, Terrain[] terrains, RoadIndex roads,
                                  out Vector3 position, out Quaternion rotation, out string surface)
    {
        position = default; rotation = Quaternion.identity; surface = null;
        float best = float.MinValue;

        foreach (var candidate in Candidates(b, roads))
        {
            if (!Physics.Raycast(new Vector3(candidate.x, b.max.y + 100f, candidate.z), Vector3.down,
                                 out var hit, b.size.y + 500f, ~0, QueryTriggerInteraction.Ignore))
                continue;

            if (hit.normal.y < MinSurfaceFlatness) continue;

            // On the ground, not on top of something. Compared against the terrain height rather
            // than against a layer test, so bridges and road decks a little above grade still pass.
            var terrain = Nearest(terrains, hit.point);
            if (terrain == null) continue;
            float groundY = terrain.SampleHeight(hit.point) + terrain.transform.position.y;
            if (hit.point.y - groundY > MaxHeightAboveTerrain) continue;

            var stand = hit.point + Vector3.up * 1.5f;

            // How road-like is this spot, and which way does the road run?
            float roadScore = 0f;
            Vector3 forward = Vector3.forward;
            string why = null;

            if (roads.ByCollider.TryGetValue(hit.collider, out var axis))
            {
                roadScore = 1f;
                forward = axis;
                why = "road mesh";
            }
            else if (hit.collider is TerrainCollider)
            {
                float weight = roads.SplatWeightAt(terrain, hit.point);
                if (weight >= RoadSeedWeight)
                {
                    roadScore = weight;
                    forward = SplatRoadDirection(roads, terrain, hit.point);
                    why = $"road splat {weight:F2}";
                }
            }

            bool onRoad = roadScore > 0f;
            if (!Clear(stand, forward, onRoad)) continue;

            float u = Mathf.InverseLerp(b.min.x, b.max.x, hit.point.x);
            float v = Mathf.InverseLerp(b.min.z, b.max.z, hit.point.z);
            float centrality = 1f - Vector2.Distance(new Vector2(u, v), new Vector2(0.5f, 0.5f)) * 2f;

            // Being on a road outranks everything else; flatness and centrality only break ties.
            float score = roadScore * 100f + hit.normal.y * 2f + centrality;
            if (score <= best) continue;

            best = score;
            position = stand;
            rotation = onRoad ? Quaternion.LookRotation(forward, Vector3.up) : Quaternion.identity;
            surface = why != null
                ? $"'{hit.collider.name}' ({why}, flatness {hit.normal.y:F2})"
                : $"'{hit.collider.name}' (NOT a road - flatness {hit.normal.y:F2}, " +
                  $"{hit.point.y - groundY:F2} m above terrain)";
        }

        return surface != null;
    }

    /// <summary>Road seeds first, then the blind grid as a fallback for scenes that have no roads.</summary>
    private static IEnumerable<Vector3> Candidates(Bounds b, RoadIndex roads)
    {
        foreach (var seed in roads.Seeds) yield return seed;

        for (int ix = 1; ix < GridResolution; ix++)
        for (int iz = 1; iz < GridResolution; iz++)
        {
            yield return new Vector3(
                Mathf.Lerp(b.min.x, b.max.x, (float)ix / GridResolution), 0f,
                Mathf.Lerp(b.min.z, b.max.z, (float)iz / GridResolution));
        }
    }

    private static Terrain Nearest(Terrain[] terrains, Vector3 point)
    {
        Terrain best = null; float bestSqr = float.MaxValue;
        foreach (var t in terrains)
        {
            var c = t.transform.position + t.terrainData.size * 0.5f;
            float d = (new Vector2(c.x, c.z) - new Vector2(point.x, point.z)).sqrMagnitude;
            if (d < bestSqr) { bestSqr = d; best = t; }
        }
        return best;
    }

    private static bool Clear(Vector3 stand, Vector3 forward, bool onRoad)
    {
        if (!onRoad)
        {
            for (int a = 0; a < 8; a++)
            {
                float rad = a * Mathf.PI * 0.25f;
                var dir = new Vector3(Mathf.Cos(rad), 0f, Mathf.Sin(rad));
                if (Physics.Raycast(stand, dir, RequiredClearance, ~0, QueryTriggerInteraction.Ignore))
                    return false;
            }
            return true;
        }

        var right = Vector3.Cross(Vector3.up, forward).normalized;
        return !Physics.Raycast(stand,  forward, RoadClearAhead, ~0, QueryTriggerInteraction.Ignore)
            && !Physics.Raycast(stand, -forward, RoadClearAhead, ~0, QueryTriggerInteraction.Ignore)
            && !Physics.Raycast(stand,  right,   RoadClearSide,  ~0, QueryTriggerInteraction.Ignore)
            && !Physics.Raycast(stand, -right,   RoadClearSide,  ~0, QueryTriggerInteraction.Ignore);
    }

    /// <summary>
    /// Which way the painted road runs: the direction in which the splatmap stays road furthest.
    /// Eight headings sampled both ways at 8 and 16 m - eight over a half circle covers every axis,
    /// because each one is already sampled in both directions. Sixteen would only double the cost,
    /// and this runs once per surviving candidate.
    /// </summary>
    private static Vector3 SplatRoadDirection(RoadIndex roads, Terrain terrain, Vector3 point)
    {
        Vector3 best = Vector3.forward; float bestWeight = -1f;

        for (int a = 0; a < 8; a++)
        {
            float rad = a * Mathf.PI / 8f;
            var dir = new Vector3(Mathf.Cos(rad), 0f, Mathf.Sin(rad));
            float weight = roads.SplatWeightAt(terrain, point + dir * 8f)
                         + roads.SplatWeightAt(terrain, point + dir * 16f)
                         + roads.SplatWeightAt(terrain, point - dir * 8f)
                         + roads.SplatWeightAt(terrain, point - dir * 16f);
            if (weight > bestWeight) { bestWeight = weight; best = dir; }
        }

        return best;
    }
}
