using UnityEngine;

public abstract class WaypointPatroller : MonoBehaviour
{
    [Header("Waypoints")]
    [SerializeField] Transform _waypointsParent;
    [SerializeField] float _waypointReachedThreshold = 0.5f;

    [Header("Movement")]
    [SerializeField] protected float _maxSpeed = 5f;
    [SerializeField] float _acceleration = 8f;
    [SerializeField] float _deceleration = 10f;
    [SerializeField] float _cornerRadius = 2f;

    [Header("Rotation")]
    [SerializeField] protected float _maxAngularSpeed = 180f;
    [SerializeField] protected float _angularAcceleration = 360f;

    Transform[] _waypoints;
    int _currentWaypointIndex;
    float _currentSpeed;
    protected float _currentAngularSpeed;

    protected virtual void Awake()
    {
        if (_waypointsParent == null)
            _waypointsParent = transform.Find("Waypoints");

        RefreshWaypoints();
        StartFromClosestWaypoint();
    }

    void StartFromClosestWaypoint()
    {
        if (_waypoints == null || _waypoints.Length < 2)
            return;

        float closestDist = float.MaxValue;
        int closestIndex = 0;

        for (int i = 0; i < _waypoints.Length; i++)
        {
            float dist = Vector3.Distance(transform.position, _waypoints[i].position);
            if (dist < closestDist)
            {
                closestDist = dist;
                closestIndex = i;
            }
        }

        _currentWaypointIndex = (closestIndex - 1 + _waypoints.Length) % _waypoints.Length;
    }

    void RefreshWaypoints()
    {
        if (_waypointsParent == null)
        {
            _waypoints = null;
            return;
        }

        int count = _waypointsParent.childCount;
        _waypoints = new Transform[count];
        for (int i = 0; i < count; i++)
            _waypoints[i] = _waypointsParent.GetChild(i);
    }

    protected virtual void Update()
    {
        if (_waypoints == null || _waypoints.Length < 2)
            return;

        Vector3 target = CalculateTarget();
        float distToWaypoint = Vector3.Distance(transform.position, GetCurrentWaypointPos());

        UpdateSpeed(distToWaypoint);
        Move(target);
        Rotate(target);
        CheckWaypointReached(distToWaypoint);
    }

    Vector3 GetCurrentWaypointPos()
    {
        return _waypoints[(_currentWaypointIndex + 1) % _waypoints.Length].position;
    }

    Vector3 CalculateTarget()
    {
        int count = _waypoints.Length;
        Vector3 currentTarget = _waypoints[(_currentWaypointIndex + 1) % count].position;
        Vector3 nextTarget = _waypoints[(_currentWaypointIndex + 2) % count].position;

        float distToTarget = Vector3.Distance(transform.position, currentTarget);

        if (distToTarget < _cornerRadius && _cornerRadius > 0.01f)
        {
            float blend = 1f - (distToTarget / _cornerRadius);
            return Vector3.Lerp(currentTarget, nextTarget, blend * 0.5f);
        }

        return currentTarget;
    }

    void UpdateSpeed(float distToWaypoint)
    {
        // Calculate target speed based on distance to waypoint
        float targetSpeed = _maxSpeed;

        // Slow down when approaching waypoint
        if (distToWaypoint < _cornerRadius)
        {
            float slowdownFactor = distToWaypoint / _cornerRadius;
            targetSpeed = Mathf.Lerp(_maxSpeed * 0.3f, _maxSpeed, slowdownFactor);
        }

        // Accelerate or decelerate toward target speed
        if (_currentSpeed < targetSpeed)
            _currentSpeed = Mathf.MoveTowards(_currentSpeed, targetSpeed, _acceleration * Time.deltaTime);
        else
            _currentSpeed = Mathf.MoveTowards(_currentSpeed, targetSpeed, _deceleration * Time.deltaTime);
    }

    void Move(Vector3 target)
    {
        target = AdjustPosition(target);
        Vector3 newPos = Vector3.MoveTowards(transform.position, target, _currentSpeed * Time.deltaTime);
        transform.position = AdjustPosition(newPos);
    }

    void CheckWaypointReached(float distToWaypoint)
    {
        int nextIndex = (_currentWaypointIndex + 1) % _waypoints.Length;
        int afterNextIndex = (_currentWaypointIndex + 2) % _waypoints.Length;
        Vector3 waypointPos = _waypoints[nextIndex].position;
        Vector3 afterWaypointPos = _waypoints[afterNextIndex].position;

        float distToAfter = Vector3.Distance(transform.position, afterWaypointPos);
        float waypointToAfter = Vector3.Distance(waypointPos, afterWaypointPos);

        bool reached = distToWaypoint < _waypointReachedThreshold;
        bool passed = distToAfter < waypointToAfter && distToWaypoint < _cornerRadius;

        if (reached || passed)
            _currentWaypointIndex = nextIndex;
    }

    protected virtual void Rotate(Vector3 target)
    {
        Vector3 direction = target - transform.position;
        if (direction.sqrMagnitude < 0.001f)
            return;

        Quaternion targetRotation = Quaternion.LookRotation(direction);
        float angleToTarget = Quaternion.Angle(transform.rotation, targetRotation);

        // Calculate target angular speed - slow down when almost aligned
        float targetAngularSpeed = _maxAngularSpeed;
        if (angleToTarget < 30f)
            targetAngularSpeed = Mathf.Lerp(0f, _maxAngularSpeed, angleToTarget / 30f);

        // Accelerate/decelerate angular speed
        _currentAngularSpeed = Mathf.MoveTowards(_currentAngularSpeed, targetAngularSpeed, _angularAcceleration * Time.deltaTime);

        // Apply rotation
        float maxDegrees = _currentAngularSpeed * Time.deltaTime;
        transform.rotation = Quaternion.RotateTowards(transform.rotation, targetRotation, maxDegrees);
    }

    protected virtual Vector3 AdjustPosition(Vector3 position)
    {
        return position;
    }

    void OnDrawGizmosSelected()
    {
        if (!Application.isPlaying)
            RefreshWaypoints();

        if (_waypoints == null || _waypoints.Length < 2)
            return;

        Gizmos.color = Color.cyan;
        for (int i = 0; i < _waypoints.Length; i++)
        {
            Vector3 current = _waypoints[i].position;
            Vector3 next = _waypoints[(i + 1) % _waypoints.Length].position;
            Gizmos.DrawLine(current, next);
        }

        Gizmos.color = Color.yellow;
        foreach (var wp in _waypoints)
        {
            if (wp != null)
                Gizmos.DrawWireSphere(wp.position, 0.3f);
        }

        if (_cornerRadius > 0.01f)
        {
            Gizmos.color = new Color(1f, 1f, 0f, 0.3f);
            foreach (var wp in _waypoints)
            {
                if (wp != null)
                    Gizmos.DrawWireSphere(wp.position, _cornerRadius);
            }
        }
    }
}
