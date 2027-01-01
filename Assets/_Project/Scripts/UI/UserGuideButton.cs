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
/// The FOXGLOVE, VELOVIEW and USER GUIDE buttons: top right on the entry screen, along the bottom of
/// the driving view during a run.
///
/// The first two open the sensor viewers already set up for Forge (<see cref="ViewerLauncher"/>). USER
/// GUIDE - or F1 anywhere - opens the PDF guide in the computer's own PDF viewer: the package's copy
/// (one folder above Forge), else the one BuildTool puts next to the exe, else Docs/ in the Editor.
///
/// Built in code and self-installing, like the other overlays, so no scene has to carry it. Follows the
/// C key (hide graphics).
/// </summary>
public class UserGuideButton : MonoBehaviour
{
    public const string FileName = "Forge.ai_User_Guide_he.pdf";

    private const Key OpenKey = Key.F1;
    private const float Height = 44f, Gap = 12f;

    private class Item
    {
        public RectTransform Rect;
        public TextMeshProUGUI Label;
        public string Caption;
        public float MessageUntil;

        /// <summary>Shows a message for a few seconds; null puts the caption back.</summary>
        public void Say(string message)
        {
            Label.text = message == null ? Caption : $"<color=#FFB454>{message}</color>";
            MessageUntil = message == null ? 0f : Time.unscaledTime + 4f;
        }
    }

    private Canvas _canvas;
    private MainCanvas _hud;
    private Item[] _items;             // left to right
    private Item _foxglove, _veloView, _guide;
    private Coroutine _opening;
    private bool _driving;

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

        _foxglove = Create("FOXGLOVE", 180f, () =>
        {
            if (_opening != null) StopCoroutine(_opening);
            _opening = StartCoroutine(ViewerLauncher.OpenFoxglove(_driving, _foxglove.Say));
        });
        _veloView = Create("VELOVIEW", 180f, () => _veloView.Say(ViewerLauncher.OpenVeloView() ?? "OPENING..."));
        _guide = Create("USER GUIDE  <color=#8FB8D8>F1</color>", 210f, OpenGuide);
        _items = new[] { _foxglove, _veloView, _guide };
        Place(false);
    }

    private Item Create(string caption, float width, Action onClick)
    {
        var box = new GameObject("Button", typeof(RectTransform), typeof(Image), typeof(Outline), typeof(Button));
        var item = new Item { Rect = (RectTransform)box.transform, Caption = caption };
        item.Rect.SetParent(transform, false);
        item.Rect.sizeDelta = new Vector2(width, Height);
        box.GetComponent<Image>().color = new Color(0.04f, 0.13f, 0.21f, 0.88f);
        box.GetComponent<Outline>().effectColor = new Color(0.18f, 0.55f, 0.82f, 0.9f);

        var button = box.GetComponent<Button>();
        // Not reachable with the keyboard: a selected button is pressed by Space, the handbrake.
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        button.onClick.AddListener(() =>
        {
            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
            onClick();
        });

        var text = new GameObject("Label", typeof(RectTransform));
        var rect = (RectTransform)text.transform;
        rect.SetParent(item.Rect, false);
        rect.anchorMin = Vector2.zero; rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(8f, 2f); rect.offsetMax = new Vector2(-8f, -2f);
        item.Label = text.AddComponent<TextMeshProUGUI>();
        item.Label.alignment = TextAlignmentOptions.Center;
        item.Label.enableAutoSizing = true;
        item.Label.fontSizeMin = 10f; item.Label.fontSizeMax = 20f;
        item.Label.textWrappingMode = TextWrappingModes.NoWrap;
        item.Label.color = new Color(0.88f, 0.95f, 1f);
        item.Label.raycastTarget = false;
        item.Label.text = caption;
        return item;
    }

    private void Update()
    {
        var keyboard = Keyboard.current;
        if (keyboard != null && keyboard[OpenKey].wasPressedThisFrame) OpenGuide();

        var network = NetworkManager.Singleton;
        bool driving = network != null && (network.IsServer || network.IsClient);
        if (driving != _driving) Place(driving);
        // C hides the HUD (ActiveDisactiveGraphics); the buttons go with it.
        if (_hud == null) _hud = FindFirstObjectByType<MainCanvas>();
        _canvas.enabled = !driving || _hud == null || _hud.gameObject.activeInHierarchy;

        foreach (var item in _items)
            if (item.MessageUntil > 0f && Time.unscaledTime > item.MessageUntil) item.Say(null);
    }

    private void Place(bool driving)
    {
        _driving = driving;
        // Entry screen: top right, clear of the artwork's title. Driving: right of START REPLAY - the
        // top right is camera tiles then, and the top left belongs to the driver label.
        float total = -Gap;
        foreach (var item in _items) total += item.Rect.sizeDelta.x + Gap;
        float x = driving ? 222f : -32f - total;
        foreach (var item in _items)
        {
            item.Rect.anchorMin = item.Rect.anchorMax = driving ? Vector2.zero : Vector2.one;
            item.Rect.pivot = new Vector2(0f, driving ? 0f : 1f);
            item.Rect.anchoredPosition = new Vector2(x, driving ? 24f : -28f);
            x += item.Rect.sizeDelta.x + Gap;
        }
    }

    /// <summary>Opens the guide in the default PDF viewer.</summary>
    private void OpenGuide()
    {
        string path = FindGuide();
        if (path == null)
        {
            UnityEngine.Debug.LogWarning($"[UserGuideButton] {FileName} not found next to the application.");
            _guide.Say("GUIDE FILE NOT FOUND");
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
            _guide.Say("NO PDF VIEWER");
        }
    }

    private static string FindGuide()
    {
        string app = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        string[] places = { Path.Combine(app, "..", FileName), Path.Combine(app, FileName), Path.Combine(app, "Docs", FileName) };
        foreach (string place in places)
            if (File.Exists(place)) return Path.GetFullPath(place);
        return null;
    }
}
