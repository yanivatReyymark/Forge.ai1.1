using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
#if USING_HDRP
using UnityEngine.Rendering.HighDefinition;
#endif

namespace Realscape.Extraction
{
    //================================================================================
    // ProximityColliderStreamer
    //
    // Put this on the player. Around transform.position (a 2*radius square) it keeps :
    //   1. Detail colliders  - collider-only prefabs spawned at the exact positions
    //      Unity uses to render terrain Detail Meshes (ComputeDetailInstanceTransforms).
    //      One prefab per detail prototype layer; null = no collider for that layer.
    //   2. ONE high-fidelity heightfield collider - every terrain touching the square
    //      is rendered top-down (MicroSplat tessellation and all) by a private
    //      orthographic HDRP camera via RenderPipeline.SubmitRenderRequest. A CustomPass
    //      bound to that camera turns HDRP's depth buffer into a world-Y elevation map
    //      (Hidden/Realscape/DepthToElevation, same convention as
    //      ExtructionTools/Elevation); it is read back into a collision-only
    //      TerrainData that is updated in place. No shader access needed : whatever the
    //      terrain shader displaces, the collider follows.
    //
    // Everything is rebuilt only when the player moved 'updateDistance' from the
    // position of the last rebuild (default = radius / 2). Between rebuilds the cost
    // is zero.
    //
    // Layers : the tile sits above AND below the base TerrainCollider, so the player
    // must ignore the base terrain layer in the Physics collision matrix and collide
    // with 'heightfieldLayer' instead. Keep 'radius' larger than anything the player
    // can reach; far-away rigidbodies keep using the base collider.
    //
    // MicroSplat : tessellation factor is driven by distance to the rendering camera,
    // so for the capture render the tess distance property is pushed far out
    // ('tessDistanceProperty' - verify component indices against
    // MicroSplat_Tessellation.cs of your version) and restored right after. The
    // capture render is synchronous, the main camera never sees the override.
    //================================================================================

    [DisallowMultipleComponent]
    public class ProximityColliderStreamer : MonoBehaviour
    {
        //---------------------------------------------------------------- inspector

        [Header("Streaming")]
        [Tooltip("Half edge of the square around the player that gets colliders (metres).")]
        public float radius = 64f;

        [Tooltip("Rebuild only after the player moved this far from the last rebuild position. <= 0 : radius / 2.")]
        public float updateDistance = -1f;

        [Tooltip("Terrains to stream from. Empty = Terrain.activeTerrains.")]
        public Terrain[] terrains;

        [Header("Detail colliders")]
        public bool spawnDetailColliders = true;

        [Tooltip("Detail prototypes whose prefab has a Collider get spawned colliders (a copy of the prefab with only its colliders kept). Prototypes without a collider (grass...) are skipped. Entries in 'Collider Prefab Per Detail Layer' override this per layer.")]
        public bool autoCollidersFromPrototypes = true;

        [Tooltip("Optional override, index = detail prototype layer. Collider-only prefabs (no renderer). Null = automatic (or none if automatic is off).")]
        public GameObject[] colliderPrefabPerDetailLayer;

        [Tooltip("ComputeDetailInstanceTransforms returns terrain-local positions. Untick if your Unity version returns world positions.")]
        public bool detailPositionsAreTerrainLocal = true;

        [Header("Heightfield collider")]
        public bool buildHeightfieldCollider = true;

        [Tooltip("Heightmap resolution of the collider over the 2*radius square (2^n + 1 : 129, 257, 513, 1025).")]
        public int resolution = 257;

        [Tooltip("Layer for the high-fidelity collider. The player collides with this layer and ignores the base terrain layer.")]
        public int heightfieldLayer = 0;

        [Tooltip("Extra vertical range (m) added above/below the base terrain height range, to cover shader displacement.")]
        public float displacementPadding = 3f;

        [Tooltip("An UNUSED layer. During the capture render the terrains are temporarily moved to this layer and the camera renders only it, so cars, props, trees and details never end up in the collider.")]
        [Range(0, 31)] public int captureLayer = 31;

