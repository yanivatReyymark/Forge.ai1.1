using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Adds an "Enlarge" button to every camera tile in the Cameras panel.
/// Clicking it expands that camera's image over the whole camera area (covering the other
/// cameras, keeping the image aspect ratio). Clicking the button again - or enlarging another
/// camera - returns the panel to its basic grid layout.
/// Also adds a checkbox, hidden until the mouse hovers over a tile, that turns that camera on/off.
/// Added automatically by <see cref="CameraPanelsList"/>.
/// </summary>
public class CameraPanelMaximizer : MonoBehaviour
{
    [SerializeField] private string enlargeLabel = "Enlarge";
    [SerializeField] private string restoreLabel = "Back";
    [SerializeField] private float margin = 4f;
    [SerializeField] private float fallbackAreaHeight = 650f;

    private class Entry
    {
        public CameraUI Tile;
        public RectTransform Rect;
        public LayoutElement Layout;
        public TextMeshProUGUI ButtonText;
        public Toggle PowerToggle;
        public GameObject PowerRoot;
    }

    /// <summary>Shows the power checkbox while the pointer is over the tile (or any of its children).</summary>
    private class TileHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        public CanvasGroup Target;
        public void OnPointerEnter(PointerEventData e) { if (Target != null) Target.alpha = 1f; }
        public void OnPointerExit(PointerEventData e) { if (Target != null) Target.alpha = 0f; }
        private void OnDisable() { if (Target != null) Target.alpha = 0f; }
    }

    /// <summary>
    /// The camera currently filling the panel, or null when the panel is back to its grid.
    ///
    /// Static and event-driven so that things which only make sense next to one enlarged camera -
    /// the LWIR temperature sliders, for instance - can follow it without this class having to know
    /// what they are.
    /// </summary>
    public static SimulationCamera Maximized { get; private set; }

    public static event System.Action<SimulationCamera> MaximizedChanged;

    private static void SetMaximized(SimulationCamera camera)
    {
        if (Maximized == camera) return;
        Maximized = camera;
        MaximizedChanged?.Invoke(camera);
    }

    private RectTransform _panel;
    private RectTransform _backdrop;
    private RectTransform _sensorsRect;
    private readonly List<Entry> _entries = new();
    private Entry _active;

    // Saved layout of the enlarged tile
    private Vector2 _savedAnchorMin, _savedAnchorMax, _savedPivot, _savedPos, _savedSize;
    private int _savedIndex;

    private void Awake()
    {
        _panel = (RectTransform)transform;

        var go = new GameObject("MaximizeBackdrop", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
        _backdrop = (RectTransform)go.transform;
        _backdrop.SetParent(_panel, false);
        go.GetComponent<LayoutElement>().ignoreLayout = true;
        go.GetComponent<Image>().color = Color.black;
        go.SetActive(false);

        foreach (var tile in GetComponentsInChildren<CameraUI>(true))
            CreateEntry(tile);

        var sensors = FindFirstObjectByType<SensorsPanelUI>(FindObjectsInactive.Include);
        if (sensors != null)
            _sensorsRect = sensors.transform as RectTransform;
    }

    /// <summary>
    /// A scene load destroys this without ever calling Restore, so the static would otherwise keep
    /// naming a camera that no longer exists and the followers would stay shown.
    /// </summary>
    private void OnDisable() => SetMaximized(null);

    private void CreateEntry(CameraUI tile)
    {
        var entry = new Entry
        {
            Tile = tile,
            Rect = (RectTransform)tile.transform,
            Layout = tile.GetComponent<LayoutElement>() ?? tile.gameObject.AddComponent<LayoutElement>()
        };

        var btnGo = new GameObject("EnlargeButton", typeof(RectTransform), typeof(Image), typeof(Button));
        var btnRect = (RectTransform)btnGo.transform;
        btnRect.SetParent(tile.transform, false);
        btnRect.anchorMin = btnRect.anchorMax = btnRect.pivot = new Vector2(1f, 1f);
        btnRect.anchoredPosition = new Vector2(-4f, -4f);
        btnRect.sizeDelta = new Vector2(70f, 26f);
        btnGo.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.6f);

        var txtGo = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
        var txtRect = (RectTransform)txtGo.transform;
        txtRect.SetParent(btnRect, false);
        txtRect.anchorMin = Vector2.zero;
        txtRect.anchorMax = Vector2.one;
        txtRect.offsetMin = txtRect.offsetMax = Vector2.zero;
        var txt = txtGo.GetComponent<TextMeshProUGUI>();
        var existing = tile.GetComponentInChildren<TextMeshProUGUI>(true);
        if (existing != null && existing != txt)
            txt.font = existing.font;
        txt.text = enlargeLabel;
        txt.fontSize = 14;
        txt.alignment = TextAlignmentOptions.Center;
        txt.color = Color.white;
        txt.raycastTarget = false;
        entry.ButtonText = txt;

        btnGo.GetComponent<Button>().onClick.AddListener(() => Toggle(entry));
        CreatePowerToggle(entry, existing != null ? existing.font : null);
        _entries.Add(entry);
    }

    // Checkbox in the tile's top-left corner; invisible (but still hoverable) until the tile is hovered.
    private void CreatePowerToggle(Entry entry, TMP_FontAsset font)
    {
        var root = new GameObject("PowerToggle", typeof(RectTransform), typeof(Image), typeof(CanvasGroup), typeof(Toggle));
        var rootRect = (RectTransform)root.transform;
        rootRect.SetParent(entry.Rect, false);
        rootRect.anchorMin = rootRect.anchorMax = rootRect.pivot = new Vector2(0f, 1f);
        rootRect.anchoredPosition = new Vector2(4f, -4f);
        rootRect.sizeDelta = new Vector2(64f, 26f);
        root.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.6f);

        var group = root.GetComponent<CanvasGroup>();
        group.alpha = 0f;

        var box = new GameObject("Box", typeof(RectTransform), typeof(Image));
        var boxRect = (RectTransform)box.transform;
        boxRect.SetParent(rootRect, false);
        boxRect.anchorMin = boxRect.anchorMax = boxRect.pivot = new Vector2(0f, 0.5f);
        boxRect.anchoredPosition = new Vector2(5f, 0f);
        boxRect.sizeDelta = new Vector2(16f, 16f);
        var boxImage = box.GetComponent<Image>();
        boxImage.color = new Color(0.85f, 0.85f, 0.85f, 1f);

        var check = new GameObject("Check", typeof(RectTransform), typeof(Image));
        var checkRect = (RectTransform)check.transform;
        checkRect.SetParent(boxRect, false);
        checkRect.anchorMin = Vector2.zero;
        checkRect.anchorMax = Vector2.one;
        checkRect.offsetMin = new Vector2(3f, 3f);
        checkRect.offsetMax = new Vector2(-3f, -3f);
        var checkImage = check.GetComponent<Image>();
        checkImage.color = new Color(0.1f, 0.65f, 0.2f, 1f);

        var label = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
        var labelRect = (RectTransform)label.transform;
        labelRect.SetParent(rootRect, false);
        labelRect.anchorMin = Vector2.zero;
        labelRect.anchorMax = Vector2.one;
        labelRect.offsetMin = new Vector2(26f, 0f);
        labelRect.offsetMax = new Vector2(-2f, 0f);
        var txt = label.GetComponent<TextMeshProUGUI>();
        if (font != null)
            txt.font = font;
        txt.text = "On";
        txt.fontSize = 14;
        txt.alignment = TextAlignmentOptions.MidlineLeft;
        txt.color = Color.white;
        txt.raycastTarget = false;

        var toggle = root.GetComponent<Toggle>();
        toggle.targetGraphic = boxImage;
        toggle.graphic = checkImage;
        toggle.isOn = false;
        toggle.onValueChanged.AddListener(on =>
        {
            var cam = entry.Tile._camera;
            if (cam != null)
                cam.gameObject.SetActive(on);
        });

        var hover = entry.Rect.gameObject.AddComponent<TileHover>();
        hover.Target = group;

        entry.PowerToggle = toggle;
        entry.PowerRoot = root;
    }

    // Keep each checkbox in sync with the camera's real state (it can also be switched elsewhere).
    private void Update()
    {
        foreach (var e in _entries)
        {
            var cam = e.Tile._camera;
            bool has = cam != null;
            if (e.PowerRoot.activeSelf != has)
                e.PowerRoot.SetActive(has);
            if (has)
                e.PowerToggle.SetIsOnWithoutNotify(cam.gameObject.activeSelf);
        }
    }

    private void Toggle(Entry entry)
    {
        if (_active == entry)
        {
            Restore();
            return;
        }

        if (_active != null)
            Restore();
        Maximize(entry);
    }

    private void Maximize(Entry entry)
    {
        var r = entry.Rect;
        _savedAnchorMin = r.anchorMin;
        _savedAnchorMax = r.anchorMax;
        _savedPivot = r.pivot;
        _savedPos = r.anchoredPosition;
        _savedSize = r.sizeDelta;
        _savedIndex = r.GetSiblingIndex();

        entry.Layout.ignoreLayout = true;
        _backdrop.gameObject.SetActive(true);
        _backdrop.SetAsLastSibling();
        r.SetAsLastSibling();
        entry.ButtonText.text = restoreLabel;
        _active = entry;
        SetMaximized(entry.Tile._camera);
        ApplyMaximizedLayout();
    }

    private void Restore()
    {
        if (_active == null)
            return;

        var entry = _active;
        _active = null;
        SetMaximized(null);

        entry.ButtonText.text = enlargeLabel;
        entry.Layout.ignoreLayout = false;
        var r = entry.Rect;
        r.anchorMin = _savedAnchorMin;
        r.anchorMax = _savedAnchorMax;
        r.pivot = _savedPivot;
        r.anchoredPosition = _savedPos;
        r.sizeDelta = _savedSize;
        r.SetSiblingIndex(_savedIndex);
        _backdrop.gameObject.SetActive(false);
        LayoutRebuilder.ForceRebuildLayoutImmediate(_panel);
    }

    private void LateUpdate()
    {
        if (_active == null)
            return;

        if (!_active.Rect.gameObject.activeInHierarchy)
        {
            Restore();
            return;
        }
        ApplyMaximizedLayout();
    }

    private void ApplyMaximizedLayout()
    {
        float areaW = _panel.rect.width;
        float areaH = ComputeAreaHeight();

        _backdrop.anchorMin = new Vector2(0f, 1f);
        _backdrop.anchorMax = new Vector2(1f, 1f);
        _backdrop.pivot = new Vector2(0.5f, 1f);
        _backdrop.anchoredPosition = Vector2.zero;
        _backdrop.sizeDelta = new Vector2(0f, areaH);

        float aspect = areaW / areaH;
        var cam = _active.Tile._camera;
        var tex = cam != null ? cam.RenderTexture : null;
        if (tex != null && tex.height > 0)
            aspect = (float)tex.width / tex.height;

        float availW = Mathf.Max(1f, areaW - 2f * margin);
        float availH = Mathf.Max(1f, areaH - 2f * margin);
        float w = Mathf.Min(availW, availH * aspect);
        float h = w / aspect;

        var r = _active.Rect;
        r.anchorMin = r.anchorMax = new Vector2(0.5f, 1f);
        r.pivot = new Vector2(0.5f, 0.5f);
        r.anchoredPosition = new Vector2(0f, -areaH * 0.5f);
        r.sizeDelta = new Vector2(w, h);
    }

    // Height from the top of the camera panel to the top of the sensors panel.
    private float ComputeAreaHeight()
    {
        if (_sensorsRect != null)
        {
            var corners = new Vector3[4];
            _sensorsRect.GetWorldCorners(corners);
            float h = _panel.rect.yMax - _panel.InverseTransformPoint(corners[1]).y - margin;
            if (h > 50f)
                return h;
        }
        return fallbackAreaHeight;
    }
}
