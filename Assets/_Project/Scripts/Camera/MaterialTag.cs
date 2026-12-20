using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Unified component that sets all material properties for special camera rendering
/// (segmentation, NIR, thermal) via MaterialPropertyBlock.
/// </summary>
public class MaterialTag : MonoBehaviour
{
    public enum NIRPreset
    {
        Custom,
        Vegetation,
        Water,
        Concrete,
        Asphalt,
        Soil,
        Plastic,
        Metal,
        Glass,
        Sky,
        Human,
    }

    public enum ThermalPreset
    {
        Custom,
        Human,
        Vehicle,
        Drone,
        VegetationLive,
        Concrete,
        Metal,
        Glass,
        Sky,
        Water,
        Asphalt,
        Soil,
        Wood,
    }

    private static readonly Dictionary<NIRPreset, float> NIRPresetValues = new Dictionary<NIRPreset, float>
    {
        { NIRPreset.Vegetation, 0.85f },
        { NIRPreset.Water, 0.08f },
        { NIRPreset.Concrete, 0.40f },
        { NIRPreset.Asphalt, 0.15f },
        { NIRPreset.Soil, 0.25f },
        { NIRPreset.Plastic, 0.50f },
        { NIRPreset.Metal, 0.60f },
        { NIRPreset.Glass, 0.20f },
        { NIRPreset.Sky, 0.05f },
        { NIRPreset.Human, 0.45f },
    };

    private static readonly Dictionary<ThermalPreset, (float temperatureC, float emissivity)> ThermalPresetValues =
        new Dictionary<ThermalPreset, (float, float)>
    {
        { ThermalPreset.Human, (37f, 0.98f) },
        { ThermalPreset.Vehicle, (40f, 0.90f) },
        { ThermalPreset.Drone, (32f, 0.90f) },
        { ThermalPreset.VegetationLive, (22f, 0.96f) },
        { ThermalPreset.Concrete, (25f, 0.92f) },
        { ThermalPreset.Metal, (25f, 0.20f) },
        { ThermalPreset.Glass, (25f, 0.85f) },
        { ThermalPreset.Sky, (-30f, 1.0f) },
        { ThermalPreset.Water, (20f, 0.96f) },
        { ThermalPreset.Asphalt, (35f, 0.93f) },
        { ThermalPreset.Soil, (22f, 0.92f) },
        { ThermalPreset.Wood, (23f, 0.90f) },
    };

    private const float ThermalMinC = 0f; //-10f; // -20
    private const float ThermalMaxC = 36f; // 60

    private static readonly int SegmentationColorId = Shader.PropertyToID("_SegmentationColor");
    private static readonly int NIRReflectanceId = Shader.PropertyToID("_NIRReflectance");
    private static readonly int ThermalTemperatureId = Shader.PropertyToID("_ThermalTemperature");
    private static readonly int ThermalEmissivityId = Shader.PropertyToID("_ThermalEmissivity");
    private static readonly int ThermalTemperatureCId = Shader.PropertyToID("_ThermalTemperatureC");
    private static readonly int LwirAlphaClipId = Shader.PropertyToID("_LWIRAlphaClip");
    private static readonly int HotSpotAId = Shader.PropertyToID("_ThermalHotSpotA");
    private static readonly int HotSpotADeltaId = Shader.PropertyToID("_ThermalHotSpotADelta");
    private static readonly int HotSpotBId = Shader.PropertyToID("_ThermalHotSpotB");
    private static readonly int HotSpotBDeltaId = Shader.PropertyToID("_ThermalHotSpotBDelta");
    private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
    private static readonly int AlbedoTexId = Shader.PropertyToID("_Albedo");
    private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
    private static readonly int CutoffId = Shader.PropertyToID("_Cutoff");
    private static readonly HashSet<MaterialTag> _instances = new HashSet<MaterialTag>();

    public static IReadOnlyCollection<MaterialTag> Instances => _instances;

    [Header("Segmentation")]
    [SerializeField] private Color _segmentationColor = Color.white;

    [Header("NIR")]
    [SerializeField] private NIRPreset _nirPreset = NIRPreset.Custom;
    [SerializeField][Range(0f, 1f)] private float _nirReflectance = 0.5f;