        [Tooltip("Constant vertical offset (m) applied to the captured surface, e.g. negative to sink the collider by the parallax (POM) depth so wheels rest on the visible surface.")]
        public float heightBias = 0f;

        [Tooltip("Flip the captured rows if the collider appears mirrored on Z.")]
        public bool flipZ = false;

        [Header("MicroSplat tessellation override (capture render only)")]
        [Tooltip("Vector property holding the tess min/max distance. MicroSplat : _TessData2 (x = min, y = max). Empty = no override.")]
        public string tessDistanceProperty = "_TessData2";
        public int tessMinDistanceComponent = 0;
        public int tessMaxDistanceComponent = 1;
        public float forcedTessDistance = 100000f;

        [Header("Debug")]
        public bool drawGizmos = true;

        [Tooltip("Log capture diagnostics (render request support, custom pass execution, elevation min/max) at every rebuild.")]
        public bool logCaptureStats = true;

        [Tooltip("Render the heightfield actually used by the collider as an unlit mesh (toggle at runtime).")]
        public bool showColliderSurface = false;
        public Color colliderSurfaceColor = new Color(1f, 0.5f, 0f, 1f);
        [Tooltip("Lift the debug mesh above the collider so it doesn't z-fight with the terrain.")]
        public float colliderSurfaceOffset = 0.05f;

        //---------------------------------------------------------------- internals

        readonly List<Terrain> terrainList = new List<Terrain>();
        readonly List<GameObject> detailColliders = new List<GameObject>();
        readonly Dictionary<GameObject, Stack<GameObject>> detailPool = new Dictionary<GameObject, Stack<GameObject>>();   // key = template
        readonly Dictionary<Object, GameObject> autoTemplates = new Dictionary<Object, GameObject>();                     // prototype -> template
        Transform templateRoot;

        Transform root;
        Bounds captureBounds;           // current square, Y = base terrain range + padding
        int captureGeneration;          // discards readbacks of superseded captures
        Vector3 lastRebuildPos;
        bool hasRebuilt;

        // heightfield collider
        GameObject tileGo;
        TerrainData tileData;
        float[,] tileHeights;

        // debug surface
        GameObject debugGo;
        Mesh debugMesh;
        Vector3[] debugVerts;
        Material debugMat;

        // capture
        Camera captureCam;
        RenderTexture colorRT;          // dummy HDRP camera target
        RenderTexture elevationRT;      // RFloat world-Y written by the custom pass
        Material depthToElevationMat;
#if USING_HDRP
        ElevationCapturePass capturePass;
#endif

        float UpdateDistance => updateDistance > 0f ? updateDistance : radius * 0.5f;

        //---------------------------------------------------------------- lifecycle

        void OnEnable()
        {
            root = new GameObject("[ProximityColliders]").transform;
            templateRoot = new GameObject("[Templates]").transform;
            templateRoot.SetParent(root, false);
            templateRoot.gameObject.SetActive(false);
            resolution = Mathf.Clamp(Mathf.ClosestPowerOfTwo(resolution - 1) + 1, 33, 4097);
            RefreshTerrainList();
            if (buildHeightfieldCollider) SetupCapture();
            ForceRebuild();
        }

        void OnDisable()
        {
            captureGeneration++;
            if (root != null) Destroy(root.gameObject);      // tile, detail colliders, camera
            if (tileData != null) Destroy(tileData);
            if (colorRT != null) { colorRT.Release(); colorRT = null; }
            if (elevationRT != null) { elevationRT.Release(); elevationRT = null; }
            if (depthToElevationMat != null) Destroy(depthToElevationMat);
            if (debugMesh != null) Destroy(debugMesh);
            if (debugMat != null) Destroy(debugMat);
            debugGo = null; debugMesh = null; debugVerts = null;
            detailColliders.Clear();
            detailPool.Clear();
            autoTemplates.Clear();
            tileGo = null; tileData = null; captureCam = null;
        }

        void Update()
        {
            if (debugGo != null && debugGo.activeSelf != showColliderSurface) debugGo.SetActive(showColliderSurface);
            if (!hasRebuilt) { ForceRebuild(); return; }
            Vector3 p = transform.position; p.y = 0f;
            if ((p - lastRebuildPos).sqrMagnitude >= UpdateDistance * UpdateDistance)
                Rebuild();
        }

