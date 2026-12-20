using UnityEngine;
using Ezereal;

public class ReplayModeController : MonoBehaviour
{
    [Header("References")]
    [Tooltip("Root of the patrolling NPCs. Optional: a scene with no patrollers (for example an " +
             "environment imported on its own) simply leaves this empty.")]
    [SerializeField] private Transform _patrollersRoot;

    private WaypointPatroller[] _patrollers;

    private bool _wasCarControllerEnabled;
    private bool _wasRigidbodyKinematic;
    private bool[] _wasPatrollerEnabled;

    private void Start()
    {
        // A scene may legitimately contain no patrollers - the Givat Nili environment has none.
        // Treating that as an empty set keeps replay working instead of throwing on Start and
        // taking the whole run down with it.
        _patrollers = _patrollersRoot != null
            ? _patrollersRoot.GetComponentsInChildren<WaypointPatroller>()
            : new WaypointPatroller[0];

        _wasPatrollerEnabled = new bool[_patrollers.Length];

        SimulationMode.Instance.OnModeChanged += OnModeChanged;
    }

    private void OnDestroy()
    {
        if (SimulationMode.Instance != null)
            SimulationMode.Instance.OnModeChanged -= OnModeChanged;
    }

    private void OnModeChanged(Mode mode)
    {
        if (mode == Mode.Replay)
            EnterReplayMode();
        else
            ExitReplayMode();
    }


    private void EnterReplayMode()
    {
        EzerealCarController _carController = GameObject.FindAnyObjectByType<EzerealCarController>();
        Rigidbody _vehicleRigidbody = _carController.vehicleRB;

        _wasCarControllerEnabled = _carController.enabled;
        _carController.enabled = false;

        _wasRigidbodyKinematic = _vehicleRigidbody.isKinematic;
        _vehicleRigidbody.isKinematic = true;

        for (int i = 0; i < _patrollers.Length; i++)
        {
            _wasPatrollerEnabled[i] = _patrollers[i].enabled;
            _patrollers[i].enabled = false;
        }
    }

    private void ExitReplayMode()
    {
        EzerealCarController _carController = GameObject.FindAnyObjectByType<EzerealCarController>();
        Rigidbody _vehicleRigidbody = _carController.vehicleRB;

        _carController.enabled = _wasCarControllerEnabled;
        _vehicleRigidbody.isKinematic = _wasRigidbodyKinematic;

        for (int i = 0; i < _patrollers.Length; i++)
            _patrollers[i].enabled = _wasPatrollerEnabled[i];
    }
}
