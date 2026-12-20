using UnityEngine;
using Unity.Netcode;
using System.Collections;
using System.Collections.Generic;
using Ezereal;

public class TruckNetworkSetup : NetworkBehaviour
{
    [Header("Fallback spawn")]
    [Tooltip("Used only when the scene contains no VehicleSpawnPoint. Prefer placing one of those: " +
             "these fields are on a prefab shared by every scene, so editing them moves the vehicle " +
             "in all of them at once.")]
    public Vector3 initialPosition;
    public Vector3 initialRotation;

    [Header("References")]
    public GameObject ownerFeatures;

    [System.Serializable]
    public class SensorsAssignment
    {
        public SimulationCamera segmentationCamera;
        public SimulationCamera nirCam;
        public SimulationCamera frontVisCam;
        public SimulationCamera thermalCam;
        public SimulationCamera leftVisCam;
        public SimulationCamera backVisCam;
        public SimulationCamera rightVisCam;
        public GameObject InsSensor;
        public GameObject frontLeftWheelOdometer;
        public GameObject frontRightWheelOdometer;
        public GameObject rearLeftWheelOdometer;
        public GameObject rearRightWheelOdometer;
        public GameObject driveLidar;
        public GameObject reverseLidar;

        public Transform sensorRoot
        {
            get { return InsSensor.transform.parent; }
        }
    }

    public SensorsAssignment sensorsAssignment;

    private bool isViewer = false;

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        if (!IsOwner)
            return;

        Assign(false);

