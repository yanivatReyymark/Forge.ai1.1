using UnityEngine;

public class DronePatroller : WaypointPatroller
{
    [Header("Drone")]
    [SerializeField] float _hoverAmplitude = 0.2f;
    [SerializeField] float _hoverFrequency = 2f;

    protected override Vector3 AdjustPosition(Vector3 position)
    {
        float hover = Mathf.Sin(Time.time * _hoverFrequency) * _hoverAmplitude;
        return position + Vector3.up * hover;
    }
}
