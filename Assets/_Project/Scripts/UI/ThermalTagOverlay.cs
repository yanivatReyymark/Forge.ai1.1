using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Draws a small temperature tag over each synthetic thermal object (the ThermalBoxes, the
/// HotBalls, the walking person) on top of an LWIR camera tile in the Cameras panel.
///
/// Sits on the tile (a <see cref="CameraUI"/> RawImage) and follows whatever camera the tile shows,
/// so it works for the vehicle's ThermalCam (assigned when the RTS 24 spawns) and for the free VOXI
/// camera alike, in the grid and when the tile is enlarged.
///
/// Positions: the object's top is projected with the sensor camera, then mapped through the same
/// central display crop the sensor shader applies (LWIRSensor.shader: uv = 0.5 + (uv - 0.5) * crop),
/// so a tag sits on its object in the displayed image. Hidden when the object is behind the camera,
/// outside the displayed window, or blocked by something else (terrain, another object).
///
/// Values: read live from each object's <see cref="MaterialTag"/>, so the Boxes temperature bar
/// shows up immediately. An object made of several tagged parts (the person) shows its hottest part.
/// </summary>
[RequireComponent(typeof(CameraUI))]
public class ThermalTagOverlay : MonoBehaviour
{
    [Tooltip("Same profile as the camera shown in this tile; supplies the display crop.")]
    [SerializeField] private LWIRSensorProfile _profile;
    [Tooltip("Each child of these roots gets its own tag.")]
    [SerializeField] private string[] _eachChildOf = { "ThermalBoxes", "HotBalls" };
    [Tooltip("These objects get one tag each, showing their hottest tagged part.")]
    [SerializeField] private string[] _wholeObjects = { "WalkingPerson_Human" };
    [SerializeField] private bool _hideWhenOccluded = true;
    [SerializeField] private float _maxDistance = 800f;
    [SerializeField] private Color _textColor = new Color(1f, 0.85f, 0.2f, 1f);
    [SerializeField] private Color _backgroundColor = new Color(0f, 0f, 0f, 0.6f);

    private class Target
    {
        public Transform Root;
        public MaterialTag[] Tags;
        public Renderer[] Renderers;
    }

    private class Label
    {
        public RectTransform Rect;
        public TextMeshProUGUI Text;
    }

    private readonly List<Target> _targets = new();
    private readonly List<Label> _labels = new();
    private CameraUI _tile;
    private RectTransform _area;
    private TMP_FontAsset _font;
    private float _nextScan;
    private readonly RaycastHit[] _hits = new RaycastHit[16];

    private void Awake()
    {
        _tile = GetComponent<CameraUI>();
        var existing = GetComponentInChildren<TextMeshProUGUI>(true);
        if (existing != null) _font = existing.font;

        var go = new GameObject("ThermalTags", typeof(RectTransform), typeof(RectMask2D));
        _area = (RectTransform)go.transform;
        _area.SetParent(transform, false);
        _area.anchorMin = Vector2.zero;
        _area.anchorMax = Vector2.one;
        _area.offsetMin = _area.offsetMax = Vector2.zero;
        _area.SetSiblingIndex(0);   // above the image, below the tile's caption and buttons
    }

    private void LateUpdate()
    {
        if (Time.unscaledTime >= _nextScan)
        {
            Scan();
            _nextScan = Time.unscaledTime + 2f;
        }

        SimulationCamera sim = _tile._camera;
        Camera cam = sim != null ? sim.Camera : null;
        bool showing = sim != null && sim.isActiveAndEnabled && cam != null && _profile != null;

        int used = 0;
        if (showing)
        {
            Vector2 crop = _profile.DisplayCrop;
            Rect area = _area.rect;
            float fontSize = Mathf.Clamp(area.height * 0.045f, 10f, 22f);

            foreach (var t in _targets)
            {
                if (t.Root == null || !t.Root.gameObject.activeInHierarchy) continue;
                if (!TryGetBounds(t, out Bounds b)) continue;

                Vector3 anchor = new Vector3(b.center.x, b.max.y, b.center.z);
                Vector3 vp = cam.WorldToViewportPoint(anchor);
                if (vp.z <= 0.05f || vp.z > _maxDistance) continue;

                // Sensor frame -> displayed window (inverse of the shader's central crop).
                float u = 0.5f + (vp.x - 0.5f) / crop.x;
                float v = 0.5f + (vp.y - 0.5f) / crop.y;
                if (u < 0f || u > 1f || v < 0f || v > 1f) continue;

                if (_hideWhenOccluded && IsOccluded(cam.transform.position, b.center, t)) continue;

                Label label = GetLabel(used++);
                label.Text.fontSize = fontSize;
                label.Text.text = Format(HottestC(t));
                // Tags are anchored to the area's bottom-left corner, so position = uv x size.
                label.Rect.anchoredPosition = new Vector2(u * area.width, v * area.height + 2f);
            }
        }

        for (int i = 0; i < _labels.Count; i++)
        {
            bool on = i < used;
            if (_labels[i].Rect.gameObject.activeSelf != on)
                _labels[i].Rect.gameObject.SetActive(on);
        }
    }

    private static string Format(float c) => Mathf.Abs(c) >= 100f ? $"{c:0} °C" : $"{c:0.0} °C";

    private static float HottestC(Target t)
    {
        float max = float.MinValue;
        foreach (var tag in t.Tags)
            if (tag != null && tag.ThermalTemperatureC > max) max = tag.ThermalTemperatureC;
        return max;
    }

    private static bool TryGetBounds(Target t, out Bounds b)
    {
        b = default;
        bool any = false;
        foreach (var r in t.Renderers)
        {
            if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
            if (!any) { b = r.bounds; any = true; }
            else b.Encapsulate(r.bounds);
        }
        return any;
    }

    private bool IsOccluded(Vector3 from, Vector3 to, Target t)
    {
        Vector3 d = to - from;
        float dist = d.magnitude;
        int n = Physics.RaycastNonAlloc(from, d / dist, _hits, dist, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            var c = _hits[i].collider;
            if (c == null || c.transform.IsChildOf(t.Root)) continue;
            if (dist - _hits[i].distance < 0.6f) continue;           // right at the object itself
            if (_tile._camera != null && c.transform.root == _tile._camera.transform.root) continue;   // the vehicle carrying the camera
            return true;
        }
        return false;
    }

    private void Scan()
    {
        _targets.Clear();
        foreach (var rootName in _eachChildOf)
        {
            var root = GameObject.Find(rootName);
            if (root == null) continue;
            foreach (Transform child in root.transform)
                AddTarget(child);
        }
        foreach (var name in _wholeObjects)
        {
            var go = GameObject.Find(name);
            if (go != null) AddTarget(go.transform);
        }
    }

    private void AddTarget(Transform root)
    {
        var tags = root.GetComponentsInChildren<MaterialTag>(true);
        if (tags.Length == 0) return;
        _targets.Add(new Target
        {
            Root = root,
            Tags = tags,
            Renderers = root.GetComponentsInChildren<Renderer>(true),
        });
    }

    private Label GetLabel(int index)
    {
        while (_labels.Count <= index)
        {
            var bg = new GameObject("Tag", typeof(RectTransform), typeof(Image), typeof(ContentSizeFitter), typeof(HorizontalLayoutGroup));
            var rect = (RectTransform)bg.transform;
            rect.SetParent(_area, false);
            rect.anchorMin = rect.anchorMax = Vector2.zero;
            rect.pivot = new Vector2(0.5f, 0f);   // sits just above the object's top
            var img = bg.GetComponent<Image>();
            img.color = _backgroundColor;
            img.raycastTarget = false;
            var fit = bg.GetComponent<ContentSizeFitter>();
            fit.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            fit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            var layout = bg.GetComponent<HorizontalLayoutGroup>();
            layout.padding = new RectOffset(4, 4, 1, 1);
            layout.childControlWidth = layout.childControlHeight = true;

            var tx = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
            tx.transform.SetParent(rect, false);
            var text = tx.GetComponent<TextMeshProUGUI>();
            if (_font != null) text.font = _font;
            text.color = _textColor;
            text.fontStyle = FontStyles.Bold;
            text.alignment = TextAlignmentOptions.Center;
            text.textWrappingMode = TextWrappingModes.NoWrap;
            text.raycastTarget = false;

            _labels.Add(new Label { Rect = rect, Text = text });
        }
        return _labels[index];
    }
}