        /// <summary>Rebuilds now, regardless of the distance moved (e.g. after a teleport).</summary>
        public void ForceRebuild()
        {
            RefreshTerrainList();
            Rebuild();
        }

        void RefreshTerrainList()
        {
            terrainList.Clear();
            if (terrains != null && terrains.Length > 0) { foreach (var t in terrains) if (t != null) terrainList.Add(t); }
            else terrainList.AddRange(Terrain.activeTerrains);
        }

        //---------------------------------------------------------------- rebuild

        void Rebuild()
        {
            Vector3 c = transform.position;
            lastRebuildPos = new Vector3(c.x, 0f, c.z);
            hasRebuilt = true;
            captureGeneration++;

            captureBounds = ComputeBounds(c.x - radius, c.z - radius, radius * 2f);

            ReleaseDetailColliders();
            if (spawnDetailColliders) SpawnDetailColliders(captureBounds);
            if (buildHeightfieldCollider && captureCam != null) CaptureHeightfield(captureBounds, captureGeneration);
        }

        // Base terrain height range over the square (coarse sampling), padded for displacement.
        Bounds ComputeBounds(float x0, float z0, float size)
        {
            float minY = float.MaxValue, maxY = float.MinValue;
            const int samples = 33;
            for (int j = 0; j < samples; j++)
            for (int i = 0; i < samples; i++)
            {
                var w = new Vector3(x0 + size * i / (samples - 1f), 0f, z0 + size * j / (samples - 1f));
                if (TrySampleTerrainHeight(w, out float h)) { minY = Mathf.Min(minY, h); maxY = Mathf.Max(maxY, h); }
            }
            if (minY == float.MaxValue) { minY = transform.position.y; maxY = transform.position.y; }
            minY -= displacementPadding; maxY += displacementPadding;
            var b = new Bounds();
            b.SetMinMax(new Vector3(x0, minY, z0), new Vector3(x0 + size, maxY, z0 + size));
            return b;
        }

        bool TrySampleTerrainHeight(Vector3 world, out float height)
        {
            foreach (var t in terrainList)
            {
                Vector3 tp = t.transform.position; Vector3 ts = t.terrainData.size;
                float nx = (world.x - tp.x) / ts.x, nz = (world.z - tp.z) / ts.z;
                if (nx < 0f || nx > 1f || nz < 0f || nz > 1f) continue;
                height = tp.y + t.terrainData.GetInterpolatedHeight(nx, nz);
                return true;
            }
            height = 0f;
            return false;
        }

        //---------------------------------------------------------------- 1. detail colliders

        void SpawnDetailColliders(Bounds b)
        {
            bool anyOverride = colliderPrefabPerDetailLayer != null && colliderPrefabPerDetailLayer.Length > 0;
            if (!anyOverride && !autoCollidersFromPrototypes) return;

            foreach (var terrain in terrainList)
            {
                var td = terrain.terrainData;
                Vector3 tp = terrain.transform.position;
                int patches = td.detailPatchCount;
                if (patches <= 0) continue;
                float patchW = td.size.x / patches, patchH = td.size.z / patches;

                // patch index range overlapping the square
                int px0 = Mathf.FloorToInt((b.min.x - tp.x) / patchW), px1 = Mathf.FloorToInt((b.max.x - tp.x) / patchW);
                int pz0 = Mathf.FloorToInt((b.min.z - tp.z) / patchH), pz1 = Mathf.FloorToInt((b.max.z - tp.z) / patchH);
                if (px1 < 0 || pz1 < 0 || px0 >= patches || pz0 >= patches) continue;
                px0 = Mathf.Max(px0, 0); pz0 = Mathf.Max(pz0, 0);
                px1 = Mathf.Min(px1, patches - 1); pz1 = Mathf.Min(pz1, patches - 1);

                var prototypes = td.detailPrototypes;
                float density = terrain.detailObjectDensity;

                for (int pz = pz0; pz <= pz1; pz++)
                for (int px = px0; px <= px1; px++)
                for (int layer = 0; layer < prototypes.Length; layer++)
                {
                    var prefab = ResolveTemplate(layer, prototypes[layer]);
                    if (prefab == null) continue;

                    DetailInstanceTransform[] xforms = td.ComputeDetailInstanceTransforms(px, pz, layer, density, out _);
                    for (int i = 0; i < xforms.Length; i++)
                    {
                        var t = xforms[i];
                        var pos = new Vector3(t.posX, t.posY, t.posZ);
                        if (detailPositionsAreTerrainLocal) pos += tp;
                        if (pos.x < b.min.x || pos.x > b.max.x || pos.z < b.min.z || pos.z > b.max.z) continue;

                        var go = GetDetailCollider(prefab);
                        go.transform.SetPositionAndRotation(pos, Quaternion.Euler(0f, t.rotationY * Mathf.Rad2Deg, 0f));
                        go.transform.localScale = new Vector3(t.scaleXZ, t.scaleY, t.scaleXZ);
                        go.SetActive(true);
                        detailColliders.Add(go);
                    }
                }
            }
        }

