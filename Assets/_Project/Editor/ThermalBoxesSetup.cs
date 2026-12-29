using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Builds the ten LWIR reference boxes (1 x 1 x 1 m, ten materials ordered by thermal emissivity) in the
/// open scene, in front of the Vehicle Spawn Point. Source: ThermalBoxes_LWIR_Unity.zip (LWIR_signatures.csv).
///
/// The package's own scene, URP shader and view controller are not used - the boxes go through the
/// project's normal MaterialTag / LWIR sensor path. Each box's temperature is the package's apparent
/// side-face temperature (boxes at 60 C, ground 15 C, sky -20 C, tau 1), so the relative signatures
/// (copper coldest, matte black hottest) are the package's. Top faces are not modelled separately.
///
/// Menu: Tools > Sensors > Thermal Boxes > Build In Open Scene
/// </summary>
public static class ThermalBoxesSetup
{
    private const string RootName = "ThermalBoxes";
    private const string MaterialFolder = "Assets/_Project/Settings/ThermalBoxes";

    private struct BoxDef
    {
        public string name;
        public float emissivity;
        public float apparentSideC;   // from LWIR_signatures.csv
        public string albedoHex;
        public float metallic;
        public float smoothness;
        public BoxDef(string n, float e, float t, string hex, float m, float s)
        { name = n; emissivity = e; apparentSideC = t; albedoHex = hex; metallic = m; smoothness = s; }
    }

    private static readonly BoxDef[] Boxes =
    {
        new BoxDef("Polished copper",   0.03f,  1.7f, "#C9825A", 1f,   0.85f),
        new BoxDef("Polished aluminum", 0.05f,  3.3f, "#D9DDE2", 1f,   0.88f),
        new BoxDef("Galvanized steel",  0.23f, 16.5f, "#A9B0B6", 1f,   0.55f),
        new BoxDef("Brushed stainless", 0.35f, 24.5f, "#B8BCC0", 1f,   0.65f),
        new BoxDef("Rusted iron",       0.65f, 42.1f, "#8A4A26", 0f,   0.05f),
        new BoxDef("Anodized aluminum", 0.77f, 48.5f, "#3C4F6B", 0.2f, 0.50f),
        new BoxDef("Oak wood",          0.90f, 55.1f, "#A97A4B", 0f,   0.20f),
        new BoxDef("Concrete",          0.92f, 56.1f, "#9A9894", 0f,   0.05f),
        new BoxDef("Red brick",         0.93f, 56.6f, "#9B4433", 0f,   0.05f),
        new BoxDef("Matte black paint", 0.97f, 58.6f, "#18191B", 0f,   0.02f),
    };

    private const string BallsRootName = "HotBalls";
    private const string HotBallMaterial = MaterialFolder + "/HotBall.mat";
    private const float HotBallC = 500f;
    private const float HotBallDiameter = 0.7f;

    [MenuItem("Tools/Sensors/Thermal Boxes/Build In Open Scene")]
    public static void Build()
    {
        var spawn = GameObject.Find("Vehicle Spawn Point");
        if (spawn == null) { Debug.LogError("ThermalBoxes: 'Vehicle Spawn Point' not found in the open scene."); return; }
        Transform sp = spawn.transform;
        BuildAt(sp.position + sp.forward * 14f, sp.eulerAngles.y, spawn.scene, withBalls: false);
    }

    /// <summary>
    /// Builds the ten boxes and the two 500 C hot balls with the front row centred on
    /// <paramref name="frontCentre"/>, rows running across <paramref name="yawDeg"/> (the direction the
    /// camera is expected to look from). Every object is dropped onto the surface below it. Replaces
    /// any existing ThermalBoxes / HotBalls roots. The scene is marked modified, not saved.
    /// </summary>
    public static void BuildAt(Vector3 frontCentre, float yawDeg, UnityEngine.SceneManagement.Scene scene, bool withBalls = true)
    {
        foreach (var name in new[] { RootName, BallsRootName })
        {
            if (!withBalls && name == BallsRootName) continue;
            var old = GameObject.Find(name);
            if (old != null) Undo.DestroyObjectImmediate(old);
        }

        Directory.CreateDirectory(MaterialFolder);
        var root = new GameObject(RootName);
        Undo.RegisterCreatedObjectUndo(root, "Build thermal boxes");
        UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root, scene);

        Quaternion yaw = Quaternion.Euler(0f, yawDeg, 0f);
        Vector3 fwd = yaw * Vector3.forward, right = yaw * Vector3.right;
        Physics.SyncTransforms();

