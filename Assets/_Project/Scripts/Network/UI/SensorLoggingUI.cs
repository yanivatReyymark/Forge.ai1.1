using UnityEngine;
using UnityEngine.UI;
using TMPro;

/// <summary>
/// Recording controls on the entry screen: whether sensor data is written to SensorsOutput, and
/// how often. Reads and writes <see cref="SensorLoggingConfig"/>, which the cameras and the INS
/// sensor consult before touching the disk.
///
/// The controls are built in code rather than authored in the scene so this works by dropping the
/// component on the connection panel - nothing to wire by hand, and it cannot silently do nothing
/// because a reference was left empty. Assign <see cref="panel"/> (or put this on the panel) and
/// it lays itself out at the bottom of it.
/// </summary>
public class SensorLoggingUI : MonoBehaviour
{
    [Tooltip("Where to put the controls. Defaults to this GameObject.")]
    [SerializeField] private RectTransform panel;

    [Tooltip("Vertical offset from the bottom of the panel, in pixels.")]
    [SerializeField] private float bottomMargin = 24f;

    private Toggle _enabledToggle;
    private TMP_Dropdown _rateDropdown;
    private TMP_Text _hint;

    private void Awake()
    {
        var host = panel != null ? panel : GetComponent<RectTransform>();
        if (host == null)
        {
            Debug.LogError("[SensorLoggingUI] No RectTransform to attach to.");
            return;
        }

        var row = NewRect("SensorLoggingRow", host);
        row.anchorMin = new Vector2(0f, 0f);
        row.anchorMax = new Vector2(1f, 0f);
        row.pivot = new Vector2(0.5f, 0f);
        row.anchoredPosition = new Vector2(0f, bottomMargin);
        row.sizeDelta = new Vector2(-40f, 64f);

        _enabledToggle = BuildToggle(row, "Record sensor data");
        _rateDropdown = BuildDropdown(row);
        _hint = BuildHint(row);

        _enabledToggle.isOn = SensorLoggingConfig.Enabled;
        _rateDropdown.value = ClosestRateIndex(SensorLoggingConfig.RateHz);
        _rateDropdown.RefreshShownValue();

        _enabledToggle.onValueChanged.AddListener(OnEnabledChanged);
        _rateDropdown.onValueChanged.AddListener(OnRateChanged);

        Refresh();
    }

    private void OnDestroy()
    {
        if (_enabledToggle != null) _enabledToggle.onValueChanged.RemoveListener(OnEnabledChanged);
        if (_rateDropdown != null) _rateDropdown.onValueChanged.RemoveListener(OnRateChanged);
    }

    private void OnEnabledChanged(bool on)
    {
        SensorLoggingConfig.Enabled = on;
        Refresh();
    }

    private void OnRateChanged(int index)
    {
        var rates = SensorLoggingConfig.SelectableRatesHz;
        SensorLoggingConfig.RateHz = rates[Mathf.Clamp(index, 0, rates.Length - 1)];
        Refresh();
    }

    private void Refresh()
    {
        bool on = SensorLoggingConfig.Enabled;
        _rateDropdown.interactable = on;

        _hint.text = !on
            ? "Recording off - nothing is written to SensorsOutput."
            : SensorLoggingConfig.RateHz <= 0f
                ? "Every frame from every sensor is written. This fills storage quickly."
                : $"About {SensorLoggingConfig.RateHz:0.##} samples per second per sensor.";
    }

    private static int ClosestRateIndex(float hz)
    {
        var rates = SensorLoggingConfig.SelectableRatesHz;
        int best = 0;
        float bestDiff = float.MaxValue;
        for (int i = 0; i < rates.Length; i++)
        {
            float d = Mathf.Abs(rates[i] - hz);
            if (d < bestDiff) { bestDiff = d; best = i; }
        }
        return best;
    }

    // ---------- construction helpers ----------

    private static RectTransform NewRect(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        return (RectTransform)go.transform;
    }

    private Toggle BuildToggle(RectTransform row, string label)
    {
        var t = NewRect("RecordToggle", row);
        t.anchorMin = new Vector2(0f, 1f);
        t.anchorMax = new Vector2(0f, 1f);
        t.pivot = new Vector2(0f, 1f);
        t.anchoredPosition = Vector2.zero;
        t.sizeDelta = new Vector2(240f, 28f);

        var toggle = t.gameObject.AddComponent<Toggle>();

        var box = NewRect("Box", t);
        box.anchorMin = new Vector2(0f, 0.5f);
        box.anchorMax = new Vector2(0f, 0.5f);
        box.pivot = new Vector2(0f, 0.5f);
        box.anchoredPosition = Vector2.zero;
        box.sizeDelta = new Vector2(22f, 22f);
        var bg = box.gameObject.AddComponent<Image>();
        bg.color = new Color(1f, 1f, 1f, 0.25f);
        toggle.targetGraphic = bg;

        var tick = NewRect("Tick", box);
        tick.anchorMin = Vector2.zero; tick.anchorMax = Vector2.one;
        tick.offsetMin = new Vector2(4f, 4f); tick.offsetMax = new Vector2(-4f, -4f);
        var tickImg = tick.gameObject.AddComponent<Image>();
        tickImg.color = new Color(0.30f, 0.85f, 0.45f, 1f);
        toggle.graphic = tickImg;

        var text = NewRect("Label", t);
        text.anchorMin = new Vector2(0f, 0f); text.anchorMax = new Vector2(1f, 1f);
        text.offsetMin = new Vector2(30f, 0f); text.offsetMax = Vector2.zero;
        var tmp = text.gameObject.AddComponent<TextMeshProUGUI>();
        tmp.text = label;
        tmp.fontSize = 18f;
        tmp.alignment = TextAlignmentOptions.MidlineLeft;

        return toggle;
    }