        // Explicit prefab for the layer if given, else the prototype prefab stripped down to its colliders.
        GameObject ResolveTemplate(int layer, DetailPrototype proto)
        {
            if (colliderPrefabPerDetailLayer != null && layer < colliderPrefabPerDetailLayer.Length && colliderPrefabPerDetailLayer[layer] != null)
                return colliderPrefabPerDetailLayer[layer];
            if (!autoCollidersFromPrototypes) return null;
            if (!proto.usePrototypeMesh || proto.prototype == null) return null;

            if (autoTemplates.TryGetValue(proto.prototype, out var cached)) return cached;

            GameObject template = null;
            if (proto.prototype.GetComponentInChildren<Collider>(true) != null)
            {
                template = Instantiate(proto.prototype, templateRoot);
                template.name = "[Auto] " + proto.prototype.name;
                StripToColliders(template);
            }
            autoTemplates[proto.prototype] = template;   // null cached too : prototype without collider = no spawn
            return template;
        }

        // Remove everything except Transforms and Colliders (renderers, LODs, scripts, rigidbodies...).
        static void StripToColliders(GameObject go)
        {
            var comps = go.GetComponentsInChildren<Component>(true);
            // two passes so components that others depend on (e.g. MeshFilter) go last
            for (int pass = 0; pass < 2; pass++)
                foreach (var c in comps)
                {
                    if (c == null || c is Transform || c is Collider) continue;
                    bool late = c is MeshFilter || c is Rigidbody;
                    if ((pass == 0) == late) continue;
                    Destroy(c);
                }
        }

        void ReleaseDetailColliders()
        {
            foreach (var go in detailColliders)
            {
                if (go == null) continue;
                go.SetActive(false);
                GetPool(go.GetComponent<PooledDetailTag>().template).Push(go);
            }
            detailColliders.Clear();
        }

        Stack<GameObject> GetPool(GameObject template)
        {
            if (!detailPool.TryGetValue(template, out var s)) { s = new Stack<GameObject>(); detailPool[template] = s; }
            return s;
        }

        GameObject GetDetailCollider(GameObject template)
        {
            var pool = GetPool(template);
            if (pool.Count > 0) return pool.Pop();
            var go = Instantiate(template, root);
            go.name = template.name;
            go.AddComponent<PooledDetailTag>().template = template;
            return go;
        }

        class PooledDetailTag : MonoBehaviour { public GameObject template; }

        //---------------------------------------------------------------- 2. heightfield collider

#if USING_HDRP
        // Runs only for the capture camera (CustomPassVolume.targetCamera) : depth -> elevation RT.
        [System.Serializable]
        class ElevationCapturePass : CustomPass
        {
            public RenderTexture target;
            public Material material;
            public Vector4 parameters;   // camY, near, far, 0
            public int executions;       // diagnostics

