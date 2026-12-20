using System.Collections;
using UnityEngine;
using Unity.Netcode;

/// <summary>
/// Moves the driven vehicle to a point the operator picked, instantly.
///
/// Teleporting a WheelCollider vehicle is not just a transform assignment. Three things have to be
/// dealt with or the vehicle arrives and immediately misbehaves:
///
///   - **Velocity carries over.** A vehicle doing 60 km/h that is moved 400 m is still doing
///     60 km/h on arrival, now pointing somewhere else - it drives off, or rolls.
///   - **Interpolation smears.** The rigidbodies are on `Interpolate`, so without clearing it the
///     vehicle is drawn sliding across the whole map over the next frame.
///   - **Wheel state is stale.** Suspension compression, motor and brake torque are all still set
///     from the last frame at the old location, and the first solve after the move applies them.
///
/// The vehicle is also likely to be *inside* geometry if the operator clicks a wall, so it is
/// placed above the surface they clicked and left to drop onto its suspension.
/// </summary>
public class VehicleTeleporter : MonoBehaviour
{
    /// <summary>Metres of air under the wheels on arrival, so it settles rather than interpenetrates.</summary>
    private const float ArrivalClearance = 1.0f;

    /// <summary>
    /// The vehicle this client is driving, or null. A viewer owns no player object, and nothing is
    /// spawned at all until Launch, so "no vehicle" is an ordinary state rather than an error.
    /// </summary>
    public static GameObject FindDrivenVehicle()
    {
        var manager = NetworkManager.Singleton;
        if (manager != null && manager.IsClient && manager.LocalClient != null)
        {
            var player = manager.LocalClient.PlayerObject;
            if (player != null) return player.gameObject;
        }

        foreach (var setup in FindObjectsByType<TruckNetworkSetup>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (setup.IsOwner) return setup.gameObject;

        return null;
    }

    /// <summary>
    /// Places the vehicle at <paramref name="hit"/>, facing along the road there when the
    /// environment gives any evidence of one, and reports in <paramref name="message"/> what it did
    /// - including when it could not find a road, which on Isfiya and Taiwan is the normal case.
    /// </summary>
    public bool Teleport(RaycastHit hit, out string message)
    {
        var vehicle = FindDrivenVehicle();
        if (vehicle == null)
        {
            message = "No vehicle to move - launch a session first.";
            return false;
        }

        var body = vehicle.GetComponent<Rigidbody>();
        if (body == null)
        {
            message = $"'{vehicle.name}' has no Rigidbody.";
            return false;
        }

        Vector3 position = hit.point + Vector3.up * ArrivalClearance;

        Quaternion rotation;
        string heading;
        if (RoadHeading.TryResolve(hit, out Vector3 forward, out string evidence))
        {
            // Keep the sign that points most like the way the vehicle is already facing, so the
            // operator is not spun 180 degrees for no reason when the road axis is ambiguous.
            if (Vector3.Dot(forward, vehicle.transform.forward) < 0f) forward = -forward;

            rotation = Quaternion.LookRotation(forward, Vector3.up);
            heading = $"aligned to road ({evidence})";
        }
        else
        {
            rotation = vehicle.transform.rotation;
            heading = "no road here - heading unchanged";
        }

        Vector3 from = vehicle.transform.position;
        Quaternion fromRotation = vehicle.transform.rotation;

        Place(vehicle, body, position, rotation);

        // Recorded before anything else can move the vehicle, so the marker brackets the exact
        // instant the sensor rows jump across.
        TeleportEventLog.Record(from, fromRotation, position, rotation, $"operator teleport, {heading}");

        message = $"Moved to {position.x:F0}, {position.y:F0}, {position.z:F0} on " +
                  $"'{hit.collider.name}' - {heading}.";
        Debug.Log($"[VehicleTeleporter] {message}");
        return true;
    }

    private void Place(GameObject vehicle, Rigidbody body, Vector3 position, Quaternion rotation)
    {
        var previousInterpolation = body.interpolation;
        body.interpolation = RigidbodyInterpolation.None;

        body.linearVelocity = Vector3.zero;
        body.angularVelocity = Vector3.zero;

        // Both the rigidbody and the transform: writing the rigidbody is what clears the
        // interpolation history, writing the transform is what moves the visible hierarchy before
        // the next solve.
        body.position = position;
        body.rotation = rotation;
        vehicle.transform.SetPositionAndRotation(position, rotation);
        Physics.SyncTransforms();

        foreach (var wheel in vehicle.GetComponentsInChildren<WheelCollider>(true))
        {
            wheel.motorTorque = 0f;
            wheel.brakeTorque = 0f;
            wheel.steerAngle = 0f;
        }

        StartCoroutine(RestoreInterpolation(body, previousInterpolation));
    }

    /// <summary>
    /// Restored a frame later, not immediately: turning interpolation back on in the same frame
    /// lets it interpolate from a pose recorded before the move.
    /// </summary>
    private IEnumerator RestoreInterpolation(Rigidbody body, RigidbodyInterpolation previous)
    {
        yield return null;
        if (body != null) body.interpolation = previous;
    }
}