    [Header("Thermal")]
    [SerializeField] private ThermalPreset _thermalPreset = ThermalPreset.Custom;
    [SerializeField] private float _thermalTemperatureC = 25f;
    [SerializeField][Range(0f, 1f)] private float _thermalEmissivity = 0.9f;

    /// <summary>A warm (or cold) patch on a surface: an engine deck, an exhaust, a brake disc. LWIR only.</summary>
    [System.Serializable]
    public struct ThermalHotSpot
    {
        [Tooltip("Centre in the local space of the renderer that is drawn (for a model at the origin: model space).")]
        public Vector3 localCenter;
        [Tooltip("Metres. 0 switches the hot spot off.")]
        public float radius;
        [Tooltip("Added to the surface temperature at the centre, fading smoothly to zero at the radius.")]
        public float deltaC;
    }

    [Header("Thermal hot spots (LWIR only)")]
    [SerializeField] private ThermalHotSpot _hotSpotA;
    [SerializeField] private ThermalHotSpot _hotSpotB;

    [Header("Settings")]
    [Tooltip("If set, only apply to material slots using this material. If empty, apply to all slots.")]
    [SerializeField] private Material _targetMaterial;
    [SerializeField] private bool _includeChildren = true;

    private readonly List<Renderer> _taggedRenderers = new List<Renderer>();
    private bool _initialized;

    public IReadOnlyList<Renderer> Renderers => _taggedRenderers;
    public Color SegmentationColor => _segmentationColor;
    public float NIRReflectance => _nirReflectance;
    public float ThermalTemperatureC => _thermalTemperatureC;
    public float ThermalEmissivity => _thermalEmissivity;

    private void Awake()
    {
        Initialize();
    }

    private void OnEnable()
    {
        if (!_initialized)
            Initialize();

        ApplyProperties();
        _instances.Add(this);
    }

    private void OnDisable()
    {
        _instances.Remove(this);
    }

    private bool IsSlotClaimedBySibling(Material mat)
    {
        if (mat == null) return false;
        foreach (var sibling in gameObject.GetComponents<MaterialTag>())
        {
            if (sibling != this && sibling._targetMaterial == mat)
                return true;
        }
        return false;
    }

    private void Initialize()
    {
        _taggedRenderers.Clear();

        if (_includeChildren)
        {
            foreach (var renderer in GetComponentsInChildren<Renderer>(false))
            {
                // Renderer belongs to us if the nearest ancestor with a MaterialTag is our GameObject.
                var nearest = renderer.GetComponentInParent<MaterialTag>();
                if (nearest != null && nearest.gameObject == gameObject)
                    _taggedRenderers.Add(renderer);
            }
        }
        else
        {
            var renderer = GetComponent<Renderer>();
            if (renderer != null)
                _taggedRenderers.Add(renderer);
        }

        _initialized = true;
    }

