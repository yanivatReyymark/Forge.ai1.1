using Ezereal;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// A free-flying VOXI (LWIR, VOx imager profile) camera that the operator can steer, alongside
/// the RTS 24 they drive. Press M to switch which one the keyboard and mouse control.
///
/// Lives on the same GameObject as an <see cref="LWIRCamera"/> - the same sensor model as the
/// vehicle's ThermalCam - so its image is produced and shown exactly like the vehicle's
/// (a <see cref="CameraUI"/> tile in the Cameras panel).
///
/// Start pose: <c>_startHeight</c> metres above the top of <c>_startAbove</c> (the bridge deck),
/// looking at the vehicle spawn point, then re-aimed at the RTS 24 the first time it appears
/// (unless the operator has already moved the camera).
///
/// Free-camera controls: WASD / arrows move, Q / E down / up, hold right mouse to look,
/// Shift for speed, scroll wheel changes speed, F aims at the RTS 24.
/// While the free camera is controlled, the vehicle's PlayerInput and its Cinemachine mouse
/// orbit are switched off and its throttle, brake and steering are zeroed, so it rolls to a stop
/// instead of holding the last key that was down.
///
/// The Cameras panel always presents the active camera: in RTS mode the vehicle's VOXI
/// (ThermalCam) tile is enlarged, in free-camera mode this camera's tile.
/// </summary>
[RequireComponent(typeof(LWIRCamera))]
public class FreeVoxiCameraController : MonoBehaviour
{
    public enum ControlTarget { Vehicle, FreeCamera }

    [Header("Start pose")]
    [Tooltip("The camera starts above the top of this renderer's bounds (the bridge deck).")]
    [SerializeField] private Renderer _startAbove;
    [SerializeField] private float _startHeight = 50f;
    [Tooltip("Aim at the RTS 24 when it spawns, unless the camera has already been moved.")]
    [SerializeField] private bool _aimAtVehicleOnSpawn = true;

    [Header("Flight")]
    [SerializeField] private float _moveSpeed = 15f;
    [SerializeField] private float _fastMultiplier = 4f;
    [SerializeField] private float _minSpeed = 1f;
    [SerializeField] private float _maxSpeed = 200f;
    [SerializeField] private float _lookSensitivity = 0.12f;
    [Tooltip("Never closer to the terrain than this (metres).")]
    [SerializeField] private float _minHeightAboveTerrain = 1.5f;

    [Header("UI")]
    [SerializeField] private TextMeshProUGUI _modeLabel;
    [SerializeField] private CameraUI _tile;
    [Tooltip("Keep the camera being controlled enlarged in the Cameras panel: the vehicle's VOXI " +
             "(ThermalCam) tile in RTS mode, this camera's tile in free-camera mode.")]
    [SerializeField] private bool _enlargeTileWhenControlling = true;

    public ControlTarget Current { get; private set; } = ControlTarget.Vehicle;

    private float _yaw, _pitch;
    private bool _movedByOperator;
    private bool _aimedAtVehicle;
    private float _nextVehicleSearch;
    private float _aimUntil;
    private bool _vehicleTileShown;

    private Transform _vehicle;
    private EzerealCarController _car;
    private PlayerInput _vehicleInput;
    private CameraPanelsList _panels;

    private void Start()
    {
        PlaceAtStart();
        UpdateLabel();
        ShowActiveCamera();
    }

    private void PlaceAtStart()
    {
        if (_startAbove != null)
        {
            Bounds b = _startAbove.bounds;
            transform.position = new Vector3(b.center.x, b.max.y + _startHeight, b.center.z);
        }

        var spawn = VehicleSpawnPoint.Find();
        AimAt(spawn != null ? spawn.transform.position : transform.position + Vector3.forward);
    }

    private void AimAt(Vector3 target)
    {
        Vector3 dir = target - transform.position;
        if (dir.sqrMagnitude < 1e-4f) return;
        transform.rotation = Quaternion.LookRotation(dir);
        SyncAnglesFromTransform();
    }

    private void SyncAnglesFromTransform()
    {
        Vector3 e = transform.eulerAngles;
        _yaw = e.y;
        _pitch = e.x > 180f ? e.x - 360f : e.x;
    }

