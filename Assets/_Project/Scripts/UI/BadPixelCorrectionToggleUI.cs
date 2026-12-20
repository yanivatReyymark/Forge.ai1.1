using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// "Bad-pixel correction" checkbox on an LWIR camera tile in the Cameras panel.
///
/// Ticked: the tile shows the image as the camera outputs it, with the sensor's stuck pixels
/// replaced by their neighbours (<see cref="LWIRCamera.CorrectBadPixels"/>). Unticked: the raw
/// image, stuck pixels included. Logged RAW data is never corrected either way.
///
/// Follows whatever camera the tile shows, so it also works for the vehicle's ThermalCam, which is
/// only assigned to the tile once the RTS 24 spawns. Styled like the tile's "On" checkbox
/// (CameraPanelMaximizer), placed just below it.
/// </summary>
[RequireComponent(typeof(CameraUI))]
public class BadPixelCorrectionToggleUI : MonoBehaviour
{
    [SerializeField] private bool _correctByDefault = true;
    [SerializeField] private string _label = "Bad-pixel correction";

    private CameraUI _tile;
    private GameObject _root;
    private Toggle _toggle;

    private void Start()
    {
        _tile = GetComponent<CameraUI>();
        Build();
    }

    private void Update()
    {
        if (_toggle == null) return;

        var cam = _tile._camera as LWIRCamera;
        bool has = cam != null;
        if (_root.activeSelf != has) _root.SetActive(has);

        // Pushed every frame so a camera assigned later (or recreated) picks up the tile's choice.
        if (has && cam.CorrectBadPixels != _toggle.isOn)
            cam.CorrectBadPixels = _toggle.isOn;
    }

    private void Build()
    {
        TMP_FontAsset font = null;
        var existing = GetComponentInChildren<TextMeshProUGUI>(true);
        if (existing != null) font = existing.font;

        _root = new GameObject("BadPixelToggle", typeof(RectTransform), typeof(Image), typeof(Toggle));
        var rootRect = (RectTransform)_root.transform;
        rootRect.SetParent(transform, false);
        rootRect.anchorMin = rootRect.anchorMax = rootRect.pivot = new Vector2(0f, 1f);
        rootRect.anchoredPosition = new Vector2(4f, -34f);   // below the "On" checkbox
        rootRect.sizeDelta = new Vector2(186f, 26f);
        _root.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.6f);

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
        labelRect.offsetMax = new Vector2(-4f, 0f);
        var txt = label.GetComponent<TextMeshProUGUI>();
        if (font != null) txt.font = font;
        txt.text = _label;
        txt.fontSize = 14;
        txt.alignment = TextAlignmentOptions.MidlineLeft;
        txt.color = Color.white;
        txt.raycastTarget = false;

        _toggle = _root.GetComponent<Toggle>();
        _toggle.targetGraphic = boxImage;
        _toggle.graphic = checkImage;
        _toggle.isOn = _correctByDefault;

        // Above the image and temperature tags; the tile's caption and buttons stay on top.
        _root.transform.SetSiblingIndex(1);
        _root.SetActive(_tile._camera != null);
    }
}