    private void ApplyProperties()
    {
        foreach (var renderer in _taggedRenderers)
        {
            if (renderer == null) continue;

            var materials = renderer.sharedMaterials;
            for (int i = 0; i < materials.Length; i++)
            {
                var mat = materials[i];
                if (_targetMaterial != null && mat != _targetMaterial)
                    continue;

                // Catch-all: skip slots claimed by a sibling MaterialTag with a specific target.
                if (_targetMaterial == null && IsSlotClaimedBySibling(mat))
                    continue;

                var block = new MaterialPropertyBlock();
                renderer.GetPropertyBlock(block, i);

                // Segmentation
                block.SetColor(SegmentationColorId, _segmentationColor);

                // NIR
                block.SetFloat(NIRReflectanceId, _nirReflectance);
                if (mat != null)
                {

                    Texture tex = null;

                    if (mat.HasProperty(MainTexId))
                        tex = mat.GetTexture(MainTexId);
                    else if (mat.HasProperty(BaseMapId))
                        tex = mat.GetTexture(BaseMapId);
                    else if (mat.HasProperty(AlbedoTexId))
                        tex = mat.GetTexture(AlbedoTexId);

                    if (tex != null && mat.HasProperty(MainTexId))
                    {
                        block.SetTexture(MainTexId, tex);
                    }

                    if (mat.shader.name == "M_BlendMaster")
                        block.SetFloat(CutoffId, 0);

                    // HDRP/Lit tells us whether alpha clipping is on. When it is off the albedo's alpha
                    // channel means nothing, so the LWIR pass must not clip with it. Materials we cannot
                    // classify keep the default (clip on).
                    if (mat.HasProperty("_AlphaCutoffEnable"))
                        block.SetFloat(LwirAlphaClipId, mat.GetFloat("_AlphaCutoffEnable") > 0.5f ? 1f : 0f);
                }

                // Thermal (temperature and emissivity passed separately for edge cooling)
                float normalizedTemp = Mathf.InverseLerp(ThermalMinC, ThermalMaxC, _thermalTemperatureC);
                block.SetFloat(ThermalTemperatureId, normalizedTemp);
                block.SetFloat(ThermalEmissivityId, _thermalEmissivity);
                // Absolute temperature for the LWIR sensor: the normalised value above is clamped to
                // 0-36 C, which flattens anything hotter (engines) or colder (sky) than that.
                block.SetFloat(ThermalTemperatureCId, _thermalTemperatureC);
                block.SetVector(HotSpotAId, new Vector4(_hotSpotA.localCenter.x, _hotSpotA.localCenter.y, _hotSpotA.localCenter.z, _hotSpotA.radius));
                block.SetFloat(HotSpotADeltaId, _hotSpotA.deltaC);
                block.SetVector(HotSpotBId, new Vector4(_hotSpotB.localCenter.x, _hotSpotB.localCenter.y, _hotSpotB.localCenter.z, _hotSpotB.radius));
                block.SetFloat(HotSpotBDeltaId, _hotSpotB.deltaC);

                renderer.SetPropertyBlock(block, i);

                // Material-override passes (the LWIR sensor) read the renderer-wide block and ignore
                // per-slot blocks. With a single material the two are the same thing, so set both.
                // (Not done for multi-material renderers: their per-slot textures would collide.)
                if (materials.Length == 1)
                    renderer.SetPropertyBlock(block);
            }
        }
    }

    /// <summary>
    /// Writes this tag's values into its renderers straight away, instead of waiting for
    /// OnEnable. Needed to render a sensor camera outside play mode: Awake and OnEnable never
    /// run there, so with no property block every renderer falls back to the override material's
    /// own values - which are the ground class - and the whole image comes back a uniform ground
    /// colour that looks exactly like a broken sensor.
    /// </summary>
    public void ApplyNow()
    {
        Initialize();
        ApplyProperties();
    }

    public void SetSegmentationColor(Color color)
    {
        _segmentationColor = color;
        if (_initialized)
            ApplyProperties();
    }

    public void SetNIRReflectance(float reflectance)
    {
        _nirReflectance = Mathf.Clamp01(reflectance);
        _nirPreset = NIRPreset.Custom;
        if (_initialized)
            ApplyProperties();
    }

    public void SetNIRPreset(NIRPreset preset)
    {
        _nirPreset = preset;
        if (preset != NIRPreset.Custom)
            _nirReflectance = NIRPresetValues[preset];
        if (_initialized)
            ApplyProperties();
    }

    public void SetThermalTemperature(float temperatureC)
    {
        _thermalTemperatureC = temperatureC;
        _thermalPreset = ThermalPreset.Custom;
        if (_initialized)
            ApplyProperties();
    }

    public void SetThermalEmissivity(float emissivity)
    {
        _thermalEmissivity = Mathf.Clamp01(emissivity);
        _thermalPreset = ThermalPreset.Custom;
        if (_initialized)
            ApplyProperties();
    }

    public void SetThermalPreset(ThermalPreset preset)
    {
        _thermalPreset = preset;
        if (preset != ThermalPreset.Custom)
        {
            var values = ThermalPresetValues[preset];
            _thermalTemperatureC = values.temperatureC;
            _thermalEmissivity = values.emissivity;
        }
        if (_initialized)
            ApplyProperties();
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        if (_nirPreset != NIRPreset.Custom)
            _nirReflectance = NIRPresetValues[_nirPreset];

        if (_thermalPreset != ThermalPreset.Custom)
        {
            var values = ThermalPresetValues[_thermalPreset];
            _thermalTemperatureC = values.temperatureC;
            _thermalEmissivity = values.emissivity;
        }

        if (Application.isPlaying && _initialized)
            ApplyProperties();
    }
#endif
}