            protected override void Execute(CustomPassContext ctx)
            {
                executions++;
                if (target == null || material == null) return;
                ctx.propertyBlock.SetTexture("_SourceDepth", ctx.cameraDepthBuffer);
                ctx.propertyBlock.SetVector("_Params", parameters);
                CoreUtils.SetRenderTarget(ctx.cmd, target, ClearFlag.None);
                CoreUtils.DrawFullScreen(ctx.cmd, material, ctx.propertyBlock, 0);
            }
        }

        static void DisableFrameSetting(HDAdditionalCameraData hd, FrameSettingsField field)
        {
            hd.renderingPathCustomFrameSettingsOverrideMask.mask[(uint)field] = true;
            hd.renderingPathCustomFrameSettings.SetEnabled(field, false);
        }
#endif

        void SetupCapture()
        {
#if USING_HDRP
            var sh = Shader.Find("Hidden/Realscape/DepthToElevation");
            if (sh == null)
            {
                Debug.LogError("ProximityColliderStreamer: shader Hidden/Realscape/DepthToElevation not found - heightfield collider disabled.", this);
                return;
            }
            depthToElevationMat = new Material(sh);

            int n = resolution;
            colorRT = new RenderTexture(n, n, 24, RenderTextureFormat.ARGB32) { name = "ProximityCaptureColor" };
            elevationRT = new RenderTexture(n, n, 0, RenderTextureFormat.RFloat) { filterMode = FilterMode.Point, name = "ProximityCaptureElevation" };
            colorRT.Create(); elevationRT.Create();

            var camGo = new GameObject("[Capture Camera]");
            camGo.transform.SetParent(root, false);
            captureCam = camGo.AddComponent<Camera>();
            captureCam.enabled = false;               // rendered on demand only
            captureCam.orthographic = true;
            captureCam.aspect = 1f;
            captureCam.clearFlags = CameraClearFlags.SolidColor;
            captureCam.backgroundColor = Color.black;
            captureCam.cullingMask = 1 << captureLayer;
            captureCam.allowMSAA = false;
            captureCam.allowHDR = false;
            captureCam.useOcclusionCulling = false;
            captureCam.targetTexture = colorRT;

            var hd = camGo.AddComponent<HDAdditionalCameraData>();
            hd.volumeLayerMask = 0;
            hd.antialiasing = HDAdditionalCameraData.AntialiasingMode.None;
            hd.clearColorMode = HDAdditionalCameraData.ClearColorMode.Color;
            hd.backgroundColorHDR = Color.black;
            hd.customRenderingSettings = true;
            DisableFrameSetting(hd, FrameSettingsField.Postprocess);
            DisableFrameSetting(hd, FrameSettingsField.ShadowMaps);
            DisableFrameSetting(hd, FrameSettingsField.ContactShadows);
            DisableFrameSetting(hd, FrameSettingsField.SSR);
            DisableFrameSetting(hd, FrameSettingsField.SSAO);
            DisableFrameSetting(hd, FrameSettingsField.Volumetrics);
            DisableFrameSetting(hd, FrameSettingsField.MotionVectors);
            DisableFrameSetting(hd, FrameSettingsField.TransparentObjects);
            DisableFrameSetting(hd, FrameSettingsField.AtmosphericScattering);

            // custom pass volume bound to this camera only
            var vol = camGo.AddComponent<CustomPassVolume>();
            vol.isGlobal = true;
            vol.targetCamera = captureCam;
            vol.injectionPoint = CustomPassInjectionPoint.BeforePostProcess;   // depth buffer complete for every path
            capturePass = vol.AddPassOfType<ElevationCapturePass>() as ElevationCapturePass;
            capturePass.name = "Realscape Elevation Capture";
            capturePass.target = elevationRT;
            capturePass.material = depthToElevationMat;

            // the one collider
            tileData = new TerrainData { heightmapResolution = n, size = new Vector3(radius * 2f, 1f, radius * 2f), name = "ProximityHeightfield" };
            tileHeights = new float[n, n];
            tileGo = new GameObject("[Heightfield Collider]");
            tileGo.transform.SetParent(root, false);
            tileGo.layer = heightfieldLayer;
            tileGo.AddComponent<TerrainCollider>().terrainData = tileData;
            tileGo.SetActive(false);                  // until the first capture lands
#else
            Debug.LogWarning("ProximityColliderStreamer: heightfield capture needs HDRP (define USING_HDRP). Only detail colliders will be spawned.", this);
#endif
        }

