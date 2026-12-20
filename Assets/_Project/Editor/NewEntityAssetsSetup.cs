using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine.Rendering.HighDefinition;
using UnityEngine;

/// <summary>
/// Sets up the three entity assets added on 30.9.2026 - Abrams M1, M2 Bradley and the Low Poly
/// Soldier - as patrolling entities, next to the existing Car / Human prefabs.
///
///   Tools > Entities > New Assets > 1 Convert Materials to HDRP Lit
///       Every material under Assets/Abrams, Assets/LowPoly_M2 and Assets/LowPolySoldiers_demo that
///       is not already HDRP/Lit is converted. The asset packs ship Built-in Standard / Autodesk
///       Interactive materials, which render magenta under HDRP. Standard keeps metallic and
///       smoothness in one texture and occlusion in another; HDRP wants them packed into one Mask
///       Map (R metallic, G occlusion, A smoothness), so a Mask Map is generated next to the
///       material under HDRP_Masks/. Originals are copied to a sibling _PreHDRP_Backup folder.
///       Demo-scene materials (DemoScene, sample_scene) are left alone.
///
///   Tools > Entities > New Assets > 2 Build Entity Prefabs
///       Builds Assets/_Project/Prefabs/Entities/{AbramsM1,Bradley_M2,Soldier}.prefab with the same
///       shape as Car.prefab / Human.prefab: a root carrying the patroller and MaterialTag, and the
///       model as a child. Existing prefabs are skipped; use "Rebuild" to overwrite.
///
/// Values worth checking after the first run are the constants below (speeds, target sizes, the
/// soldier's segmentation colour) - they are guesses, not project data.
/// </summary>
public static class NewEntityAssetsSetup
{
    private const string HdrpLitName = "HDRP/Lit";
    private const string BackupFolderName = "_PreHDRP_Backup";
    private const string MaskFolderName = "HDRP_Masks";
    private const string EntitiesFolder = "Assets/_Project/Prefabs/Entities";
    private const string CarTemplate = EntitiesFolder + "/Car.prefab";
    private const string HumanTemplate = EntitiesFolder + "/Human.prefab";
    private const string SoldierRunFbx = "Assets/LowPolySoldiers_demo/animation/demo_combat_run.FBX";
    private const string SoldierModelFbx = "Assets/LowPolySoldiers_demo/models/Soldier_demo.FBX";
    private const string SoldierController = EntitiesFolder + "/Soldier_Patrol.controller";
    private const int EntityLayerFallback = 6;

    // Same class values as the vehicle MaterialTags on JLTV (segmentation black, NIR metal, thermal vehicle).
    private static readonly Color VehicleSegmentation = Color.black;
    // No Human class colour exists in the project yet - set this to whatever the class map uses.
    private static readonly Color HumanSegmentation = new Color(0.6f, 0f, 1f, 1f);

    private static readonly string[] MaterialRoots =
    {
        "Assets/Abrams", "Assets/LowPoly_M2", "Assets/LowPolySoldiers_demo",
    };

    private class Spec
    {
        public string PrefabName;
        public string ModelPath;
        public bool IsHuman;
        public float TargetSize;      // metres: length for vehicles, height for the soldier
        public bool SizeIsHeight;
        public float MaxSpeed, Acceleration, Deceleration, CornerRadius, MaxAngularSpeed, AngularAcceleration;
    }

    private static readonly Spec[] Specs =
    {
        new Spec
        {
            PrefabName = "AbramsM1", ModelPath = "Assets/Abrams/Prefabs/AbramsClean.prefab",
            TargetSize = 9.8f, MaxSpeed = 8f, Acceleration = 3f, Deceleration = 5f,
            CornerRadius = 4f, MaxAngularSpeed = 90f, AngularAcceleration = 180f,
        },
        new Spec
        {
            PrefabName = "Bradley_M2", ModelPath = "Assets/LowPoly_M2/Prefabs/M2_Bradley.prefab",
            TargetSize = 6.5f, MaxSpeed = 10f, Acceleration = 4f, Deceleration = 6f,
            CornerRadius = 3f, MaxAngularSpeed = 120f, AngularAcceleration = 240f,
        },
        new Spec
        {
            PrefabName = "Soldier", ModelPath = "Assets/LowPolySoldiers_demo/Soldier_demo_Prefab.prefab",
            IsHuman = true, TargetSize = 1.8f, SizeIsHeight = true, MaxSpeed = 3f, Acceleration = 8f,
            Deceleration = 10f, CornerRadius = 1f, MaxAngularSpeed = 360f, AngularAcceleration = 720f,
        },
    };

