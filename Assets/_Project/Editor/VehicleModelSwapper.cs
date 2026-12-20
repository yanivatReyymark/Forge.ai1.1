using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Supermarket.Editor
{
    /// <summary>
    /// Builds a new vehicle prefab by grafting a visual-only model (e.g. RTS_24) onto the
    /// existing truck rig: WheelColliders are moved onto the new model's wheels, the
    /// EzerealCarController references are rewired, and the sensor mounts are remapped from
    /// the old body bounds onto the new ones.
    ///
    /// The source prefab is never modified - the result is saved to a new asset.
    /// </summary>
    public class VehicleModelSwapper : EditorWindow
    {
        private const string DefaultSource = "Assets/_Project/Prefabs/Network/Electric Truck.prefab";
        private const string DefaultModel = "Assets/RTS_24/Prefabs/RTS24_camo Variant.prefab";
        private const string DefaultOutput = "Assets/_Project/Prefabs/Network/RTS24 Truck.prefab";

        /// <summary>
        /// Built-in shaders that expose the Standard property set (_MainTex / _BumpMap /
        /// _MetallicGlossMap / _OcclusionMap / _EmissionMap) and so convert with one mapping.
        /// "Autodesk Interactive" is what Unity assigns to FBX materials exported from Maya/3ds Max.
        /// </summary>
        private static readonly string[] ConvertibleShaders =
        {
            "Standard",
            "Standard (Specular setup)",
            "Autodesk Interactive",
        };

        /// <summary>
        /// Mounts whose position is a deliberate reference frame rather than a styling choice.
        /// The INS defines the origin of the pose published on /imu/pose, so proportional
        /// remapping would silently move the vehicle's reported origin.
        /// </summary>
        private static readonly string[] AnchoredMounts =
        {
            "INSSensor",
        };

        private static readonly string[] RemapGroups =
        {
            "Owner Features/Sensors",
            "Owner Features/pivots",
            "Spotlights",
            "Camera Points",
        };

        private GameObject _sourcePrefab;
        private GameObject _modelPrefab;
        private string _outputPath = DefaultOutput;

        private string _oldVisualName = "Truck_Skin01";
        private string _wheelNameFilter = "Wheel";

        private float _modelScale = 0.6f;
        private float _modelYaw = 0f;

        private bool _convertMaterialsToUrp = true;
        private bool _rebuildBodyCollider = true;
        private bool _remapSensors = true;
        private bool _addMaterialTag = true;

        private Color _segmentationColor = Color.black;
        private MaterialTag.NIRPreset _nirPreset = MaterialTag.NIRPreset.Metal;
        private MaterialTag.ThermalPreset _thermalPreset = MaterialTag.ThermalPreset.Vehicle;

        private bool _overrideMass;
        private float _mass = 3500f;

        private Vector2 _scroll;
        private readonly List<string> _log = new List<string>();

        [MenuItem("Tools/Vehicle/Swap Vehicle Model")]
        public static void Open()
        {
            GetWindow<VehicleModelSwapper>("Vehicle Model Swapper").minSize = new Vector2(420, 560);
        }

        private void OnEnable()
        {
            if (_sourcePrefab == null)
                _sourcePrefab = AssetDatabase.LoadAssetAtPath<GameObject>(DefaultSource);

            if (_modelPrefab == null)
                _modelPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(DefaultModel);
        }

        private void OnGUI()
        {
            _scroll = EditorGUILayout.BeginScrollView(_scroll);

            EditorGUILayout.LabelField("Assets", EditorStyles.boldLabel);
            _sourcePrefab = (GameObject)EditorGUILayout.ObjectField("Source Truck Prefab", _sourcePrefab, typeof(GameObject), false);
            _modelPrefab = (GameObject)EditorGUILayout.ObjectField("New Model Prefab", _modelPrefab, typeof(GameObject), false);
            _outputPath = EditorGUILayout.TextField("Output Path", _outputPath);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Hierarchy Names", EditorStyles.boldLabel);
            _oldVisualName = EditorGUILayout.TextField("Old Visual Child", _oldVisualName);
            _wheelNameFilter = EditorGUILayout.TextField("Wheel Name Contains", _wheelNameFilter);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Placement", EditorStyles.boldLabel);
            _modelScale = EditorGUILayout.FloatField("Model Scale", _modelScale);
            _modelYaw = EditorGUILayout.FloatField("Model Yaw (deg)", _modelYaw);
            EditorGUILayout.HelpBox(
                "If the vehicle drives backwards, set Model Yaw to 180. " +
                "Vertical placement is derived automatically so the new wheels touch the same ground plane as the old ones.",
                MessageType.None);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Steps", EditorStyles.boldLabel);
            _convertMaterialsToUrp = EditorGUILayout.Toggle("Convert Materials To URP", _convertMaterialsToUrp);
            _rebuildBodyCollider = EditorGUILayout.Toggle("Rebuild Body Collider", _rebuildBodyCollider);
            _remapSensors = EditorGUILayout.Toggle("Remap Sensor Mounts", _remapSensors);
            _addMaterialTag = EditorGUILayout.Toggle("Add MaterialTag", _addMaterialTag);

            if (_addMaterialTag)
            {
                EditorGUI.indentLevel++;
                _segmentationColor = EditorGUILayout.ColorField("Segmentation Color", _segmentationColor);
                _nirPreset = (MaterialTag.NIRPreset)EditorGUILayout.EnumPopup("NIR Preset", _nirPreset);
                _thermalPreset = (MaterialTag.ThermalPreset)EditorGUILayout.EnumPopup("Thermal Preset", _thermalPreset);
                EditorGUI.indentLevel--;
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Rigidbody", EditorStyles.boldLabel);
            _overrideMass = EditorGUILayout.Toggle("Override Mass", _overrideMass);
            using (new EditorGUI.DisabledScope(!_overrideMass))
                _mass = EditorGUILayout.FloatField("Mass (kg)", _mass);

            EditorGUILayout.Space();
            using (new EditorGUI.DisabledScope(_sourcePrefab == null || _modelPrefab == null))
            {
                if (GUILayout.Button("Build Vehicle Prefab", GUILayout.Height(32)))
                    Build();
            }

            if (_log.Count > 0)
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("Report", EditorStyles.boldLabel);
                EditorGUILayout.TextArea(string.Join("\n", _log), GUILayout.ExpandHeight(true));
            }

            EditorGUILayout.EndScrollView();
        }

        private void Build()
        {
            _log.Clear();

            string sourcePath = AssetDatabase.GetAssetPath(_sourcePrefab);
            if (string.IsNullOrEmpty(sourcePath))
            {
                Log("ERROR: source prefab is not an asset.");
                return;
            }

            if (_convertMaterialsToUrp)
                ConvertModelMaterials();

            GameObject root = PrefabUtility.LoadPrefabContents(sourcePath);

            try
            {
                if (!Graft(root))
                    return;

                string dir = Path.GetDirectoryName(_outputPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                PrefabUtility.SaveAsPrefabAsset(root, _outputPath, out bool saved);

                if (saved)
                {
                    Log($"SAVED: {_outputPath}");
                    Log("NEXT: register the new prefab in NetworkManager / DefaultNetworkPrefabs.asset " +
                        "and set it as the Player Prefab, then verify sensor extrinsics in the Scene view.");
                }
                else
                {
                    Log("ERROR: SaveAsPrefabAsset failed.");
                }
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
                AssetDatabase.Refresh();

                // Reported from here so a failed graft still prints its reason to the console.
                string report = "[VehicleModelSwapper]\n" + string.Join("\n", _log);
                if (_log.Any(l => l.StartsWith("ERROR"))) Debug.LogError(report);
                else Debug.Log(report);
            }
        }

        private bool Graft(GameObject root)
        {
            Transform rootT = root.transform;

            // --- old rig -------------------------------------------------------
            Transform oldVisual = rootT.Find(_oldVisualName);
            if (oldVisual == null)
            {
                Log($"ERROR: could not find old visual child '{_oldVisualName}' under '{root.name}'.");
                return false;
            }

            Bounds oldBounds = LocalRendererBounds(oldVisual, rootT, null);
            Log($"Old body bounds  center={Fmt(oldBounds.center)} size={Fmt(oldBounds.size)}");

            WheelCollider[] colliders = root.GetComponentsInChildren<WheelCollider>(true);
            if (colliders.Length != 4)
            {
                Log($"ERROR: expected 4 WheelColliders, found {colliders.Length}.");
                return false;
            }

            float oldWheelBottom = colliders.Min(c => rootT.InverseTransformPoint(c.transform.position).y - c.radius);
            Log($"Old wheel radius={colliders[0].radius:F3}  ground plane y={oldWheelBottom:F3}");

            Object.DestroyImmediate(oldVisual.gameObject);

            // --- new visual ----------------------------------------------------
            GameObject model = (GameObject)PrefabUtility.InstantiatePrefab(_modelPrefab, root.scene);
            model.name = _modelPrefab.name;
            model.transform.SetParent(rootT, false);
            model.transform.localPosition = Vector3.zero;
            model.transform.localRotation = Quaternion.Euler(0f, _modelYaw, 0f);
            model.transform.localScale = Vector3.one * _modelScale;

            List<Transform> wheelMeshes = model.GetComponentsInChildren<Transform>(true)
                .Where(t => t != model.transform && t.name.IndexOf(_wheelNameFilter, System.StringComparison.OrdinalIgnoreCase) >= 0)
                .Where(t => t.GetComponent<Renderer>() != null)
                .ToList();

            if (wheelMeshes.Count != 4)
            {
                Log($"ERROR: expected 4 wheel meshes matching '{_wheelNameFilter}', found {wheelMeshes.Count}: " +
                    string.Join(", ", wheelMeshes.Select(w => w.name)));
                return false;
            }

            float radius = WheelRadius(wheelMeshes);
            Log($"New wheel radius={radius:F3} (from mesh bounds)");

            // Drop the model so the new wheels rest on the old ground plane.
            float newWheelBottom = wheelMeshes.Min(w => rootT.InverseTransformPoint(w.position).y) - radius;
            model.transform.localPosition += Vector3.up * (oldWheelBottom - newWheelBottom);
            Log($"Model placed at localPosition={Fmt(model.transform.localPosition)} scale={_modelScale}");

            // --- classify wheels ------------------------------------------------
            Dictionary<string, Transform> byCorner = ClassifyWheels(wheelMeshes, rootT);
            if (byCorner.Count != 4)
            {
                Log($"ERROR: wheels did not resolve to 4 distinct corners (got {byCorner.Count}: " +
                    $"{string.Join(", ", byCorner.Keys)}). Check 'Wheel Name Contains' and 'Model Yaw'.");
                return false;
            }

            foreach (KeyValuePair<string, Transform> kv in byCorner)
                Log($"  {kv.Key,-11} -> {kv.Value.name}  {Fmt(rootT.InverseTransformPoint(kv.Value.position))}");

            Dictionary<string, WheelCollider> colByCorner = ClassifyColliders(colliders, rootT);
            if (colByCorner.Count != 4)
            {
                Log($"ERROR: WheelColliders did not resolve to 4 distinct corners (got {colByCorner.Count}).");
                return false;
            }

            // --- move the WheelColliders onto the new wheels ---------------------
            foreach (KeyValuePair<string, Transform> kv in byCorner)
            {
                if (!colByCorner.TryGetValue(kv.Key, out WheelCollider col))
                {
                    Log($"WARNING: no WheelCollider matched corner {kv.Key}.");
                    continue;
                }

                col.transform.position = kv.Value.position;
                col.radius = radius;
            }

            float wheelbase = Mathf.Abs(rootT.InverseTransformPoint(byCorner["FrontLeft"].position).z
                                      - rootT.InverseTransformPoint(byCorner["RearLeft"].position).z);
            float track = Mathf.Abs(rootT.InverseTransformPoint(byCorner["FrontLeft"].position).x
                                  - rootT.InverseTransformPoint(byCorner["FrontRight"].position).x);
            Log($"New rig: wheelbase={wheelbase:F2}m track={track:F2}m");
            Log("Suspension spring/damper and EzerealCarController steering are still tuned for the old rig - " +
                "re-check them after a test drive.");

            // --- rewire the controller ------------------------------------------
            RewireController(root, byCorner, colByCorner);

            // --- body collider ----------------------------------------------------
            Bounds newBounds = LocalRendererBounds(model.transform, rootT, wheelMeshes);
            Log($"New body bounds  center={Fmt(newBounds.center)} size={Fmt(newBounds.size)}");

            if (_rebuildBodyCollider)
                RebuildBodyCollider(root, newBounds);

            // --- sensors -----------------------------------------------------------
            if (_remapSensors)
                RemapSensors(root, oldBounds, newBounds, byCorner, oldWheelBottom);

            // --- material tagging ---------------------------------------------------
            if (_addMaterialTag)
                TagModel(model);

            // --- rigidbody ------------------------------------------------------------
            Rigidbody rb = root.GetComponent<Rigidbody>();
            if (rb != null && _overrideMass)
            {
                Log($"Rigidbody mass {rb.mass} -> {_mass}");
                rb.mass = _mass;
            }
            else if (rb != null)
            {
                Log($"Rigidbody mass left at {rb.mass} kg (enable 'Override Mass' to change; " +
                    "note EzerealCarController horsePower/brakePower are tuned for this value).");
            }

            return true;
        }

        // ---------------------------------------------------------------- helpers

        private static Dictionary<string, Transform> ClassifyWheels(List<Transform> wheels, Transform root)
        {
            List<Vector3> local = wheels.Select(w => root.InverseTransformPoint(w.position)).ToList();
            float midZ = (local.Min(p => p.z) + local.Max(p => p.z)) * 0.5f;
            float midX = (local.Min(p => p.x) + local.Max(p => p.x)) * 0.5f;

            var map = new Dictionary<string, Transform>();
            for (int i = 0; i < wheels.Count; i++)
            {
                string key = (local[i].z > midZ ? "Front" : "Rear") + (local[i].x < midX ? "Left" : "Right");
                map[key] = wheels[i];
            }
            return map;
        }

        private static Dictionary<string, WheelCollider> ClassifyColliders(WheelCollider[] cols, Transform root)
        {
            List<Vector3> local = cols.Select(c => root.InverseTransformPoint(c.transform.position)).ToList();
            float midZ = (local.Min(p => p.z) + local.Max(p => p.z)) * 0.5f;
            float midX = (local.Min(p => p.x) + local.Max(p => p.x)) * 0.5f;

            var map = new Dictionary<string, WheelCollider>();
            for (int i = 0; i < cols.Length; i++)
            {
                string key = (local[i].z > midZ ? "Front" : "Rear") + (local[i].x < midX ? "Left" : "Right");
                map[key] = cols[i];
            }
            return map;
        }

        /// <summary>Radius from the two largest half-extents, so the axle axis does not matter.</summary>
        private static float WheelRadius(List<Transform> wheels)
        {
            float total = 0f;
            foreach (Transform w in wheels)
            {
                Vector3 e = w.GetComponent<Renderer>().bounds.extents;
                float[] sorted = { e.x, e.y, e.z };
                System.Array.Sort(sorted);
                total += (sorted[1] + sorted[2]) * 0.5f;
            }
            return total / wheels.Count;
        }

        private static Bounds LocalRendererBounds(Transform subject, Transform space, List<Transform> exclude)
        {
            bool any = false;
            Bounds result = new Bounds();

            foreach (Renderer r in subject.GetComponentsInChildren<Renderer>(true))
            {
                if (exclude != null && exclude.Any(e => r.transform == e || r.transform.IsChildOf(e)))
                    continue;

                Bounds b = r.bounds;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = b.center + Vector3.Scale(b.extents, new Vector3(
                        (i & 1) == 0 ? -1 : 1,
                        (i & 2) == 0 ? -1 : 1,
                        (i & 4) == 0 ? -1 : 1));

                    Vector3 local = space.InverseTransformPoint(corner);

                    if (!any) { result = new Bounds(local, Vector3.zero); any = true; }
                    else result.Encapsulate(local);
                }
            }

            return result;
        }

        private void RewireController(GameObject root, Dictionary<string, Transform> wheels, Dictionary<string, WheelCollider> cols)
        {
            var controller = root.GetComponentInChildren<Ezereal.EzerealCarController>(true);
            if (controller == null)
            {
                Log("WARNING: no EzerealCarController found - wheel references not rewired.");
                return;
            }

            var so = new SerializedObject(controller);
            Set(so, "frontLeftWheelMesh", wheels["FrontLeft"]);
            Set(so, "frontRightWheelMesh", wheels["FrontRight"]);
            Set(so, "rearLeftWheelMesh", wheels["RearLeft"]);
            Set(so, "rearRightWheelMesh", wheels["RearRight"]);
            Set(so, "frontLeftWheelCollider", cols["FrontLeft"]);
            Set(so, "frontRightWheelCollider", cols["FrontRight"]);
            Set(so, "rearLeftWheelCollider", cols["RearLeft"]);
            Set(so, "rearRightWheelCollider", cols["RearRight"]);
            so.ApplyModifiedPropertiesWithoutUndo();

            Log("EzerealCarController wheel meshes + colliders rewired.");
        }

        private void Set(SerializedObject so, string field, Object value)
        {
            SerializedProperty p = so.FindProperty(field);
            if (p == null) Log($"WARNING: field '{field}' not found on {so.targetObject.GetType().Name}.");
            else p.objectReferenceValue = value;
        }

        private void RebuildBodyCollider(GameObject root, Bounds bounds)
        {
            Transform old = root.transform.Find("Body Colliders");
            if (old != null)
            {
                old.gameObject.SetActive(false);
                Log("Old 'Body Colliders' disabled (kept for reference).");
            }

            Transform existing = root.transform.Find("RTS24 Body Collider");
            if (existing != null)
                Object.DestroyImmediate(existing.gameObject);

            var go = new GameObject("RTS24 Body Collider");
            go.transform.SetParent(root.transform, false);

            BoxCollider box = go.AddComponent<BoxCollider>();
            box.center = bounds.center;
            box.size = bounds.size;

            Log($"Body collider rebuilt as a single box {Fmt(bounds.size)}. " +
                "Split it into finer boxes manually if you need accurate collision.");
        }

        private void RemapSensors(GameObject root, Bounds oldB, Bounds newB, Dictionary<string, Transform> wheels, float groundY)
        {
            Transform rootT = root.transform;
            Vector3 ratio = new Vector3(
                SafeRatio(newB.size.x, oldB.size.x),
                SafeRatio(newB.size.y, oldB.size.y),
                SafeRatio(newB.size.z, oldB.size.z));

            // Anchors are chosen per axis so the remap preserves what actually matters:
            //   X - the vehicle centreline, so a centred sensor stays centred and a symmetric
            //       pair stays symmetric (the renderer bounds of either model can be off-centre).
            //   Y - the ground plane, so "1.5 m above the road" scales as a height, not as an
            //       offset from an arbitrary body-box centre.
            //   Z - the body-box centre, because front/rear asymmetry is a real property.
            Vector3 oldAnchor = new Vector3(0f, groundY, oldB.center.z);
            Vector3 newAnchor = new Vector3(0f, groundY, newB.center.z);

            Log($"Sensor remap ratio = {Fmt(ratio)}  anchors old={Fmt(oldAnchor)} new={Fmt(newAnchor)}");

            var buried = new List<string>();

            foreach (string groupName in RemapGroups)
            {
                Transform group = rootT.Find(groupName);
                if (group == null)
                {
                    Log($"WARNING: '{groupName}' not found.");
                    continue;
                }

                // Direct children only - nested rigs (e.g. FrontVisCam under SegmentationCamera) follow their parent.
                foreach (Transform child in group.Cast<Transform>().ToList())
                {
                    string label = child.name.Trim();
                    Vector3 before = rootT.InverseTransformPoint(child.position);

                    if (AnchoredMounts.Contains(label))
                    {
                        Log($"  {label,-22} {Fmt(before)} -> unchanged (reference frame)");
                        continue;
                    }

                    Vector3 after;
                    Transform wheel = MatchingWheel(child.name, wheels);

                    if (wheel != null)
                    {
                        after = rootT.InverseTransformPoint(wheel.position);
                    }
                    else
                    {
                        after = newAnchor + Vector3.Scale(before - oldAnchor, ratio);

                        // A mount that lands inside the new hull will render the inside of the
                        // body - proportional remapping cannot know it belonged on the roof.
                        if (newB.Contains(after))
                            buried.Add(label);
                    }

                    child.position = rootT.TransformPoint(after);
                    Log($"  {label,-22} {Fmt(before)} -> {Fmt(after)}");
                }
            }

            if (buried.Count > 0)
            {
                Log($"WARNING: these mounts ended up INSIDE the new body and must be placed by hand: " +
                    string.Join(", ", buried));
            }

            Log("VERIFY sensor extrinsics manually - recordings made with the old rig are no longer comparable.");
        }

        private static Transform MatchingWheel(string name, Dictionary<string, Transform> wheels)
        {
            string n = name.Replace(" ", string.Empty);
            if (n.IndexOf("Odometer", System.StringComparison.OrdinalIgnoreCase) < 0)
                return null;

            foreach (KeyValuePair<string, Transform> kv in wheels)
            {
                if (n.IndexOf(kv.Key, System.StringComparison.OrdinalIgnoreCase) >= 0)
                    return kv.Value;
            }
            return null;
        }

        private void TagModel(GameObject model)
        {
            MaterialTag tag = model.GetComponent<MaterialTag>();
            if (tag == null)
                tag = model.AddComponent<MaterialTag>();

            // The public setters also write the reflectance / temperature / emissivity that each
            // preset implies, so the preset tables stay owned by MaterialTag alone.
            // _includeChildren already defaults to true, which is what we want for the whole model.
            tag.SetSegmentationColor(_segmentationColor);
            tag.SetNIRPreset(_nirPreset);
            tag.SetThermalPreset(_thermalPreset);
            EditorUtility.SetDirty(tag);

            Log($"MaterialTag added: seg={_segmentationColor} nir={_nirPreset} thermal={_thermalPreset}");
        }

        private void ConvertModelMaterials()
        {
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
            if (urpLit == null)
            {
                Log("ERROR: 'Universal Render Pipeline/Lit' shader not found - materials left untouched.");
                return;
            }

            string modelDir = Path.GetDirectoryName(AssetDatabase.GetAssetPath(_modelPrefab));
            string packageRoot = Path.GetDirectoryName(modelDir).Replace('\\', '/');
            string[] guids = AssetDatabase.FindAssets("t:Material", new[] { packageRoot });

            int converted = 0;
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);

                if (mat == null || mat.shader == null) continue;
                if (mat.shader.name.StartsWith("Universal Render Pipeline")) continue;
                if (!ConvertibleShaders.Contains(mat.shader.name))
                {
                    Log($"  skipped '{mat.name}' (shader '{mat.shader.name}' is not in the convertible set)");
                    continue;
                }

                Texture mainTex = Get(mat, "_MainTex");
                Color color = mat.HasProperty("_Color") ? mat.GetColor("_Color") : Color.white;
                Texture bump = Get(mat, "_BumpMap");
                Texture metallic = Get(mat, "_MetallicGlossMap");
                Texture occlusion = Get(mat, "_OcclusionMap");
                Texture emission = Get(mat, "_EmissionMap");
                Color emissionColor = mat.HasProperty("_EmissionColor") ? mat.GetColor("_EmissionColor") : Color.black;
                float glossiness = mat.HasProperty("_Glossiness") ? mat.GetFloat("_Glossiness") : 0.5f;
                float metallicScalar = mat.HasProperty("_Metallic") ? mat.GetFloat("_Metallic") : 0f;

                mat.shader = urpLit;

                if (mainTex != null) mat.SetTexture("_BaseMap", mainTex);
                mat.SetColor("_BaseColor", color);

                if (bump != null)
                {
                    mat.SetTexture("_BumpMap", bump);
                    mat.EnableKeyword("_NORMALMAP");
                }

                if (metallic != null)
                {
                    mat.SetTexture("_MetallicGlossMap", metallic);
                    mat.EnableKeyword("_METALLICSPECGLOSSMAP");
                }
                else
                {
                    mat.SetFloat("_Metallic", metallicScalar);
                }

                mat.SetFloat("_Smoothness", glossiness);

                if (occlusion != null)
                {
                    mat.SetTexture("_OcclusionMap", occlusion);
                    mat.EnableKeyword("_OCCLUSIONMAP");
                }

                if (emission != null && emissionColor.maxColorComponent > 0f)
                {
                    mat.SetTexture("_EmissionMap", emission);
                    mat.SetColor("_EmissionColor", emissionColor);
                    mat.EnableKeyword("_EMISSION");
                    mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive;
                }

                EditorUtility.SetDirty(mat);
                converted++;
            }

            AssetDatabase.SaveAssets();
            Log($"Materials converted to URP Lit: {converted} (searched '{packageRoot}')");
            Log("  NOTE: a separate roughness map (_SpecGlossMap) cannot be used by URP Lit - " +
                "smoothness comes from the metallic map alpha. Repack the textures if the result looks flat.");
        }

        private static Texture Get(Material mat, string name)
        {
            return mat.HasProperty(name) ? mat.GetTexture(name) : null;
        }

        private static float SafeRatio(float a, float b)
        {
            return Mathf.Approximately(b, 0f) ? 1f : a / b;
        }

        private static string Fmt(Vector3 v)
        {
            return $"({v.x,6:F2},{v.y,6:F2},{v.z,6:F2})";
        }

        private void Log(string message)
        {
            _log.Add(message);
        }
    }
}
