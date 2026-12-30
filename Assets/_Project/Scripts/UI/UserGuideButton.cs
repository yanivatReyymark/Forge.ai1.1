using System;
using System.Diagnostics;
using System.IO;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// "USER GUIDE" button that opens the PDF user guide in the computer's own PDF viewer. Top right on
/// the entry screen, bottom of the driving view during a run; F1 does the same anywhere.
///
/// The PDF is the package's own copy (one folder above Forge), else the one BuildTool puts next to
/// the exe, else Docs/ in the Editor. Built in code and self-installing, like the other overlays, so
/// no scene has to carry it. Follows the C key (hide graphics).
/// </summary>
public class UserGuideButton : MonoBehaviour
{
    public const string FileName = "Forge.ai_User_Guide_he.pdf";

    private const Key OpenKey = Key.F1;
    private const string Caption = "USER GUIDE  <color=#8FB8D8>F1</color>";

    private Canvas _canvas;
    private RectTransform _button;
    private TextMeshProUGUI _label;
    private bool _driving = true;      // forces the first layout
    private float _messageUntil;
    private MainCanvas _hud;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (FindFirstObjectByType<UserGuideButton>(FindObjectsInactive.Include) != null) return;
        var host = new GameObject("UserGuideButton");
        DontDestroyOnLoad(host);
        host.AddComponent<UserGuideButton>();
    }

    private void Start()
    {
        _canvas = gameObject.AddComponent<Canvas>();
        _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        _canvas.sortingOrder = 50;
        var scaler = gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
        gameObject.AddComponent<GraphicRaycaster>();

        var box = new GameObject("Button", typeof(RectTransform), typeof(Image), typeof(Outline), typeof(Button));
        _button = (RectTransform)box.transform;
        _button.SetParent(transform, false);
        _button.sizeDelta = new Vector2(210f, 44f);
        box.GetComponent<Image>().color = new Color(0.04f, 0.13f, 0.21f, 0.88f);
        box.GetComponent<Outline>().effectColor = new Color(0.18f, 0.55f, 0.82f, 0.9f);

        var button = box.GetComponent<Button>();
        // Not reachable with the keyboard: a selected button is pressed by Space, the handbrake.
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        button.onClick.AddListener(() =>
        {
            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
            Open();
        });

        var text = new GameObject("Label", typeof(RectTransform));
        var rect = (RectTransform)text.transform;
        rect.SetParent(_button, false);
        rect.anchorMin = Vector2.zero; rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(8f, 2f); rect.offsetMax = new Vector2(-8f, -2f);
        _label = text.AddComponent<TextMeshProUGUI>();
        _label.alignment = TextAlignmentOptions.Center;
        _label.enableAutoSizing = true;
        _label.fontSizeMin = 10f; _label.fontSizeMax = 20f;
        _label.textWrappingMode = TextWrappingModes.NoWrap;
        _label.color = new Color(0.88f, 0.95f, 1f);
        _label.raycastTarget = false;
        _label.text = Caption;
        Place(false);
    }

    private void Update()
    {
        var keyboard = Keyboard.current;
        if (keyboard != null && keyboard[OpenKey].wasPressedThisFrame) Open();

        var network = NetworkManager.Singleton;
        bool driving = network != null && (network.IsServer || network.IsClient);
        if (driving != _driving) Place(driving);
        // C hides the HUD (ActiveDisactiveGraphics); the button goes with it.
        if (_hud == null) _hud = FindFirstObjectByType<MainCanvas>();
        _canvas.enabled = !driving || _hud == null || _hud.gameObject.activeInHierarchy;

        if (_messageUntil > 0f && Time.unscaledTime > _messageUntil)
        {
            _messageUntil = 0f;
            _label.text = Caption;
        }
    }

    private void Place(bool driving)
    {
        _driving = driving;
        // Entry screen: top right, clear of the artwork's title. Driving: beside START REPLAY - the
        // top right is camera tiles then, and the top left belongs to the driver label.
        Vector2 corner = driving ? Vector2.zero : Vector2.one;
        _button.anchorMin = _button.anchorMax = _button.pivot = corner;
        _button.anchoredPosition = driving ? new Vector2(260f, 24f) : new Vector2(-32f, -28f);
    }

    /// <summary>Opens the guide in the default PDF viewer.</summary>
    public void Open()
    {
        string path = Find();
        if (path == null)
        {
            UnityEngine.Debug.LogWarning($"[UserGuideButton] {FileName} not found next to the application.");
            Say("GUIDE FILE NOT FOUND");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            UnityEngine.Debug.Log($"[UserGuideButton] Opened {path}");
        }
        catch (Exception e)
        {
            UnityEngine.Debug.LogWarning($"[UserGuideButton] Could not open {path}: {e.Message}");
            Say("NO PDF VIEWER");
        }
    }

    private void Say(string message)
    {
        _label.text = $"<color=#FFB454>{message}</color>";
        _messageUntil = Time.unscaledTime + 4f;
    }

    private static string Find()
    {
        string app = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        string[] places = { Path.Combine(app, "..", FileName), Path.Combine(app, FileName), Path.Combine(app, "Docs", FileName) };
        foreach (string place in places)
            if (File.Exists(place)) return Path.GetFullPath(place);
        return null;
    }
}