    private void Update()
    {
        FindVehicle();

        // Keep aiming at the RTS 24 for a few seconds after it appears: it is spawned at the
        // prefab's origin and only then moved onto the spawn point and settled on its suspension.
        if (_vehicle != null && _aimAtVehicleOnSpawn && !_movedByOperator)
        {
            if (!_aimedAtVehicle) { _aimedAtVehicle = true; _aimUntil = Time.unscaledTime + 3f; }
            if (Time.unscaledTime < _aimUntil) AimAt(VehicleAimPoint());
        }

        // The vehicle's camera tile only gets its camera once the RTS 24 has spawned and been
        // assigned (TruckNetworkSetup.Assign). Show it the first time it becomes available.
        if (Current == ControlTarget.Vehicle && !_vehicleTileShown)
        {
            var vt = VehicleTile();
            if (vt != null && vt._camera != null) ShowActiveCamera();
        }

        var kb = Keyboard.current;
        if (kb != null && kb.mKey.wasPressedThisFrame && !IsTypingInUI())
            Toggle();

        if (Current != ControlTarget.FreeCamera)
            return;

        // The vehicle can be (re)spawned while the free camera is in control.
        if (_vehicleInput != null && _vehicleInput.inputIsActive)
            SetVehicleControl(false);

        Fly(kb, Mouse.current);
    }

    /// <summary>Switch between driving the RTS 24 and flying the free VOXI camera.</summary>
    public void Toggle()
    {
        SetControl(Current == ControlTarget.Vehicle ? ControlTarget.FreeCamera : ControlTarget.Vehicle);
    }

    public void SetControl(ControlTarget target)
    {
        Current = target;
        bool free = target == ControlTarget.FreeCamera;

        SetVehicleControl(!free);
        if (free)
        {
            SyncAnglesFromTransform();
            // A camera switched off from its tile's checkbox would leave nothing to look at.
            if (!gameObject.activeSelf) gameObject.SetActive(true);
        }
        ShowActiveCamera();
        UpdateLabel();
    }

    // ---------------------------------------------------------------- flight

    private void Fly(Keyboard kb, Mouse mouse)
    {
        float dt = Time.unscaledDeltaTime;   // keeps working while the simulation is paused

        // Something else is using the pointer to aim (the teleport overlay). Flight keys still work;
        // only the look and zoom, which would move the view out from under the cursor, are held.
        if (CameraInputGate.Suppressed) mouse = null;

        if (mouse != null)
        {
            if (mouse.rightButton.isPressed)
            {
                Vector2 d = mouse.delta.ReadValue();
                _yaw += d.x * _lookSensitivity;
                _pitch = Mathf.Clamp(_pitch - d.y * _lookSensitivity, -89f, 89f);
                transform.rotation = Quaternion.Euler(_pitch, _yaw, 0f);
                _movedByOperator = true;
            }

            float scroll = mouse.scroll.ReadValue().y;
            if (scroll != 0f && !IsPointerOverUI())
                _moveSpeed = Mathf.Clamp(_moveSpeed * (scroll > 0f ? 1.15f : 1f / 1.15f), _minSpeed, _maxSpeed);
        }

        if (kb == null) return;

        if (kb.fKey.wasPressedThisFrame && _vehicle != null)
        {
            AimAt(VehicleAimPoint());
            _movedByOperator = true;
        }

        Vector3 local = Vector3.zero;
        if (kb.wKey.isPressed || kb.upArrowKey.isPressed) local.z += 1f;
        if (kb.sKey.isPressed || kb.downArrowKey.isPressed) local.z -= 1f;
        if (kb.dKey.isPressed || kb.rightArrowKey.isPressed) local.x += 1f;
        if (kb.aKey.isPressed || kb.leftArrowKey.isPressed) local.x -= 1f;
        float vertical = 0f;
        if (kb.eKey.isPressed) vertical += 1f;
        if (kb.qKey.isPressed) vertical -= 1f;

        Vector3 move = transform.TransformDirection(local) + Vector3.up * vertical;
        if (move.sqrMagnitude > 0f)
        {
            float speed = _moveSpeed * (kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed ? _fastMultiplier : 1f);
            transform.position += move.normalized * speed * dt;
            _movedByOperator = true;
        }

        KeepAboveTerrain();
    }

    private void KeepAboveTerrain()
    {
        Vector3 p = transform.position;
        foreach (var t in Terrain.activeTerrains)
        {
            Vector3 o = t.transform.position, s = t.terrainData.size;
            if (p.x < o.x || p.x > o.x + s.x || p.z < o.z || p.z > o.z + s.z) continue;
            float minY = t.SampleHeight(p) + o.y + _minHeightAboveTerrain;
            if (p.y < minY) transform.position = new Vector3(p.x, minY, p.z);
            return;
        }
    }

    // ---------------------------------------------------------------- vehicle

