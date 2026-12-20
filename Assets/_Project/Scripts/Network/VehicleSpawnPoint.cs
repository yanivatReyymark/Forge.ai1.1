using UnityEngine;

/// <summary>
/// Where the player vehicle starts. Owned by the scene, not by the vehicle.
///
/// The spawn coordinate used to live on the vehicle prefabs themselves, as
/// <see cref="TruckNetworkSetup.initialPosition"/>. Since the prefabs are shared across scenes,
/// pointing them at Givat Nili also moved the vehicle in Simulation.unity - and the three vehicles
/// had drifted to different coordinates, so which scene worked depended on which vehicle the
/// operator picked. A scene knows where its own road is; a vehicle does not.
///
/// Drop one of these into a scene and place it where the vehicle should appear - its position and
/// rotation are used directly, so the scene view is the editor for it. A scene with no spawn point
/// falls back to the prefab's own values, which keeps any scene that has not been given one
/// behaving exactly as it did before.
/// </summary>
public class VehicleSpawnPoint : MonoBehaviour
{
    [Tooltip("Drawn in the scene view at the spawn point, to make the vehicle's footprint and " +
             "facing readable without entering play mode.")]
    [SerializeField] private Vector3 _gizmoSize = new Vector3(2.6f, 2.6f, 7f);

    /// <summary>
    /// The spawn point of the environment being driven, or null when it does not define one.
    ///
    /// Prefers the one in the active scene. With the lobby, the environment is loaded additively
    /// and made active, so "active scene" means "the map" - and a spawn point left behind in the
    /// lobby must never win over the map's own, or the vehicle starts at a lobby coordinate with
    /// no ground under it.
    /// </summary>
    public static VehicleSpawnPoint Find()
    {
        var all = FindObjectsByType<VehicleSpawnPoint>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        if (all.Length == 0) return null;

        var active = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        foreach (var point in all)
            if (point.gameObject.scene == active) return point;

        return all[0];
    }

    /// <summary>
    /// A coordinate typed on the entry screen, used instead of this scene's spawn point for the
    /// session about to start. Null means "use the scene's own spawn point", which is the default
    /// every time the entry screen is shown.
    ///
    /// Static because the vehicle does not exist yet when the operator picks the coordinate - it is
    /// spawned by Netcode after Launch - so there is nothing to put it on. It is cleared whenever
    /// the environment changes: a coordinate is meaningless in a different environment, and
    /// carrying one across would silently drop the vehicle into the middle of nowhere.
    /// </summary>
    public static Vector3? PositionOverride { get; private set; }

    public static void SetPositionOverride(Vector3 position) => PositionOverride = position;

    public static void ClearPositionOverride() => PositionOverride = null;

    /// <summary>
    /// Where the vehicle should start: the operator's coordinate if they typed one, otherwise the
    /// scene's spawn point. Returns false when the scene has no spawn point and nothing was typed,
    /// which is what makes the vehicle prefab's own fallback coordinate apply.
    /// </summary>
    public static bool Resolve(out Vector3 position, out Quaternion rotation, out bool isOverride)
    {
        var spawn = Find();
        isOverride = PositionOverride.HasValue;

        if (isOverride)
        {
            position = PositionOverride.Value;
            // Only the position is chosen on the entry screen. Heading still comes from the scene's
            // spawn point, which the preparer aligns along the road.
            rotation = spawn != null ? spawn.transform.rotation : Quaternion.identity;
            return true;
        }

        if (spawn != null)
        {
            position = spawn.transform.position;
            rotation = spawn.transform.rotation;
            return true;
        }

        position = default;
        rotation = Quaternion.identity;
        return false;
    }

    private void OnDrawGizmos()
    {
        // The pivot sits on the vehicle's own origin, which is roughly at axle height rather than
        // on the ground - matching how the vehicle prefabs are built.
        Gizmos.matrix = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);

        Gizmos.color = new Color(0.2f, 0.8f, 1f, 0.35f);
        Gizmos.DrawCube(new Vector3(0f, _gizmoSize.y * 0.5f, 0f), _gizmoSize);

        Gizmos.color = new Color(0.2f, 0.8f, 1f, 1f);
        Gizmos.DrawWireCube(new Vector3(0f, _gizmoSize.y * 0.5f, 0f), _gizmoSize);

        // Nose direction, so a spawn facing into a hillside is obvious at a glance.
        Gizmos.color = Color.yellow;
        Gizmos.DrawRay(new Vector3(0f, _gizmoSize.y * 0.5f, _gizmoSize.z * 0.5f), Vector3.forward * 3f);
    }
}
