using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// Press T while driving, click anywhere in the view, and the vehicle is there.
///
/// Builds its own canvas in code and installs itself through RuntimeInitializeOnLoadMethod, rather
/// than being a prefab dropped into a scene. That is the same reasoning as SensorCustomPassSetup
/// and EnvironmentPreparer's rig copy: the entry screen and HUD exist once *per environment scene*,
/// so anything authored by hand has to be re-authored in every scene and re-done again for every
/// environment the photogrammetry pipeline produces. Self-installing means a new environment gets
/// this for free and there is no tool to remember to run.
///
/// The overlay only appears while placement mode is on, so it costs nothing on screen while
/// driving and never reaches the sensor cameras - it is a separate overlay canvas, not part of the
/// rendered scene.
/// </summary>
public class TeleportOverlay : MonoBehaviour
{
    // T is free. The brackets are used for turning because Q, E and the arrow keys are all already
    // bound in 'Ezereal Car Controller.inputactions' - reusing one would fire the driving action at
    // the same time as the turn.
    private const Key ToggleKey = Key.T;
    private const Key RotateLeftKey = Key.LeftBracket;
    private const Key RotateRightKey = Key.RightBracket;
    private const float RotateStep = 15f;
    private const float MaxPickDistance = 5000f;

    private VehicleTeleporter _teleporter;
    private GameObject _panel;
    private TMP_Text _text;
    private bool _placing;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (FindFirstObjectByType<TeleportOverlay>(FindObjectsInactive.Include) != null) return;