    private void FindVehicle()
    {
        if (_vehicle != null || Time.unscaledTime < _nextVehicleSearch) return;
        _nextVehicleSearch = Time.unscaledTime + 0.5f;

        foreach (var setup in FindObjectsByType<TruckNetworkSetup>(FindObjectsSortMode.None))
        {
            if (!setup.IsOwner) continue;
            _vehicle = setup.transform;
            _car = setup.GetComponentInChildren<EzerealCarController>(true);
            _vehicleInput = _car != null ? _car.GetComponent<PlayerInput>() : null;

            // Picked up after the operator already switched to the free camera.
            if (Current == ControlTarget.FreeCamera) SetVehicleControl(false);
            return;
        }
    }

    private Vector3 VehicleAimPoint() => _vehicle.position + Vector3.up * 1.5f;

    private void SetVehicleControl(bool on)
    {
        if (_car != null && !on)
        {
            _car.SetCurrentAccelerationValue(0f);
            _car.SetCurrentBrakeValue(0f);
            _car.SetCurrentHandbrakeValue(0f);
            _car.SetTargetSteerAngle(0f);
        }

        if (_vehicleInput != null)
        {
            if (on && !_vehicleInput.inputIsActive) _vehicleInput.ActivateInput();
            else if (!on && _vehicleInput.inputIsActive) _vehicleInput.DeactivateInput();
        }

        // Cinemachine's mouse orbit around the truck reads the mouse on its own, outside PlayerInput.
        if (_vehicle != null)
            foreach (var b in _vehicle.GetComponentsInChildren<Behaviour>(true))
                if (b != null && b.GetType().Name == "CinemachineInputAxisController")
                    b.enabled = on;
    }

    // ---------------------------------------------------------------- UI

    /// <summary>The vehicle's VOXI camera tile (ThermalCam), filled in when the RTS 24 spawns.</summary>
    private CameraUI VehicleTile()
    {
        if (_panels == null) _panels = FindAnyObjectByType<CameraPanelsList>(FindObjectsInactive.Include);
        return _panels != null ? _panels.ThermalCam : null;
    }

    /// <summary>
    /// Enlarges the tile of the camera being controlled, so the panel always presents the active
    /// camera. Uses the tiles' own Enlarge buttons (CameraPanelMaximizer), so switching from one
    /// enlarged tile to another also restores the first.
    /// </summary>
    private void ShowActiveCamera()
    {
        if (!_enlargeTileWhenControlling) return;

        CameraUI want = Current == ControlTarget.FreeCamera ? _tile : VehicleTile();

        if (want != null && want._camera != null && Current == ControlTarget.Vehicle)
        {
            // A driving node starts with its sensor cameras off; the operator should see this one.
            if (!want._camera.gameObject.activeSelf) want._camera.gameObject.SetActive(true);
            _vehicleTileShown = true;
        }
        if (want != null && want._camera == null) want = null;   // nothing to show yet

        CameraUI enlarged = CurrentlyEnlargedTile();
        if (want == enlarged) return;

        if (want != null) ClickEnlarge(want);          // also restores any other enlarged tile
        else if (enlarged != null) ClickEnlarge(enlarged);   // back to the grid
    }

    private CameraUI CurrentlyEnlargedTile()
    {
        CameraUI anyTile = _tile != null ? _tile : VehicleTile();
        if (anyTile == null || anyTile.transform.parent == null) return null;
        foreach (var t in anyTile.transform.parent.GetComponentsInChildren<CameraUI>(true))
        {
            var le = t.GetComponent<LayoutElement>();
            if (le != null && le.ignoreLayout) return t;
        }
        return null;
    }

    private static void ClickEnlarge(CameraUI tile)
    {
        var button = tile.transform.Find("EnlargeButton")?.GetComponent<Button>();
        if (button != null) button.onClick.Invoke();   // added by CameraPanelMaximizer at runtime
    }

    private void UpdateLabel()
    {
        if (_modeLabel == null) return;
        _modeLabel.text = Current == ControlTarget.Vehicle
            ? "Controlling: <b>RTS 24</b>    <color=#9fd0ff>[M]</color> free VOXI camera"
            : "Controlling: <b>Free VOXI camera</b>    <color=#9fd0ff>[M]</color> RTS 24\n" +
              "<size=80%>WASD move · Q/E down/up · right-drag look · Shift fast · scroll speed · F aim at RTS 24</size>";
    }

    private static bool IsTypingInUI()
    {
        var es = EventSystem.current;
        var sel = es != null ? es.currentSelectedGameObject : null;
        return sel != null && (sel.GetComponent<TMP_InputField>() != null || sel.GetComponent<InputField>() != null);
    }

    private static bool IsPointerOverUI()
    {
        var es = EventSystem.current;
        return es != null && es.IsPointerOverGameObject();
    }
}