    // ---------------------------------------------------------------------------------------
    // Menu
    // ---------------------------------------------------------------------------------------

    [MenuItem("Tools/Entities/New Assets/Run All (convert + build)", priority = 100)]
    public static void RunAll()
    {
        ConvertMaterials();
        BuildPrefabs(false);
    }

    [MenuItem("Tools/Entities/New Assets/1 Convert Materials to HDRP Lit", priority = 101)]
    public static void ConvertMaterials()
    {
        Shader hdrp = Shader.Find(HdrpLitName);
        if (hdrp == null)
        {
            Debug.LogError("NewEntityAssetsSetup: 'HDRP/Lit' not found - is HDRP resolved?");
            return;
        }

        int converted = 0, skipped = 0;
        foreach (string guid in AssetDatabase.FindAssets("t:Material", MaterialRoots))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (path.Contains("/" + BackupFolderName + "/") || path.Contains("/DemoScene/") || path.Contains("/sample_scene/"))
                continue;

            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null || mat.shader == hdrp) { skipped++; continue; }

            string shaderName = mat.shader != null ? mat.shader.name : "";
            if (shaderName.StartsWith("Skybox") || shaderName.StartsWith("Hidden")) { skipped++; continue; }

            ConvertMaterial(mat, path, hdrp);
            converted++;
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log($"NewEntityAssetsSetup: {converted} material(s) converted to HDRP/Lit, {skipped} skipped. " +
                  $"Originals are in sibling '{BackupFolderName}' folders. Emission is copied as raw nits - retune by eye.");
    }

    [MenuItem("Tools/Entities/New Assets/2 Build Entity Prefabs", priority = 102)]
    private static void BuildMissing() => BuildPrefabs(false);

    [MenuItem("Tools/Entities/New Assets/2b Rebuild Entity Prefabs (overwrite)", priority = 103)]
    private static void Rebuild() => BuildPrefabs(true);

    // ---------------------------------------------------------------------------------------
    // Materials
    // ---------------------------------------------------------------------------------------

    private static void ConvertMaterial(Material mat, string path, Shader hdrp)
    {
        // Read everything from the serialized data BEFORE the shader changes. The saved properties
        // outlive the shader, and Material.HasProperty ignores property type (see CLAUDE.md).
        var so = new SerializedObject(mat);
        Texture albedo = SavedTex(so, "_MainTex") as Texture ?? SavedTex(so, "_BaseMap") as Texture ?? SavedTex(so, "_BaseColorMap") as Texture;
        Texture normal = SavedTex(so, "_BumpMap") as Texture ?? SavedTex(so, "_NormalMap") as Texture;
        Texture metal = SavedTex(so, "_MetallicGlossMap") as Texture;
        Texture occlusion = SavedTex(so, "_OcclusionMap") as Texture;
        Texture emissionMap = SavedTex(so, "_EmissionMap") as Texture;

        Color color = SavedColor(so, "_Color", Color.white);
        Color emission = SavedColor(so, "_EmissionColor", Color.black);
        float metallic = SavedFloat(so, "_Metallic", 0f);
        float smoothness = SavedFloat(so, "_Glossiness", 0.5f);
        float glossScale = SavedFloat(so, "_GlossMapScale", 1f);
        float bumpScale = SavedFloat(so, "_BumpScale", 1f);
        bool smoothFromAlbedo = Mathf.Approximately(SavedFloat(so, "_SmoothnessTextureChannel", 0f), 1f) && albedo != null;

        Backup(path);

        Texture2D mask = null;
        if (metal != null || occlusion != null)
            mask = PackMask(metal, occlusion, albedo, smoothFromAlbedo, metallic, smoothness, glossScale, path, mat.name);

        mat.shader = hdrp;
        mat.SetColor("_BaseColor", color);
        mat.SetColor("_Color", color);
        if (albedo != null) mat.SetTexture("_BaseColorMap", albedo);

        if (normal != null)
        {
            EnsureNormalMap(normal);
            mat.SetTexture("_NormalMap", normal);
            mat.SetFloat("_NormalScale", bumpScale);
        }

        if (mask != null)
        {
            mat.SetTexture("_MaskMap", mask);
            mat.SetFloat("_MetallicRemapMin", 0f);
            mat.SetFloat("_MetallicRemapMax", 1f);
            mat.SetFloat("_SmoothnessRemapMin", 0f);
            mat.SetFloat("_SmoothnessRemapMax", 1f);
            mat.SetFloat("_AORemapMin", 0f);
            mat.SetFloat("_AORemapMax", 1f);
        }
        else
        {
            mat.SetFloat("_Metallic", metallic);
            mat.SetFloat("_Smoothness", smoothness);
        }

        if (emissionMap != null || emission.maxColorComponent > 0.001f)
        {
            mat.SetColor("_EmissiveColor", emission);
            if (emissionMap != null) mat.SetTexture("_EmissiveColorMap", emissionMap);
        }

        HDMaterial.ValidateMaterial(mat);
        EditorUtility.SetDirty(mat);
    }

    private static void Backup(string path)
    {
        string dir = Path.GetDirectoryName(path).Replace('\\', '/');
        string backupDir = dir + "/" + BackupFolderName;
        if (!AssetDatabase.IsValidFolder(backupDir))
            AssetDatabase.CreateFolder(dir, BackupFolderName);

        string target = backupDir + "/" + Path.GetFileName(path);
        if (AssetDatabase.LoadAssetAtPath<Object>(target) == null)   // never overwrite the first backup
            AssetDatabase.CopyAsset(path, target);
    }

    private static Texture2D PackMask(Texture metal, Texture occlusion, Texture albedo, bool smoothFromAlbedo,
                                      float metallicConst, float smoothConst, float glossScale,
                                      string materialPath, string materialName)
    {
        int w = 64, h = 64;
        foreach (Texture t in new[] { metal, occlusion, smoothFromAlbedo ? albedo : null })
        {
            if (t == null) continue;
            w = Mathf.Max(w, t.width);
            h = Mathf.Max(h, t.height);
        }
        w = Mathf.Min(w, 2048);
        h = Mathf.Min(h, 2048);

        Color[] m = metal != null ? ReadPixels(metal, w, h) : null;
        Color[] ao = occlusion != null ? ReadPixels(occlusion, w, h) : null;
        Color[] alb = smoothFromAlbedo ? ReadPixels(albedo, w, h) : null;

        var packed = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
        var px = new Color[w * h];
        for (int i = 0; i < px.Length; i++)
        {
            float r = m != null ? m[i].r : metallicConst;
            float g = ao != null ? ao[i].g : 1f;
            float a = alb != null ? alb[i].a * glossScale
                    : m != null ? m[i].a * glossScale
                    : smoothConst;
            px[i] = new Color(r, g, 0f, Mathf.Clamp01(a));
        }
        packed.SetPixels(px);
        packed.Apply();

        string dir = Path.GetDirectoryName(materialPath).Replace('\\', '/');
        string maskDir = dir + "/" + MaskFolderName;
        if (!AssetDatabase.IsValidFolder(maskDir))
            AssetDatabase.CreateFolder(dir, MaskFolderName);

        string assetPath = maskDir + "/" + materialName + "_Mask.png";
        File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(Application.dataPath), assetPath), packed.EncodeToPNG());
        Object.DestroyImmediate(packed);

        AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
        var importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
        if (importer != null)
        {
            importer.sRGBTexture = false;
            importer.SaveAndReimport();
        }
        return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
    }

    // Blit through a linear render target: works on non-readable and compressed textures, and an
    // sRGB-flagged source is linearised on sampling - the same thing the Standard shader did.
    private static Color[] ReadPixels(Texture src, int w, int h)
    {
        RenderTexture rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        RenderTexture prev = RenderTexture.active;
        Graphics.Blit(src, rt);
        RenderTexture.active = rt;
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
        tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        tex.Apply();
        Color[] px = tex.GetPixels();
        Object.DestroyImmediate(tex);
        RenderTexture.active = prev;
        RenderTexture.ReleaseTemporary(rt);
        return px;
    }

    private static void EnsureNormalMap(Texture tex)
    {
        var importer = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(tex)) as TextureImporter;
        if (importer != null && importer.textureType != TextureImporterType.NormalMap)
        {
            importer.textureType = TextureImporterType.NormalMap;
            importer.SaveAndReimport();
        }
    }

    private static Object SavedTex(SerializedObject so, string name)
    {
        SerializedProperty list = so.FindProperty("m_SavedProperties.m_TexEnvs");
        for (int i = 0; i < list.arraySize; i++)
        {
            SerializedProperty e = list.GetArrayElementAtIndex(i);
            if (e.FindPropertyRelative("first").stringValue == name)
                return e.FindPropertyRelative("second.m_Texture").objectReferenceValue;
        }
        return null;
    }

    private static float SavedFloat(SerializedObject so, string name, float fallback)
    {
        SerializedProperty list = so.FindProperty("m_SavedProperties.m_Floats");
        for (int i = 0; i < list.arraySize; i++)
        {
            SerializedProperty e = list.GetArrayElementAtIndex(i);
            if (e.FindPropertyRelative("first").stringValue == name)
                return e.FindPropertyRelative("second").floatValue;
        }
        return fallback;
    }

    private static Color SavedColor(SerializedObject so, string name, Color fallback)
    {
        SerializedProperty list = so.FindProperty("m_SavedProperties.m_Colors");
        for (int i = 0; i < list.arraySize; i++)
        {
            SerializedProperty e = list.GetArrayElementAtIndex(i);
            if (e.FindPropertyRelative("first").stringValue == name)
                return e.FindPropertyRelative("second").colorValue;
        }
        return fallback;
    }

    // ---------------------------------------------------------------------------------------
    // Prefabs
    // ---------------------------------------------------------------------------------------

    private static void BuildPrefabs(bool overwrite)
    {
        foreach (Spec s in Specs)
            BuildPrefab(s, overwrite);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
    }

    private static void BuildPrefab(Spec s, bool overwrite)
    {
        string outPath = $"{EntitiesFolder}/{s.PrefabName}.prefab";
        if (!overwrite && AssetDatabase.LoadAssetAtPath<GameObject>(outPath) != null)
        {
            Debug.Log($"NewEntityAssetsSetup: {outPath} exists - skipped (use Rebuild to overwrite).");
            return;
        }

        var model = AssetDatabase.LoadAssetAtPath<GameObject>(s.ModelPath);
        if (model == null)
        {
            Debug.LogError($"NewEntityAssetsSetup: model not found at {s.ModelPath}");
            return;
        }

        int layer = LayerMask.NameToLayer("Entity");
        if (layer < 0) layer = EntityLayerFallback;

        var root = new GameObject(s.PrefabName);
        try
        {
            var inst = (GameObject)PrefabUtility.InstantiatePrefab(model, root.transform);
            inst.name = s.PrefabName + "_Model";
            inst.transform.localPosition = Vector3.zero;
            inst.transform.localRotation = Quaternion.identity;
            inst.transform.localScale = Vector3.one;

            FitModel(s, inst);

            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
                t.gameObject.layer = layer;

            AddPatroller(s, root);
            AddMaterialTag(s, root);
            if (s.IsHuman) SetUpSoldierAnimator(inst);

            PrefabUtility.SaveAsPrefabAsset(root, outPath);
            Debug.Log($"NewEntityAssetsSetup: built {outPath}");
        }
        finally
        {
            Object.DestroyImmediate(root);
        }
    }

    /// <summary>Orient, scale and drop the model so the root sits at its centre, on the ground.</summary>
    private static void FitModel(Spec s, GameObject inst)
    {
        Bounds b = GetBounds(inst);
        if (b.size == Vector3.zero) return;

        // Vehicles drive along the root's +Z (GroundedPatroller uses LookRotation). If the mesh is
        // longest along X, turn it a quarter. Front vs back cannot be told from bounds - check it.
        float yaw = (!s.IsHuman && b.size.x > b.size.z) ? 90f : 0f;
        inst.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);
        b = GetBounds(inst);

        float current = s.SizeIsHeight ? b.size.y : Mathf.Max(b.size.x, b.size.z);
        float scale = 1f;
        if (current > 0.001f && (current / s.TargetSize < 0.75f || current / s.TargetSize > 1.33f))
            scale = s.TargetSize / current;
        inst.transform.localScale = Vector3.one * scale;
        b = GetBounds(inst);

        inst.transform.localPosition = new Vector3(-b.center.x, -b.min.y, -b.center.z);
        Debug.Log($"NewEntityAssetsSetup: {s.PrefabName} raw size {current:0.00} m -> scale {scale:0.###}, yaw {yaw}. " +
                  "Confirm the vehicle drives forward (turret/gun end first).");
    }

    private static Bounds GetBounds(GameObject go)
    {
        Renderer[] renderers = go.GetComponentsInChildren<Renderer>(true);
        if (renderers.Length == 0) return new Bounds();
        Bounds b = renderers[0].bounds;
        for (int i = 1; i < renderers.Length; i++) b.Encapsulate(renderers[i].bounds);
        return b;
    }

    private static void AddPatroller(Spec s, GameObject root)
    {
        Component patroller = s.IsHuman ? (Component)root.AddComponent<HumanPatroller>() : root.AddComponent<CarPatroller>();

        // Start from the existing Car / Human prefab so ground layer mask and the rest match.
        var template = AssetDatabase.LoadAssetAtPath<GameObject>(s.IsHuman ? HumanTemplate : CarTemplate);
        Component src = template != null ? template.GetComponent<GroundedPatroller>() : null;
        if (src != null && src.GetType() == patroller.GetType())
            EditorUtility.CopySerialized(src, patroller);

        var so = new SerializedObject(patroller);
        so.FindProperty("_waypointsParent").objectReferenceValue = null;
        so.FindProperty("_maxSpeed").floatValue = s.MaxSpeed;
        so.FindProperty("_acceleration").floatValue = s.Acceleration;
        so.FindProperty("_deceleration").floatValue = s.Deceleration;
        so.FindProperty("_cornerRadius").floatValue = s.CornerRadius;
        so.FindProperty("_maxAngularSpeed").floatValue = s.MaxAngularSpeed;
        so.FindProperty("_angularAcceleration").floatValue = s.AngularAcceleration;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void AddMaterialTag(Spec s, GameObject root)
    {
        var tag = root.AddComponent<MaterialTag>();
        var so = new SerializedObject(tag);
        if (s.IsHuman)
        {
            so.FindProperty("_segmentationColor").colorValue = HumanSegmentation;
            so.FindProperty("_nirPreset").intValue = (int)MaterialTag.NIRPreset.Human;
            so.FindProperty("_nirReflectance").floatValue = 0.45f;
            so.FindProperty("_thermalPreset").intValue = (int)MaterialTag.ThermalPreset.Human;
            so.FindProperty("_thermalTemperatureC").floatValue = 37f;
            so.FindProperty("_thermalEmissivity").floatValue = 0.98f;
        }
        else
        {
            so.FindProperty("_segmentationColor").colorValue = VehicleSegmentation;
            so.FindProperty("_nirPreset").intValue = (int)MaterialTag.NIRPreset.Metal;
            so.FindProperty("_nirReflectance").floatValue = 0.6f;
            so.FindProperty("_thermalPreset").intValue = (int)MaterialTag.ThermalPreset.Vehicle;
            so.FindProperty("_thermalTemperatureC").floatValue = 40f;
            so.FindProperty("_thermalEmissivity").floatValue = 0.9f;
        }
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    // ---------------------------------------------------------------------------------------
    // Soldier animation
    // ---------------------------------------------------------------------------------------

    private static void SetUpSoldierAnimator(GameObject inst)
    {
        AnimationClip run = LoadClip(SoldierRunFbx, loop: true);
        if (run == null)
        {
            Debug.LogWarning($"NewEntityAssetsSetup: no run clip in {SoldierRunFbx} - soldier has no animation.");
            return;
        }

        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(SoldierController);
        if (controller == null)
        {
            controller = AnimatorController.CreateAnimatorControllerAtPath(SoldierController);
            AnimatorState state = controller.layers[0].stateMachine.AddState("Run");
            state.motion = run;
            controller.layers[0].stateMachine.defaultState = state;
        }

        Animator animator = inst.GetComponentInChildren<Animator>(true);
        if (animator == null) animator = inst.AddComponent<Animator>();
        if (animator.avatar == null)
            animator.avatar = AssetDatabase.LoadAllAssetsAtPath(SoldierModelFbx).OfType<Avatar>().FirstOrDefault();
        animator.runtimeAnimatorController = controller;
        animator.applyRootMotion = false;
    }

    private static AnimationClip LoadClip(string fbxPath, bool loop)
    {
        if (loop && AssetImporter.GetAtPath(fbxPath) is ModelImporter importer)
        {
            ModelImporterClipAnimation[] clips = importer.clipAnimations;
            if (clips == null || clips.Length == 0) clips = importer.defaultClipAnimations;
            bool changed = false;
            foreach (var c in clips)
                if (!c.loopTime) { c.loopTime = true; changed = true; }
            if (changed)
            {
                importer.clipAnimations = clips;
                importer.SaveAndReimport();
            }
        }
        return AssetDatabase.LoadAllAssetsAtPath(fbxPath).OfType<AnimationClip>()
            .FirstOrDefault(c => !c.name.StartsWith("__preview__"));
    }
}