    private TMP_Dropdown BuildDropdown(RectTransform row)
    {
        var d = NewRect("RateDropdown", row);
        d.anchorMin = new Vector2(0f, 1f);
        d.anchorMax = new Vector2(0f, 1f);
        d.pivot = new Vector2(0f, 1f);
        d.anchoredPosition = new Vector2(250f, 0f);
        d.sizeDelta = new Vector2(190f, 28f);

        var img = d.gameObject.AddComponent<Image>();
        img.color = new Color(1f, 1f, 1f, 0.18f);

        var dropdown = d.gameObject.AddComponent<TMP_Dropdown>();
        dropdown.targetGraphic = img;

        var labelRect = NewRect("Label", d);
        labelRect.anchorMin = Vector2.zero; labelRect.anchorMax = Vector2.one;
        labelRect.offsetMin = new Vector2(10f, 0f); labelRect.offsetMax = new Vector2(-24f, 0f);
        var labelTmp = labelRect.gameObject.AddComponent<TextMeshProUGUI>();
        labelTmp.fontSize = 16f;
        labelTmp.alignment = TextAlignmentOptions.MidlineLeft;
        dropdown.captionText = labelTmp;

        // Template - TMP_Dropdown needs one to open a list at runtime.
        var template = NewRect("Template", d);
        template.anchorMin = new Vector2(0f, 0f);
        template.anchorMax = new Vector2(1f, 0f);
        template.pivot = new Vector2(0.5f, 1f);
        template.anchoredPosition = Vector2.zero;
        template.sizeDelta = new Vector2(0f, 150f);
        template.gameObject.AddComponent<Image>().color = new Color(0.06f, 0.08f, 0.14f, 0.97f);
        var scroll = template.gameObject.AddComponent<ScrollRect>();

        var viewport = NewRect("Viewport", template);
        viewport.anchorMin = Vector2.zero; viewport.anchorMax = Vector2.one;
        viewport.offsetMin = Vector2.zero; viewport.offsetMax = Vector2.zero;
        viewport.gameObject.AddComponent<Image>().color = new Color(1f, 1f, 1f, 0.01f);
        viewport.gameObject.AddComponent<Mask>().showMaskGraphic = false;

        var content = NewRect("Content", viewport);
        content.anchorMin = new Vector2(0f, 1f); content.anchorMax = new Vector2(1f, 1f);
        content.pivot = new Vector2(0.5f, 1f);
        content.sizeDelta = new Vector2(0f, 28f);

        var item = NewRect("Item", content);
        item.anchorMin = new Vector2(0f, 0.5f); item.anchorMax = new Vector2(1f, 0.5f);
        item.sizeDelta = new Vector2(0f, 26f);
        var itemToggle = item.gameObject.AddComponent<Toggle>();
        var itemBg = item.gameObject.AddComponent<Image>();
        itemBg.color = new Color(1f, 1f, 1f, 0.08f);
        itemToggle.targetGraphic = itemBg;

        var itemLabelRect = NewRect("Item Label", item);
        itemLabelRect.anchorMin = Vector2.zero; itemLabelRect.anchorMax = Vector2.one;
        itemLabelRect.offsetMin = new Vector2(10f, 0f); itemLabelRect.offsetMax = Vector2.zero;
        var itemLabel = itemLabelRect.gameObject.AddComponent<TextMeshProUGUI>();
        itemLabel.fontSize = 16f;
        itemLabel.alignment = TextAlignmentOptions.MidlineLeft;

        scroll.content = content;
        scroll.viewport = viewport;
        scroll.horizontal = false;

        dropdown.template = template;
        dropdown.itemText = itemLabel;
        template.gameObject.SetActive(false);

        dropdown.ClearOptions();
        var options = new System.Collections.Generic.List<string>();
        foreach (float hz in SensorLoggingConfig.SelectableRatesHz)
            options.Add(SensorLoggingConfig.DescribeRate(hz));
        dropdown.AddOptions(options);

        return dropdown;
    }

    private TMP_Text BuildHint(RectTransform row)
    {
        var h = NewRect("Hint", row);
        h.anchorMin = new Vector2(0f, 0f);
        h.anchorMax = new Vector2(1f, 0f);
        h.pivot = new Vector2(0f, 0f);
        h.anchoredPosition = Vector2.zero;
        h.sizeDelta = new Vector2(0f, 24f);

        var tmp = h.gameObject.AddComponent<TextMeshProUGUI>();
        tmp.fontSize = 14f;
        tmp.alignment = TextAlignmentOptions.MidlineLeft;
        tmp.color = new Color(1f, 1f, 1f, 0.7f);
        return tmp;
    }
}
