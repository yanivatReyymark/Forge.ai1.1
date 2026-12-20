using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Sets up the LWIR camera:
///
///   Tools > Sensors > LWIR > 1 Create Profile and Materials
///       Creates Settings/LWIR/{LWIRSceneMaterial, LWIRSensorMaterial}.mat and
///       LWIRProfile_VOxImager.asset (VGA, 90 deg, 25 Hz, 14 bit, 1920x1024 display). Idempotent.
///
///   Tools > Sensors > LWIR > 2 Convert ThermalCamera in Vehicle Prefabs
///       Turns the ThermalCamera component on the vehicle prefabs into an LWIRCamera *in place*
///       (the component's script is swapped, so every reference to it from other components
///       survives) and assigns the profile. Backups of the prefabs are in _Backup_PreLWIR/ at the
///       project root - deliberately outside Assets, because a prefab copy carries the same
///       NetworkObject GlobalObjectIdHash as the original and duplicates make the wrong vehicle spawn.
/// </summary>
public static class LWIRSetup
{
    private const string Folder = "Assets/_Project/Settings/LWIR";
    private const string SceneMaterialPath = Folder + "/LWIRSceneMaterial.mat";
    private const string SensorMaterialPath = Folder + "/LWIRSensorMaterial.mat";
    private const string ProfilePath = Folder + "/LWIRProfile_VOxImager.asset";

    private static readonly string[] VehiclePrefabs =
    {
        "Assets/_Project/Prefabs/Network/RTS24 Truck.prefab",
        "Assets/_Project/Prefabs/Network/Electric Truck.prefab",
        "Assets/_Project/Prefabs/Network/JLTV.prefab",
    };

    [MenuItem("Tools/Sensors/LWIR/Run All", priority = 100)]
    public static void RunAll()
    {
        LWIRSensorProfile profile = CreateProfile();
        if (profile != null)
            ConvertPrefabs(profile);
    }

    [MenuItem("Tools/Sensors/LWIR/1 Create Profile and Materials", priority = 101)]
    private static void CreateMenu() => CreateProfile();

    [MenuItem("Tools/Sensors/LWIR/2 Convert ThermalCamera in Vehicle Prefabs", priority = 102)]
    private static void ConvertMenu()
    {
        var profile = AssetDatabase.LoadAssetAtPath<LWIRSensorProfile>(ProfilePath);
        if (profile == null) profile = CreateProfile();
        if (profile != null) ConvertPrefabs(profile);
    }

    private static LWIRSensorProfile CreateProfile()
    {
        Shader scene = Shader.Find("Hidden/LWIRReplacement");
        Shader sensor = Shader.Find("Hidden/LWIRSensor");
        if (scene == null || sensor == null)
        {
            Debug.LogError("LWIRSetup: LWIR shaders not found (compile errors in the shaders?).");
            return null;
        }

        if (!AssetDatabase.IsValidFolder(Folder))
        {
            if (!AssetDatabase.IsValidFolder("Assets/_Project/Settings"))
                AssetDatabase.CreateFolder("Assets/_Project", "Settings");
            AssetDatabase.CreateFolder("Assets/_Project/Settings", "LWIR");
        }

        var sceneMat = AssetDatabase.LoadAssetAtPath<Material>(SceneMaterialPath);
        if (sceneMat == null)
        {
            sceneMat = new Material(scene) { name = "LWIRSceneMaterial" };
            // Untagged geometry falls back to these: the ground class, as for the other sensors.
            sceneMat.SetFloat("_ThermalTemperatureC", 35f);
            sceneMat.SetFloat("_ThermalEmissivity", 0.92f);
            sceneMat.SetFloat("_AmbientTemperatureC", 20f);
            AssetDatabase.CreateAsset(sceneMat, SceneMaterialPath);
        }

        var sensorMat = AssetDatabase.LoadAssetAtPath<Material>(SensorMaterialPath);
        if (sensorMat == null)
        {
            sensorMat = new Material(sensor) { name = "LWIRSensorMaterial" };
            AssetDatabase.CreateAsset(sensorMat, SensorMaterialPath);
        }

        var profile = AssetDatabase.LoadAssetAtPath<LWIRSensorProfile>(ProfilePath);
        if (profile == null)
        {
            profile = ScriptableObject.CreateInstance<LWIRSensorProfile>();
            AssetDatabase.CreateAsset(profile, ProfilePath);
        }
        profile.sceneMaterial = sceneMat;
        profile.sensorMaterial = sensorMat;
        EditorUtility.SetDirty(profile);

        AssetDatabase.SaveAssets();
        Debug.Log($"LWIRSetup: profile and materials ready in {Folder}");
        return profile;
    }

    private static void ConvertPrefabs(LWIRSensorProfile profile)
    {
        MonoScript script = AssetDatabase.FindAssets("LWIRCamera t:MonoScript")
            .Select(g => AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(g)))
            .FirstOrDefault(s => s != null && s.GetClass() == typeof(LWIRCamera));
        if (script == null)
        {
            Debug.LogError("LWIRSetup: LWIRCamera script not found.");
            return;
        }

        foreach (string path in VehiclePrefabs)
        {
            GameObject root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                int swapped = 0;
                foreach (ThermalCamera tc in root.GetComponentsInChildren<ThermalCamera>(true))
                {
                    var so = new SerializedObject(tc);
                    so.FindProperty("m_Script").objectReferenceValue = script;
                    so.ApplyModifiedPropertiesWithoutUndo();
                    swapped++;
                }

                int assigned = 0;
                foreach (LWIRCamera lc in root.GetComponentsInChildren<LWIRCamera>(true))
                {
                    var so = new SerializedObject(lc);
                    so.FindProperty("_profile").objectReferenceValue = profile;
                    so.ApplyModifiedPropertiesWithoutUndo();
                    assigned++;
                }

                if (assigned > 0)
                    PrefabUtility.SaveAsPrefabAsset(root, path);
                Debug.Log($"LWIRSetup: {path} - {swapped} ThermalCamera swapped, {assigned} LWIRCamera configured.");
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
    }
}
