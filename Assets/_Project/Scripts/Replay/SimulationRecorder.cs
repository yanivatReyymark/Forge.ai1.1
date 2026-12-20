using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public class SimulationRecorder : MonoBehaviour
{
    public static SimulationRecorder Instance { get; private set; }

    [Header("References")]
    [Tooltip("Root of the patrolling NPCs. Optional - leave empty in scenes that have none.")]
    [SerializeField] private Transform _patrollersRoot;
    
    private Transform _vehicle;
    private Transform _sensorsRoot;

    private RecordingData _recordingData = new();
    private List<Transform> _recordedEntities = new();
    private ISensor[] _sensors;
    private float _recordingStartTime;
    private bool _isRecording;

    public RecordingData RecordingData => _recordingData;
    public IReadOnlyList<Transform> RecordedEntities => _recordedEntities;
    public bool IsRecording => _isRecording;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
    }

    private void Start()
    {
        NetworkManager.Singleton.OnClientConnectedCallback += PreperClientRecording;
    }

    public void PreperClientRecording(ulong clientId)
    {
        if (!NetworkManager.Singleton.ConnectedClients.ContainsKey(clientId) || NetworkManager.Singleton.ConnectedClients[clientId].PlayerObject == null)
            return;

        DiscoverEntities(clientId);
        _sensors = _sensorsRoot.GetComponentsInChildren<ISensor>();

        SimulationMode.Instance.OnModeChanged += OnModeChanged;
        StartRecording();
    }

    private void OnDestroy()
    {
        if (SimulationMode.Instance != null)
            SimulationMode.Instance.OnModeChanged -= OnModeChanged;
    }

    private void DiscoverEntities(ulong clientId)
    {
        _recordedEntities.Clear();

        // Get the owner's player object (truck)
        var playerObject = NetworkManager.Singleton.ConnectedClients[clientId].PlayerObject;

        if (playerObject != null)
        {
            _vehicle = playerObject.transform;
            _recordedEntities.Add(_vehicle);

            _sensorsRoot = _vehicle.GetComponent<TruckNetworkSetup>().sensorsAssignment.sensorRoot;
            _sensors = _sensorsRoot.GetComponentsInChildren<ISensor>();
        }
        else
        {
            Debug.LogWarning("PlayerObject not found!");
        }

        // Optional: a scene may contain no patrollers at all (the Givat Nili environment does
        // not). Recording the vehicle alone is a valid run, so this must not throw.
        if (_patrollersRoot != null)
        {
            var patrollers = _patrollersRoot.GetComponentsInChildren<WaypointPatroller>();
            foreach (var patroller in patrollers)
                _recordedEntities.Add(patroller.transform);
        }
    }

    private void OnModeChanged(Mode mode)
    {
        if (mode == Mode.Play)
            StartRecording();
        else
            StopRecording();
    }

    public void StartRecording()
    {
        _recordingData.Clear();
        _recordingStartTime = Time.time;
        _isRecording = true;
    }

    public void StopRecording()
    {
        _isRecording = false;
    }

    private void FixedUpdate()
    {
        if (!_isRecording)
            return;

        _recordedEntities.RemoveAll(t => t == null);

        CaptureFrame();
    }

    private void CaptureFrame()
    {
        var frame = new RecordedFrame
        {
            Timestamp = Time.time - _recordingStartTime,
            Transforms = CaptureTransforms(),
            Sensors = CaptureSensors()
        };

        _recordingData.Frames.Add(frame);
    }

    private TransformSnapshot[] CaptureTransforms()
    {
        var snapshots = new TransformSnapshot[_recordedEntities.Count];

        for (int i = 0; i < _recordedEntities.Count; i++)
        {
            var entity = _recordedEntities[i];
            snapshots[i] = new TransformSnapshot
            {
                EntityIndex = i,
                Position = entity.position,
                Rotation = entity.rotation
            };
        }

        return snapshots;
    }

    private SensorSnapshot[] CaptureSensors()
    {
        // The sensor root belongs to the networked vehicle, which is despawned before the recorder
        // stops - so on shutdown this ran against a destroyed Transform. Unity's fake-null comparison
        // catches the destroyed object here.
        if (_sensorsRoot == null)
            return System.Array.Empty<SensorSnapshot>();

        _sensors = _sensorsRoot.GetComponentsInChildren<ISensor>();

        var snapshots = new SensorSnapshot[_sensors.Length];

        for (int i = 0; i < _sensors.Length; i++)
        {
            var sensor = _sensors[i];
            snapshots[i] = new SensorSnapshot
            {
                SensorType = sensor.SensorType,
                SensorName = sensor.SensorName,
                DisplayValue = sensor.GetStateDisplay()
            };
        }

        return snapshots;
    }
}
