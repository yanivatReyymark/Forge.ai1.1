using UnityEngine;

public abstract class GroundedPatroller : WaypointPatroller
{
    [Header("Ground")]
    [SerializeField] LayerMask _groundLayer = ~0;
    [SerializeField] float _groundRaycastHeight = 10f;
    [SerializeField] float _groundOffset = 0f;

    protected override Vector3 AdjustPosition(Vector3 position)
    {
        Vector3 rayOrigin = position + Vector3.up * _groundRaycastHeight;

        if (Physics.Raycast(rayOrigin, Vector3.down, out RaycastHit hit, _groundRaycastHeight * 2f, _groundLayer))
            position.y = hit.point.y + _groundOffset;

        return position;
    }

    protected override void Rotate(Vector3 target)
    {
        Vector3 direction = target - transform.position;
        direction.y = 0;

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
}
