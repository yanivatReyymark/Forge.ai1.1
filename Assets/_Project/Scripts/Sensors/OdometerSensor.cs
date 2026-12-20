using ROS2;
using UnityEngine;

public class OdometerSensor : MonoBehaviour, ISensor
{
    [Header("Wheel Reference")]
    [SerializeField] private WheelCollider _targetWheel;

    [Header("Debug Info")]
    [SerializeField] private float _currentRpm;
    [SerializeField] private float _totalDistance;
    [SerializeField] private float _wheelRadius;

    private double _velocity;
    private double _accumulatedDistance;

    static private ROS2Node ros2Node = null;
    private Publisher<std_msgs.msg.Float32> _ros2Publisher;
    private std_msgs.msg.Float32 _ros2Msg;

    private void OnEnable()
    {
        if (_targetWheel == null)
        {
            Debug.LogError("[OdometerSensor] No target wheel assigned!");
            enabled = false;
            return;
        }

        _wheelRadius = _targetWheel.radius;
        _accumulatedDistance = 0;

        Debug.Log($"[OdometerSensor] Started tracking wheel: {_targetWheel.name} (radius: {_wheelRadius:F3}m)");
    }


    private void FixedUpdate()
    {
        if (_targetWheel == null) return;

        _currentRpm = _targetWheel.rpm;
        _wheelRadius = _targetWheel.radius;

        // Calculate distance traveled since last frame
        // Distance = (RPM / 60) * deltaTime * circumference
        // Circumference = 2 * PI * radius

        float rotationsPerSecond = _currentRpm / 60f;
        float circumference = 2f * Mathf.PI * _wheelRadius;

        _velocity = Mathf.Abs(rotationsPerSecond * circumference);
        _accumulatedDistance += _velocity * Time.fixedDeltaTime;
        _totalDistance = (float)_accumulatedDistance;
    }

    /// <summary>
    /// Resets the accumulated distance to zero.
    /// </summary>
    public void ResetDistance()
    {
        _accumulatedDistance = 0;
        _totalDistance = 0;
        Debug.Log("[OdometerSensor] Distance reset to zero.");
    }

    /// <summary>
    /// Gets the total distance traveled in meters.
    /// </summary>
    public float GetTotalDistance()
    {
        return (float)_accumulatedDistance;
    }

    /// <summary>
    /// Gets the current wheel RPM.
    /// </summary>
    public float GetCurrentRpm()
    {
        return _currentRpm;
    }

    /// <summary>
    /// Gets the current contact point velocity.
    /// </summary>
    public float GetContactPointVelocity()
    {
        return _currentRpm;
    }

    /// <summary>
    /// Gets the wheel radius in meters.
    /// </summary>
    public float GetWheelRadius()
    {
        return _wheelRadius;
    }

    #region ISensor

    public string SensorType => "Odometer";
    public string SensorName => gameObject.name;
    public bool IsActive => isActiveAndEnabled && enabled && _targetWheel != null;

    public string GetStateDisplay()
    {
        return $"{_totalDistance:F2}m | {_currentRpm:F3} RPM";
    }

    #endregion
}