        void CaptureHeightfield(Bounds b, int generation)
        {
#if USING_HDRP
            int n = resolution;

            // Ortho size so that pixel CENTRES land exactly on the heightmap grid (i / (n-1)).
            float viewW = b.size.x * n / (n - 1f);
            captureCam.orthographicSize = viewW * 0.5f;
            captureCam.aspect = 1f;
            float camY = b.max.y + 1f;
            captureCam.transform.SetPositionAndRotation(new Vector3(b.center.x, camY, b.center.z), Quaternion.Euler(90f, 0f, 0f));
            captureCam.nearClipPlane = 0.05f;
            captureCam.farClipPlane = camY - b.min.y;
            captureCam.cullingMask = 1 << captureLayer;
            capturePass.parameters = new Vector4(camY, captureCam.nearClipPlane, captureCam.farClipPlane, 0f);

            // --- temporary overrides : max tessellation, no foliage, full heightmap LOD.
            var overrides = new List<(Material m, Vector4 v)>();
            var terrainState = new List<(Terrain t, bool foliage, float pixelError, int layer, float treeDist, float detailDist)>();
            foreach (var t in terrainList)
            {
                terrainState.Add((t, t.drawTreesAndFoliage, t.heightmapPixelError, t.gameObject.layer, t.treeDistance, t.detailObjectDistance));
                t.drawTreesAndFoliage = false;
                t.treeDistance = 0f;
                t.detailObjectDistance = 0f;
                t.heightmapPixelError = 1f;
                t.gameObject.layer = captureLayer;       // only terrains are visible to the capture camera

                var m = t.materialTemplate;
                if (m != null && !string.IsNullOrEmpty(tessDistanceProperty) && m.HasProperty(tessDistanceProperty)
                    && !overrides.Exists(o => o.m == m))
                {
                    Vector4 v = m.GetVector(tessDistanceProperty);
                    overrides.Add((m, v));
                    Vector4 f = v;
                    f[Mathf.Clamp(tessMinDistanceComponent, 0, 3)] = forcedTessDistance;
                    f[Mathf.Clamp(tessMaxDistanceComponent, 0, 3)] = forcedTessDistance + 1f;
                    m.SetVector(tessDistanceProperty, f);
                }
            }

            int execBefore = capturePass.executions;
            var request = new RenderPipeline.StandardRequest { destination = colorRT };
            bool supported = RenderPipeline.SupportsRenderRequest(captureCam, request);
            if (supported)
                RenderPipeline.SubmitRenderRequest(captureCam, request);   // synchronous, own pipeline pass
            else
                captureCam.Render();
            if (logCaptureStats)
                Debug.Log($"ProximityColliderStreamer capture: renderRequestSupported={supported} customPassExecuted={capturePass.executions > execBefore} " +
                          $"square={b.size.x:F1}m camY={camY:F1} near={captureCam.nearClipPlane:F2} far={captureCam.farClipPlane:F1} baseY={b.min.y:F1} terrains={terrainList.Count}", this);

            foreach (var o in overrides) o.m.SetVector(tessDistanceProperty, o.v);
            foreach (var s in terrainState)
            {
                s.t.drawTreesAndFoliage = s.foliage;
                s.t.heightmapPixelError = s.pixelError;
                s.t.treeDistance = s.treeDist;
                s.t.detailObjectDistance = s.detailDist;
                s.t.gameObject.layer = s.layer;
            }

            AsyncGPUReadback.Request(elevationRT, 0, TextureFormat.RFloat, req => OnElevationReadback(b, generation, req));
#endif
        }