        MoveToSpawn();
    }

    /// <summary>
    /// Puts the vehicle on the scene's spawn point, or on the prefab's own coordinate when the
    /// scene does not define one. See <see cref="VehicleSpawnPoint"/> for why the scene owns this.
    /// </summary>
    private void MoveToSpawn()
    {
        Vector3 target; Quaternion targetRotation;

        if (VehicleSpawnPoint.Resolve(out Vector3 position, out Quaternion rotation, out bool isOverride))
        {
            // A coordinate the operator typed is theirs to choose, so only the "below the surface"
            // half of the correction applies to it - a deliberate start on a bridge or a rooftop
            // stays where they put it. A coordinate that came from the scene gets both bounds.
            target = SettleOnGround(position, clampUpper: !isOverride);
            targetRotation = rotation;
        }
        else
        {
            Debug.LogWarning($"[TruckNetworkSetup] No VehicleSpawnPoint in '{gameObject.scene.name}'; " +
                             $"falling back to the coordinate baked into the {name} prefab. Add one to " +
                             "the scene so the vehicles stop carrying scene-specific positions.");
            target = SettleOnGround(initialPosition, clampUpper: true);
            targetRotation = Quaternion.Euler(initialRotation);
        }

        PlaceAt(target, targetRotation);
        StartCoroutine(HoldSpawn(target, targetRotation));
    }

    /// <summary>
    /// Moves the physics body, not just the transform.
    ///
    /// The vehicle is instantiated at the prefab's own coordinate, (0,0,0) - which on IsfaiaHDRP is
    /// 33 m *under* the ground, because its terrain sits at y = -1000. Writing only the transform
    /// left the Rigidbody's pose at that origin: with interpolation on, the next step wrote the body
    /// back over the transform, and the vehicle fell forever from under the map while the log
    /// showed a perfect spawn. Same sequence as VehicleTeleporter.Place, which had already learned it.
    /// </summary>
    private void PlaceAt(Vector3 position, Quaternion rotation)
    {
        var body = GetComponent<Rigidbody>();
        if (body != null)
        {
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
            body.position = position;
            body.rotation = rotation;
        }
        transform.SetPositionAndRotation(position, rotation);
        Physics.SyncTransforms();
    }

    /// <summary>
    /// Interpolation off across the first frame, then a check that the vehicle is still where it
    /// was put. OnNetworkSpawn runs on several components in an order this one does not control
    /// (NetworkTransform, NetworkRigidbody); if any of them re-applies the instantiation pose after
    /// us, this puts the vehicle back and says so, instead of letting it drop out of the world.
    /// </summary>
    private IEnumerator HoldSpawn(Vector3 position, Quaternion rotation)
    {
        var body = GetComponent<Rigidbody>();
        var interpolation = body != null ? body.interpolation : RigidbodyInterpolation.None;
        if (body != null) body.interpolation = RigidbodyInterpolation.None;

        yield return null;

        if (Vector3.Distance(transform.position, position) > 0.5f)
        {
            Debug.LogWarning($"[TruckNetworkSetup] Vehicle was at {transform.position} one frame after spawning " +
                             $"at {position} - something reset it. Placing it again.");
            PlaceAt(position, rotation);
        }

        yield return null;
        if (body != null) body.interpolation = interpolation;
    }

    private const float MinSpawnClearance = 1.0f;   // enough air to drop onto the suspension
    private const float MaxSpawnClearance = 3.0f;   // above this it is a fall, not a spawn

    /// <summary>
    /// Corrects the spawn height against whatever surface is actually beneath it.
    ///
    /// A spawn coordinate authored in the editor goes out of date the moment the terrain or the road
    /// meshes are re-imported, and an environment re-exported from Realscape arrives at a slightly
    /// different elevation. A point that ends up even slightly below the surface starts the vehicle
    /// *inside* the collider, and the solver's only way out is to shove it - which reads exactly
    /// like the vehicle being stuck in the ground.
    ///
    /// A height that is already sensible is left exactly as authored; only a sunk or a floating
    /// spawn is moved, and only vertically. Nothing hit at all means no correction: better to fall
    /// than to silently teleport somewhere nobody chose.
    ///
    /// The ray must start above the *surface*, not merely above the point. Terrain colliders are
    /// one-sided: a ray that starts underground passes up through nothing and down through nothing.
    /// It used to start 50 m above the point, which assumed a spawn is at most 50 m too low - and
    /// IsfaiaHDRP's terrain sits at y = -1000 with its surface far above the spawn point carried over
    /// from the old Isfiya, so the vehicle started underground, found nothing, and fell forever.
    /// Kilometres of ray cost nothing; a wrong assumption about elevation costs the whole session.
    /// </summary>
    private Vector3 SettleOnGround(Vector3 desired, bool clampUpper)
    {
        const float startAbove = 5000f;
        const float maxDrop = 10000f;

        // RaycastAll rather than Raycast: the vehicle is still sitting at its prefab coordinate at
        // this point, and if that is anywhere near the spawn the ray lands on the truck's own
        // chassis and "settles" the vehicle onto itself.
        var hits = Physics.RaycastAll(desired + Vector3.up * startAbove, Vector3.down,
                                      startAbove + maxDrop, ~0, QueryTriggerInteraction.Ignore);

        bool found = false; float surfaceY = 0f; string surfaceName = null;
        foreach (var hit in hits)
        {
            if (hit.collider.transform.IsChildOf(transform)) continue;
            if (!found || hit.point.y > surfaceY) { surfaceY = hit.point.y; found = true; surfaceName = hit.collider.name; }
        }

        // One line, always: where the spawn came from, what the ray stood the vehicle on, and in
        // which scene. Placement bugs are otherwise invisible until the vehicle is already falling.
        Debug.Log($"[TruckNetworkSetup] spawn {desired} in active scene '{UnityEngine.SceneManagement.SceneManager.GetActiveScene().name}': " +
                  (found ? $"surface y={surfaceY:F2} on '{surfaceName}' ({hits.Length} hits)" : "NO surface under it"));

        if (!found)
        {
            Debug.LogWarning($"[TruckNetworkSetup] Nothing under the spawn point at {desired} in " +
                             $"'{gameObject.scene.name}' - leaving it where it is. The environment " +
                             "may be missing colliders; run Tools > Scene > Prepare Imported Environment.");
            return desired;
        }

        float clearance = desired.y - surfaceY;
        float upper = clampUpper ? MaxSpawnClearance : float.MaxValue;
        if (clearance >= MinSpawnClearance && clearance <= upper) return desired;

        float corrected = surfaceY + Mathf.Clamp(clearance, MinSpawnClearance, upper);
        Debug.Log($"[TruckNetworkSetup] Spawn height corrected: {desired.y:F2} -> {corrected:F2} " +
                  $"(surface at {surfaceY:F2}, was {clearance:F2} m above it).");

        return new Vector3(desired.x, corrected, desired.z);
    }

    /*
    private void SetupSensors()
    {
        Transform truckFeaturesRoot = GameObject.Find("Electric Truck Features").transform;

        List<Transform> truckFeatures = new List<Transform>();
        for (int i = 0; i < truckFeaturesRoot.childCount; i++)
            truckFeatures.Add(truckFeaturesRoot.GetChild(i));

        foreach (Transform feature in truckFeatures)
        {
            feature.SetParent(transform);

            feature.localPosition = Vector3.zero;
            feature.localRotation = Quaternion.identity;
        }
    }
    */

    public void Assign(bool isController = false)
    {
        isViewer = !IsOwner;
        ownerFeatures.SetActive(true);

        // Assign cameras to ui camera panels
        CameraPanelsList cameraPanelsList = GameObject.FindAnyObjectByType<CameraPanelsList>();
        if (cameraPanelsList != null)
        {
            cameraPanelsList.SegmentationCam._camera = sensorsAssignment.segmentationCamera;
            cameraPanelsList.NirCam._camera          = sensorsAssignment.nirCam;
            cameraPanelsList.FrontVisCam._camera     = sensorsAssignment.frontVisCam;
            cameraPanelsList.ThermalCam._camera      = sensorsAssignment.thermalCam;
            cameraPanelsList.LeftVisCam._camera      = sensorsAssignment.leftVisCam;
            cameraPanelsList.BackVisCam._camera      = sensorsAssignment.backVisCam;
            cameraPanelsList.RightVisCam._camera     = sensorsAssignment.rightVisCam;
        }

        // Assign sensor root to sensor text
        SensorsPanelUI sensorsPanel = GameObject.FindAnyObjectByType<SensorsPanelUI>();
        if(sensorsPanel != null)
        {
            sensorsPanel._sensorsRoot = sensorsAssignment.sensorRoot;
        }

        //Assign sensors to chack

        GameObjectTogglerListUI objectTogglerListUI = GameObject.FindAnyObjectByType<GameObjectTogglerListUI>(FindObjectsInactive.Include);
        if(objectTogglerListUI != null)
        {
            objectTogglerListUI.Add( Camera.main.gameObject, true);
            objectTogglerListUI.Add(sensorsAssignment.segmentationCamera.gameObject, StartsActive(sensorsAssignment.segmentationCamera));
            objectTogglerListUI.Add(sensorsAssignment.frontVisCam.gameObject, StartsActive(sensorsAssignment.frontVisCam));
            objectTogglerListUI.Add(sensorsAssignment.backVisCam.gameObject, StartsActive(sensorsAssignment.backVisCam));
            objectTogglerListUI.Add(sensorsAssignment.rightVisCam.gameObject, StartsActive(sensorsAssignment.rightVisCam));
            objectTogglerListUI.Add(sensorsAssignment.leftVisCam.gameObject, StartsActive(sensorsAssignment.leftVisCam));
            objectTogglerListUI.Add(sensorsAssignment.nirCam.gameObject, StartsActive(sensorsAssignment.nirCam));
            objectTogglerListUI.Add(sensorsAssignment.thermalCam.gameObject, StartsActive(sensorsAssignment.thermalCam));
            objectTogglerListUI.Add(sensorsAssignment.InsSensor, !isViewer);
            objectTogglerListUI.Add(sensorsAssignment.frontLeftWheelOdometer, !isViewer);
            objectTogglerListUI.Add(sensorsAssignment.frontRightWheelOdometer, !isViewer);
            objectTogglerListUI.Add(sensorsAssignment.rearLeftWheelOdometer, !isViewer);
            objectTogglerListUI.Add(sensorsAssignment.rearRightWheelOdometer, !isViewer);
            objectTogglerListUI.Add(sensorsAssignment.driveLidar, !isViewer);
            objectTogglerListUI.Add(sensorsAssignment.reverseLidar, !isViewer);
        }

        if (isController)
            GetComponentInChildren<EzerealCarController>(true).isController = true;
    }

    /// <summary>
    /// Whether a sensor camera comes up switched on.
    ///
    /// A viewer client exists to watch the feeds, so it always gets them. A driving node normally
    /// does not: it is already running physics and networking, and seven cameras at 30 FPS is a
    /// cost with nothing to show for it while nobody is looking at the output.
    ///
    /// The exception is recording. The camera GameObjects are active when the prefab is
    /// instantiated, so <see cref="SimulationCamera"/>.OnEnable has already opened a CSV and a
    /// frames folder by the time this runs - switching the camera off here then left the operator
    /// with a full-looking output directory containing a header row and zero frames. So when the
    /// operator has asked for a recording, the cameras that opted into logging stay on and
    /// actually produce it.
    /// </summary>
    private bool StartsActive(SimulationCamera camera)
    {
        if (isViewer)
            return true;

        return SensorLoggingConfig.Enabled && camera != null && camera.LoggingEnabled;
    }
}