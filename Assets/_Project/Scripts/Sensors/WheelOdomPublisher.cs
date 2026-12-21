using ROS2;
using UnityEngine;

public class WheelOdomPublisher : MonoBehaviour
{
    [Header("Wheels")]
    [SerializeField] private OdometerSensor frontLeftOdometer;
    [SerializeField] private OdometerSensor frontRightOdometer;
    [SerializeField] private OdometerSensor rearLeftOdometer;
    [SerializeField] private OdometerSensor rearRightOdometer;

    private static ROS2Node ros2Node;
    private bool tracedFirstPublish;

    private Publisher<wheel_msgs.msg.WheelOdom> publisher;
    private wheel_msgs.msg.WheelOdom msg;

    private readonly float[] cachedVelocities = new float[4];
    private readonly float[] cachedPositions = new float[4];

    private void Start()
    {
        if (ros2Node == null)
            ros2Node = Ros2Config.TryCreateNode("wheel_odom_node");

        // No node means ROS 2 is off - stay unsubscribed so OnSendingData never runs.
        if (ros2Node == null)
            return;

        var qos = new QualityOfServiceProfile();
        qos.SetReliability(ReliabilityPolicy.QOS_POLICY_RELIABILITY_BEST_EFFORT);
        qos.SetDurability(DurabilityPolicy.QOS_POLICY_DURABILITY_VOLATILE);
        qos.SetHistory(HistoryPolicy.QOS_POLICY_HISTORY_KEEP_LAST, 1);

        Ros2Trace.Mark("CreatePublisher /wheel_odom ...");
        publisher = ros2Node.CreatePublisher<wheel_msgs.msg.WheelOdom>("/wheel_odom", qos);
        Ros2Trace.Mark("CreatePublisher /wheel_odom done");

        msg = new wheel_msgs.msg.WheelOdom();
        msg.Header.Frame_id = "base_link";

        SimulationScheduler.Instance.OnSubmittingSendingData += OnSubmittingSendingData;
        SimulationScheduler.Instance.OnSendingData += OnSendingData;
    }

    private void OnSubmittingSendingData()
    {
        cachedVelocities[0] = frontLeftOdometer.GetContactPointVelocity();
        cachedVelocities[1] = frontRightOdometer.GetContactPointVelocity();
        cachedVelocities[2] = rearLeftOdometer.GetContactPointVelocity();
        cachedVelocities[3] = rearRightOdometer.GetContactPointVelocity();

        cachedPositions[0] = frontLeftOdometer.GetTotalDistance();
        cachedPositions[1] = frontRightOdometer.GetTotalDistance();
        cachedPositions[2] = rearLeftOdometer.GetTotalDistance();
        cachedPositions[3] = rearRightOdometer.GetTotalDistance();
    }

    private void OnSendingData()
    {
        msg.Velocity[0] = cachedVelocities[0];
        msg.Velocity[1] = cachedVelocities[1];
        msg.Velocity[2] = cachedVelocities[2];
        msg.Velocity[3] = cachedVelocities[3];

        msg.Position[0] = cachedPositions[0];
        msg.Position[1] = cachedPositions[1];
        msg.Position[2] = cachedPositions[2];
        msg.Position[3] = cachedPositions[3];

        bool first = !tracedFirstPublish;
        if (first) Ros2Trace.Mark("WheelOdom clock + first Publish ...");

        builtin_interfaces.msg.Time timestamp = new builtin_interfaces.msg.Time();
        ros2Node.clock.UpdateROSClockTime(timestamp);
        msg.Header.Stamp = timestamp;

        publisher.Publish(msg);

        if (first) { Ros2Trace.Mark("WheelOdom first Publish done"); tracedFirstPublish = true; }
    }

    private void OnDestroy()
    {
        if (SimulationScheduler.Instance != null)
        {
            SimulationScheduler.Instance.OnSubmittingSendingData -= OnSubmittingSendingData;
            SimulationScheduler.Instance.OnSendingData -= OnSendingData;
        }
    }
}