        void OnElevationReadback(Bounds b, int generation, AsyncGPUReadbackRequest req)
        {
            if (req.hasError) { Debug.LogWarning("ProximityColliderStreamer: elevation readback failed.", this); return; }
            if (generation != captureGeneration || tileData == null) return;   // superseded / disabled meanwhile

            var data = req.GetData<float>();
            int n = resolution;
            if (data.Length < n * n) return;

            float baseY = b.min.y, rangeY = Mathf.Max(b.size.y, 0.01f);
            if (logCaptureStats)
            {
                float mn = float.MaxValue, mx = float.MinValue; int zeros = 0;
                for (int i = 0; i < n * n; i++) { float v = data[i]; if (v == 0f) zeros++; mn = Mathf.Min(mn, v); mx = Mathf.Max(mx, v); }
                Debug.Log($"ProximityColliderStreamer readback: elevation min={mn:F2} max={mx:F2} zeros={zeros}/{n * n} (expected within [{baseY:F1}, {b.max.y:F1}])", this);
            }
            float[,] h = tileHeights;
            for (int z = 0; z < n; z++)
            {
                int row = flipZ ? (n - 1 - z) : z;         // readback row 0 = bottom = min Z (camera up = +Z)
                for (int x = 0; x < n; x++)
                    h[z, x] = Mathf.Clamp01((data[row * n + x] + heightBias - baseY) / rangeY);   // data = world elevation (m)
            }

            tileData.size = new Vector3(b.size.x, rangeY, b.size.z);
            tileGo.transform.position = new Vector3(b.min.x, baseY, b.min.z);
            tileGo.layer = heightfieldLayer;
            tileData.SetHeights(0, 0, h);                   // TerrainCollider re-cooks automatically
            tileGo.SetActive(true);

            if (showColliderSurface || debugGo != null) UpdateDebugSurface(h, b.size.x, rangeY);
        }

        //---------------------------------------------------------------- debug surface

        // Unlit mesh built from exactly the heights handed to the collider (child of the tile).
        void UpdateDebugSurface(float[,] h, float size, float rangeY)
        {
            int n = resolution;
            if (debugGo == null)
            {
                debugGo = new GameObject("[Collider Surface Debug]");
                debugGo.transform.SetParent(tileGo.transform, false);
                debugMesh = new Mesh { name = "ProximityColliderSurface", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
                debugVerts = new Vector3[n * n];
                var tris = new int[(n - 1) * (n - 1) * 6];
                int k = 0;
                for (int z = 0; z < n - 1; z++)
                for (int x = 0; x < n - 1; x++)
                {
                    int i00 = z * n + x, i10 = i00 + 1, i01 = i00 + n, i11 = i01 + 1;
                    tris[k++] = i00; tris[k++] = i01; tris[k++] = i11;   // faces +Y
                    tris[k++] = i00; tris[k++] = i11; tris[k++] = i10;
                }
                debugMesh.vertices = debugVerts;
                debugMesh.triangles = tris;
                debugGo.AddComponent<MeshFilter>().sharedMesh = debugMesh;

                var sh = Shader.Find("HDRP/Unlit") ?? Shader.Find("Unlit/Color");
                debugMat = new Material(sh);
                if (debugMat.HasProperty("_CullMode")) debugMat.SetInt("_CullMode", (int)UnityEngine.Rendering.CullMode.Off);
                var mr = debugGo.AddComponent<MeshRenderer>();
                mr.sharedMaterial = debugMat;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }

            if (debugMat.HasProperty("_UnlitColor")) debugMat.SetColor("_UnlitColor", colliderSurfaceColor);
            if (debugMat.HasProperty("_Color")) debugMat.SetColor("_Color", colliderSurfaceColor);

            float step = size / (n - 1);
            for (int z = 0; z < n; z++)
            for (int x = 0; x < n; x++)
                debugVerts[z * n + x] = new Vector3(x * step, h[z, x] * rangeY, z * step);

            debugMesh.SetVertices(debugVerts);
            debugMesh.RecalculateBounds();
            debugGo.transform.localPosition = new Vector3(0f, colliderSurfaceOffset, 0f);
            debugGo.SetActive(showColliderSurface);
        }

        //---------------------------------------------------------------- gizmos

        void OnDrawGizmosSelected()
        {
            if (!drawGizmos || !hasRebuilt) return;
            Gizmos.color = new Color(1f, 0.6f, 0f, 0.8f);
            Gizmos.DrawWireCube(captureBounds.center, captureBounds.size);
        }
    }
}