        var host = new GameObject("TeleportOverlay");
        host.AddComponent<TeleportOverlay>();
        DontDestroyOnLoad(host);
    }

    private void Awake()
    {
        _teleporter = gameObject.AddComponent<VehicleTeleporter>();
        BuildPanel();

        // Hidden directly, not through SetPlacing: that early-returns when the state already
        // matches, and _placing starts false - so the panel would have stayed up from frame one.
        _panel.SetActive(false);
    }

    private void OnDisable()
    {
        // Never leave the camera frozen because this object went away mid-placement.
        CameraInputGate.ReleaseAll();
        _placing = false;
    }

    private void Update()
    {
        var keyboard = Keyboard.current;
        if (keyboard == null) return;

        if (keyboard[ToggleKey].wasPressedThisFrame) SetPlacing(!_placing);

        // Turning needs no pointer, so it stays available outside placement mode - and it has to,
        // because placing ends the moment a destination is picked.
        if (keyboard[RotateLeftKey].wasPressedThisFrame) Rotate(-RotateStep);
        if (keyboard[RotateRightKey].wasPressedThisFrame) Rotate(RotateStep);

        if (!_placing) return;

        if (keyboard.escapeKey.wasPressedThisFrame) { SetPlacing(false); return; }

        var mouse = Mouse.current;
        if (mouse == null || !mouse.leftButton.wasPressedThisFrame) return;

        // A click that landed on the HUD is a click on the HUD, not a destination behind it.
        if (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject()) return;

        PickAndTeleport(mouse.position.ReadValue());
    }

    private void PickAndTeleport(Vector2 screenPosition)
    {
        var camera = Camera.main;
        if (camera == null) { Show("No main camera to aim with."); return; }

        var vehicle = VehicleTeleporter.FindDrivenVehicle();

        // RaycastAll, not Raycast: the camera sits on the vehicle, so a ray cast forward from it
        // hits the vehicle's own bonnet and mirrors before it ever reaches the ground.
        var hits = Physics.RaycastAll(camera.ScreenPointToRay(screenPosition),
                                      MaxPickDistance, ~0, QueryTriggerInteraction.Ignore);

        var chosen = hits
            .Where(h => vehicle == null || !h.collider.transform.IsChildOf(vehicle.transform))
            .OrderBy(h => h.distance)
            .ToArray();

        if (chosen.Length == 0) { Show("Nothing under the cursor - aim at the ground."); return; }

        if (_teleporter.Teleport(chosen[0], out string message))
        {
            // Placement ends here, which is what hands the mouse back to the camera. Picking again
            // is another T - deliberately, so the pointer is never quietly held after the operator
            // has got what they asked for.
            SetPlacing(false);
            Toast(message + "\n[ and ] to turn.  T to move again.");
            return;
        }

        Show(message);
    }

    private void Rotate(float degrees)
    {
        var vehicle = VehicleTeleporter.FindDrivenVehicle();
        if (vehicle == null) { Show("No vehicle to turn - launch a session first."); return; }

        var body = vehicle.GetComponent<Rigidbody>();
        var rotation = vehicle.transform.rotation * Quaternion.Euler(0f, degrees, 0f);

        if (body != null)
        {
            body.angularVelocity = Vector3.zero;
            body.rotation = rotation;
        }

        vehicle.transform.rotation = rotation;
        Physics.SyncTransforms();

        if (_placing) Show($"Heading {vehicle.transform.eulerAngles.y:F0}°.\nClick to move, T or Esc to finish.");
        else Toast($"Heading {vehicle.transform.eulerAngles.y:F0}°.");
    }

    private void SetPlacing(bool placing)
    {
        if (placing == _placing) return;

        _placing = placing;
        _panel.SetActive(placing);

        // The gate is what stops the orbit camera turning under the cursor while the operator is
        // trying to aim at a point. Acquired and released strictly in pairs.
        if (placing) CameraInputGate.Acquire();
        else CameraInputGate.Release();

        if (!placing) return;

        StopToast();
        Show(VehicleTeleporter.FindDrivenVehicle() == null
            ? "No vehicle yet - launch a session first.\nT or Esc to close."
            : "Camera held. Click a point in the view to move the vehicle there.\nT or Esc to cancel.");
    }

    private void Show(string message)
    {
        if (_text != null) _text.text = message;
    }

    // ---------------------------------------------------------------------------------------
    // Transient message
    // ---------------------------------------------------------------------------------------

    private const float ToastSeconds = 2.5f;
    private Coroutine _toast;

    /// <summary>
    /// Shows the panel briefly while placement mode is off, so the result of a teleport or a turn
    /// is readable without the panel - and the pointer - being held open for it.
    /// </summary>
    private void Toast(string message)
    {
        StopToast();
        Show(message);
        _panel.SetActive(true);
        _toast = StartCoroutine(HideAfterDelay());
    }

    private void StopToast()
    {
        if (_toast == null) return;
        StopCoroutine(_toast);
        _toast = null;
    }

    private System.Collections.IEnumerator HideAfterDelay()
    {
        // Unscaled: the simulation can be paused while the operator is repositioning.
        yield return new WaitForSecondsRealtime(ToastSeconds);
        _toast = null;
        if (!_placing) _panel.SetActive(false);
    }

    // ---------------------------------------------------------------------------------------
    // Panel, built in code
    // ---------------------------------------------------------------------------------------

    private void BuildPanel()
    {
        var canvasObject = new GameObject("Teleport Canvas");
        canvasObject.transform.SetParent(transform, false);

        var canvas = canvasObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 1000;   // above the HUD, which is what a modal prompt should be

        var scaler = canvasObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;   // whole panel stays on screen in a small window

        canvasObject.AddComponent<GraphicRaycaster>();

        _panel = new GameObject("Panel");
        _panel.transform.SetParent(canvasObject.transform, false);

        var background = _panel.AddComponent<Image>();
        background.color = new Color(0f, 0f, 0f, 0.78f);
        background.raycastTarget = false;   // the panel must never swallow a destination click

        var rect = _panel.GetComponent<RectTransform>();
        rect.anchorMin = new Vector2(0.5f, 0f);
        rect.anchorMax = new Vector2(0.5f, 0f);
        rect.pivot = new Vector2(0.5f, 0f);
        rect.anchoredPosition = new Vector2(0f, 48f);
        rect.sizeDelta = new Vector2(760f, 96f);

        var textObject = new GameObject("Text");
        textObject.transform.SetParent(_panel.transform, false);

        _text = textObject.AddComponent<TextMeshProUGUI>();
        _text.fontSize = 24f;
        _text.alignment = TextAlignmentOptions.Center;
        _text.color = Color.white;
        _text.raycastTarget = false;

        var textRect = _text.GetComponent<RectTransform>();
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = new Vector2(16f, 8f);
        textRect.offsetMax = new Vector2(-16f, -8f);
    }
}