        // Two staggered rows of five, 2.2 m apart, the second row 6 m behind the first. Ordered left to
        // right by emissivity, row 1 = boxes 1-5, row 2 = boxes 6-10.
        for (int i = 0; i < Boxes.Length; i++)
        {
            int row = i / 5, col = i % 5;
            float across = (col - 2) * 2.2f + (row == 1 ? 1.1f : 0f);
            Vector3 probe = frontCentre + fwd * (6f * row) + right * across;
            Vector3 pos = new Vector3(probe.x, GroundY(probe) + 0.5f, probe.z);

            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = $"ThermalBox_{i + 1:00}_{Boxes[i].name.Replace(' ', '_')}";
            go.transform.SetParent(root.transform, false);
            go.transform.position = pos;
            go.transform.rotation = yaw;
            go.isStatic = false;

            var mat = MakeMaterial(i);
            go.GetComponent<MeshRenderer>().sharedMaterial = mat;

            var tag = go.AddComponent<MaterialTag>();
            var so = new SerializedObject(tag);
            Color albedo = mat.GetColor("_BaseColor");
            float lum = albedo.maxColorComponent * 0.6f + 0.2f;
            so.FindProperty("_segmentationColor").colorValue = new Color(0.55f, 0.55f, 0.55f);   // placeholder class colour
            so.FindProperty("_nirPreset").enumValueIndex = 0;                                    // Custom
            so.FindProperty("_nirReflectance").floatValue = Mathf.Clamp01(lum);
            so.FindProperty("_thermalPreset").enumValueIndex = 0;                                // Custom
            so.FindProperty("_thermalTemperatureC").floatValue = Boxes[i].apparentSideC;
            so.FindProperty("_thermalEmissivity").floatValue = Boxes[i].emissivity;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        if (withBalls)
        {
            // Two hot balls beside the right end of the front row, 1.6 m apart, resting on the ground.
            var balls = new GameObject(BallsRootName);
            Undo.RegisterCreatedObjectUndo(balls, "Build hot balls");
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(balls, scene);
            var ballMat = AssetDatabase.LoadAssetAtPath<Material>(HotBallMaterial);
            if (ballMat == null) Debug.LogWarning($"ThermalBoxes: {HotBallMaterial} not found - hot balls use the default material.");
            for (int b = 0; b < 2; b++)
            {
                Vector3 probe = frontCentre + right * (7.5f + 1.6f * b) + fwd * (1.5f * b);
                var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                go.name = $"HotBall_{b + 1:00}_{HotBallC:0}C";
                go.transform.SetParent(balls.transform, false);
                go.transform.localScale = Vector3.one * HotBallDiameter;
                go.transform.position = new Vector3(probe.x, GroundY(probe) + HotBallDiameter * 0.5f, probe.z);
                if (ballMat != null) go.GetComponent<MeshRenderer>().sharedMaterial = ballMat;

                var so = new SerializedObject(go.AddComponent<MaterialTag>());
                so.FindProperty("_segmentationColor").colorValue = new Color(0.55f, 0.55f, 0.55f);
                so.FindProperty("_nirPreset").enumValueIndex = 0;
                so.FindProperty("_nirReflectance").floatValue = 0.15f;
                so.FindProperty("_thermalPreset").enumValueIndex = 0;
                so.FindProperty("_thermalTemperatureC").floatValue = HotBallC;
                so.FindProperty("_thermalEmissivity").floatValue = 0.95f;
                so.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        EditorSceneManager.MarkSceneDirty(scene);
        Debug.Log($"ThermalBoxes: built {Boxes.Length} boxes{(withBalls ? " and 2 hot balls" : "")} at {frontCentre} " +
                  $"facing {yawDeg:0} deg in '{scene.name}' (scene is modified, not saved).");
    }

    /// <summary>
    /// Height of the surface under a point. The ray starts 5 km up because terrain colliders are
    /// one-sided (a ray from underground finds nothing) and some maps sit far from y = 0.
    /// </summary>
    private static float GroundY(Vector3 p)
    {
        var start = new Vector3(p.x, 5000f, p.z);
        return Physics.Raycast(start, Vector3.down, out RaycastHit hit, 20000f) ? hit.point.y : p.y;
    }

    private static Material MakeMaterial(int i)
    {
        var def = Boxes[i];
        string path = $"{MaterialFolder}/ThermalBox_{i + 1:00}_{def.name.Replace(' ', '_')}.mat";
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (mat == null)
        {
            mat = new Material(Shader.Find("HDRP/Lit"));
            AssetDatabase.CreateAsset(mat, path);
        }
        ColorUtility.TryParseHtmlString(def.albedoHex, out Color c);
        mat.SetColor("_BaseColor", c);
        mat.SetFloat("_Metallic", def.metallic);
        mat.SetFloat("_Smoothness", def.smoothness);
        EditorUtility.SetDirty(mat);
        AssetDatabase.SaveAssets();
        return mat;
    }
}
