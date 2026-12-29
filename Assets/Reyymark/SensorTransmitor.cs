using ROS2;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Unity.Collections;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.SocialPlatforms;

namespace LiDAR
{
    /*SensorTransmiter - MonoBehaviour that listinig to the sensor' "OnNewSectionReady" event and send the result to the Veloview.
      You can put this MonoBehaviour whereever you want in the scene but its recomended to create a saperate Gameobject/Maneger for it */
    public class SensorTransmiter : MonoBehaviour
    {
        static readonly ProfilerMarker profilerMarkerSendSingleUDP          = new ProfilerMarker("LIDAR Send Single UDP");
        static readonly ProfilerMarker profilerMarkerPreperPointcloud       = new ProfilerMarker("Preper Pointcloud");
        static readonly ProfilerMarker profilerMarkerRos2PreperMsg          = new ProfilerMarker("Preper ROS2 Msg");
        static readonly ProfilerMarker profilerMarkerRos2PublishPointcloud  = new ProfilerMarker("ROS2 Publish pointcloud");

        public static int dataBlockBytesSize = 100;
        public static int blocksPerPacket    = 12;

        public enum TransmitionProtocol
        {
            UDP,
            ROS2_SECTION,
            ROS2_360,
        }

        [UnityEngine.Header("Transmition")]
        [SerializeField] TransmitionProtocol transmitionProtocol;
        [SerializeField] public string ip = "127.0.0.1";
        [ReadOnly] public int port = 2368;
        private IPEndPoint endPoint;
        private Socket socket;

        [UnityEngine.Header("References")]
        [SerializeField] public LidarSensor sensorSampler;


        class LidarSendingData
        {
            public int[] distances;
            public int sequencesCount;
            public float sectionAzimuteStart;
            public float sectionAzimuteEnd;
            public uint requestTime;
            public Stopwatch stopwatch;
        }

        // Sender thread
        private ConcurrentQueue<LidarSendingData> sendingQueue = new ConcurrentQueue<LidarSendingData>();

        private ROS2Node ros2Node;
        private Publisher<sensor_msgs.msg.PointCloud2> pcPublisher;


        public void Start()
        {
            RemakeEndpoint();

            sensorSampler.OnNewSectionReady += ReciveDistances;

            SimulationScheduler.Instance.OnSubmittingSendingData += OnSubmittingSendingData;
            SimulationScheduler.Instance.OnSendingData += OnSendingData;

            // On UDP this component never publishes to ROS 2 - Ros2SensorPublisher does (/lidar/points).
            // Creating the publisher anyway advertised a topic that stayed empty for ever.
            if (transmitionProtocol == TransmitionProtocol.UDP)
                return;

            ros2Node = Ros2Config.TryCreateNode("lidar_node");
            if (ros2Node == null)
                return;  // UDP transmission above is unaffected.

            var qos = new QualityOfServiceProfile();
            qos.SetReliability(ReliabilityPolicy.QOS_POLICY_RELIABILITY_BEST_EFFORT);
            qos.SetDurability(DurabilityPolicy.QOS_POLICY_DURABILITY_VOLATILE);
            qos.SetHistory(HistoryPolicy.QOS_POLICY_HISTORY_KEEP_LAST, 5);

            Ros2Trace.Mark($"CreatePublisher /sensors_output/lidar_pointcloud ({name}) ...");
            pcPublisher = ros2Node.CreatePublisher<sensor_msgs.msg.PointCloud2>("/sensors_output/lidar_pointcloud");
            Ros2Trace.Mark($"CreatePublisher /sensors_output/lidar_pointcloud ({name}) done");
        }

        public void ReciveDistances(NativeArray<int> distances, int sequencesCount, float sectionAzimuteStart, float sectionAzimuteEnd, uint requestTime, Stopwatch stopwatch)
        {
            LidarSendingData sendingData  = new LidarSendingData();
            sendingData.distances = new int[distances.Length];
            distances.CopyTo(sendingData.distances);
            sendingData.sequencesCount      = sequencesCount;
            sendingData.sectionAzimuteStart = sectionAzimuteStart;
            sendingData.sectionAzimuteEnd   = sectionAzimuteEnd;
            sendingData.requestTime         = requestTime;
            sendingData.stopwatch           = stopwatch;

            sendingQueue.Enqueue(sendingData);
        }

        private LidarSendingData transmitedLidarSendingData = null; //This should be null antil the third's simulation frame (first GPU readback complited)
        private void OnSubmittingSendingData()
        {
            if (sendingQueue.TryDequeue(out LidarSendingData result))
            {
                transmitedLidarSendingData = result; //Most times this called first at the third's simulation frame
            }


            if (transmitedLidarSendingData != null)
            {
                if (transmitionProtocol == TransmitionProtocol.ROS2_SECTION || transmitionProtocol == TransmitionProtocol.ROS2_360)
                    SendDistanceRos2(transmitedLidarSendingData.distances, transmitedLidarSendingData.sequencesCount, transmitedLidarSendingData.sectionAzimuteStart, transmitedLidarSendingData.sectionAzimuteEnd, transmitedLidarSendingData.requestTime);
            }
        }

        private void OnSendingData() // Running on sender thread
        {
            if (transmitedLidarSendingData != null)
            {
                switch (transmitionProtocol)
                {
                    case TransmitionProtocol.UDP:
                        SendDistanceUdp(transmitedLidarSendingData.distances, transmitedLidarSendingData.sequencesCount, transmitedLidarSendingData.sectionAzimuteStart, transmitedLidarSendingData.sectionAzimuteEnd, transmitedLidarSendingData.requestTime);
                        break;
                    //case TransmitionProtocol.ROS2_SECTION:
                    //    SendDistanceRos2(transmitedLidarSendingData.distances, transmitedLidarSendingData.sequencesCount, transmitedLidarSendingData.sectionAzimuteStart, transmitedLidarSendingData.sectionAzimuteEnd, transmitedLidarSendingData.requestTime);
                    //    break;
                    //case TransmitionProtocol.ROS2_360:
                    //    SendDistanceRos2(transmitedLidarSendingData.distances, transmitedLidarSendingData.sequencesCount, transmitedLidarSendingData.sectionAzimuteStart, transmitedLidarSendingData.sectionAzimuteEnd, transmitedLidarSendingData.requestTime);
                    //    break;
                }
            }
        }

        private void SendDistanceUdp(int[] distances, int sequencesCount, float sectionAzimuteStart, float sectionAzimuteEnd, uint requestTime)
        {
            SensorModelsInfo modelInfo = SensorModelsInfo.sensorsInfo[sensorSampler.model];

            //Build a Veloview packet of the distances result and sent it to the Veloview Application...
            int sequencesPerPacket = blocksPerPacket / modelInfo.blocksPerSequences;
            int packetsCount = (int)(sequencesCount / sequencesPerPacket);
            float packetAzimuteRange = (sectionAzimuteEnd - sectionAzimuteStart) / (float)packetsCount;

            double timeBetweenMassages = SimulationScheduler.Instance.sessionDuration / packetsCount;

            for (int i = 0; i < packetsCount; i++)
            {
                float packetAzimuteStart = sectionAzimuteStart + packetAzimuteRange * i;
                byte[] packetMessage = PackLiDARMessage(modelInfo, distances, i * sequencesPerPacket, packetAzimuteStart, packetAzimuteStart + packetAzimuteRange, (uint)(0 * 1000000));


                while (SimulationScheduler.Instance.ElapsedMs() < (SimulationScheduler.Instance.secctionId * packetsCount + (i + 1)) * timeBetweenMassages)
                {
                    Thread.SpinWait(5);
                }

                using (profilerMarkerSendSingleUDP.Auto())
                {
                    socket.SendTo(packetMessage, endPoint);
                }
            }
        }
        


        private List<Vector3> points = new List<Vector3>();
        private float[] cosVerticalValues = null;
        private float[] sinVerticalValues = null;
        private void SendDistanceRos2(int[] distances, int sequencesCount, float sectionAzimuteStart, float sectionAzimuteEnd, uint requestTime)
        {
            if (pcPublisher == null)
                return;

            using (profilerMarkerPreperPointcloud.Auto())
            {
                int pointsCount = 0;
                SensorModelsInfo modelInfo = SensorModelsInfo.sensorsInfo[sensorSampler.model];

                int[] firesOrder = modelInfo.firesOrder;
                int pointsPerSequence = firesOrder.Length;

                if (cosVerticalValues == null || sinVerticalValues == null)
                {
                    cosVerticalValues = new float[pointsPerSequence];
                    sinVerticalValues = new float[pointsPerSequence];

                    for (int i = 0; i < pointsPerSequence; i++)
                    {
                        float t = ((float)firesOrder[i] + 0.5f) / modelInfo.firesCount;
                        float vertical = Mathf.Lerp(sensorSampler.sectionVerticalMinAngle, sensorSampler.sectionVerticalMaxAngle, t) * Mathf.Deg2Rad;
                        cosVerticalValues[i] = Mathf.Cos(vertical);
                        sinVerticalValues[i] = Mathf.Sin(vertical);
                    }
                }

                float azimuthStep = (sectionAzimuteEnd - sectionAzimuteStart) / sequencesCount;

                for (int s = 0; s < sequencesCount; s++)
                {
                    float azimuth = (sectionAzimuteStart + s * azimuthStep) * Mathf.Deg2Rad;
                    float cosAzimuth = Mathf.Cos(azimuth);
                    float sinAzimuth = Mathf.Sin(azimuth);

                    for (int i = 0; i < pointsPerSequence; i++)
                    {
                        int d = distances[firesOrder[i] + s * pointsPerSequence];
                        if (d > 0 && d < 1000000)
                        {
                            float r = d * 0.001f;
                            
                            float x = r * cosVerticalValues[i] * cosAzimuth;
                            float y = r * cosVerticalValues[i] * sinAzimuth;
                            float z = r * sinVerticalValues[i];

                            points.Add(new Vector3(x, y, z));
                        }
                    }
                }
            }


            // For transmitionProtocol == TransmitionProtocol.ROS2_SECTION mode we send and clean the points buffer each single scan
            // For transmitionProtocol == TransmitionProtocol.ROS2_360 mode we accomulated all points in entire sensor round and only then send the whole round

            bool isRoundStart = (sectionAzimuteStart < 180 && sectionAzimuteEnd > 180) || sectionAzimuteStart == 0.0f;

            if (transmitionProtocol == TransmitionProtocol.ROS2_SECTION || (transmitionProtocol == TransmitionProtocol.ROS2_360 && isRoundStart)) 
            {
                PublishPointCloud(points, requestTime);
                points.Clear();
            }
        }


        private int counter = 0;
        //private sensor_msgs.msg.PointCloud2 ros2PointcloudMsg = null;
        private void PublishPointCloud(List<Vector3> points, uint requestTime)
        {
            sensor_msgs.msg.PointCloud2 ros2PointcloudMsg;

            using (profilerMarkerRos2PreperMsg.Auto())
            {
                
                ros2PointcloudMsg = new sensor_msgs.msg.PointCloud2();

                ros2PointcloudMsg.Header = new std_msgs.msg.Header();
                ros2PointcloudMsg.Header.Frame_id = "lidar_frame";
               
                builtin_interfaces.msg.Time timestemp = new builtin_interfaces.msg.Time();
                ros2Node.clock.UpdateROSClockTime(timestemp);
                ros2PointcloudMsg.Header.Stamp = timestemp;


                ros2PointcloudMsg.Height = 1;
                ros2PointcloudMsg.Width = (uint)points.Count;

                ros2PointcloudMsg.Fields = new sensor_msgs.msg.PointField[3];

                ros2PointcloudMsg.Fields[0] = new sensor_msgs.msg.PointField { Name = "x", Offset = 0, Datatype = 7, Count = 1 };
                ros2PointcloudMsg.Fields[1] = new sensor_msgs.msg.PointField { Name = "y", Offset = 4, Datatype = 7, Count = 1 };
                ros2PointcloudMsg.Fields[2] = new sensor_msgs.msg.PointField { Name = "z", Offset = 8, Datatype = 7, Count = 1 };

                ros2PointcloudMsg.Point_step = 12;
                ros2PointcloudMsg.Row_step = (uint)(12 * points.Count);
                ros2PointcloudMsg.Is_dense = false;
                ros2PointcloudMsg.Is_bigendian = false;

                ros2PointcloudMsg.Data = new byte[ros2PointcloudMsg.Row_step];
                


                // Write point data (NO allocations)
                Span<float> floatSpan = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(ros2PointcloudMsg.Data);

                for (int i = 0; i < points.Count; i++)
                {
                    int baseIndex = i * 3;
                    floatSpan[baseIndex + 0] = points[i].x;
                    floatSpan[baseIndex + 1] = points[i].y;
                    floatSpan[baseIndex + 2] = points[i].z;
                }
            }

            using (profilerMarkerRos2PublishPointcloud.Auto())
            {
                counter++;
                UnityEngine.Debug.Log($"PUBLISH POINTCLOUD - {counter}");
                pcPublisher.Publish(ros2PointcloudMsg);
            }
        }


        public void RemakeEndpoint()
        {
            if (socket != null)
                socket.Close();

            try
            {
                socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                endPoint = new IPEndPoint(IPAddress.Parse(ip), port);
            }
            catch (Exception e)
            {
                print(e.ToString());
                return;
            }
            print("Sending to " + ip + " : " + port);
        }


        #region VeloviewPacketEncoding


        float Mod360(float angle)
        {
            return angle - Mathf.Floor(angle / 360.0f) * 360.0f;
        }

        static byte[] blockMask = new byte[] { 0xee, 0xdd, 0xcc, 0xbb };


        private byte[] blockBytes;
        private byte[] PackSingelBlock(SensorModelsInfo modelInfo, float azimuteInDegrees, int[] distances, int sequencesIndex, int blockId)
        {
            if (blockBytes == null)
                blockBytes = new byte[100];

            uint azimuteSteps = (uint)(Mod360(azimuteInDegrees) / 0.01f);//Each step is 0.01 degrees

            blockBytes[0] = 0xff;
            blockBytes[1] = blockMask[blockId];
            blockBytes[2] = (byte)((azimuteSteps >> 0) % 256);
            blockBytes[3] = (byte)((azimuteSteps >> 8) % 256);

            int[] firesOrder = modelInfo.firesOrder;
            int distancesPerSequence = firesOrder.Length;

            int blockOffset = 32 * blockId;

            for (int i = 0; i < 32; i++)
            {
                int f = firesOrder[blockOffset + i];
                int d = distances[f + sequencesIndex * distancesPerSequence];
                uint distanceSteps = (d < 10000000) ? (uint)d : 0;

                int byteOffset = 4 + i * 3;
                blockBytes[byteOffset] = (byte)((distanceSteps >> 0) % 256);
                blockBytes[byteOffset + 1] = (byte)((distanceSteps >> 8) % 256);
                blockBytes[byteOffset + 2] = 0x40;
            }
            return blockBytes;
        }

        private byte[] packetBytes = null;
        private byte[] PackLiDARMessage(SensorModelsInfo modelInfo, int[] distances, int packetFirstSequenceIndex, float packetAzimuteStart, float packetAzimuteEnd, uint packetTimestamp)
        {
            if (packetBytes == null)
                packetBytes = new byte[blocksPerPacket * dataBlockBytesSize + 4 + 2];

            int sequencesPerPacket = blocksPerPacket / modelInfo.blocksPerSequences;

            int blockId = 0;

            for (int i = 0; i < sequencesPerPacket; i++)
            {

                float azimuteAngle = packetAzimuteStart + ((packetAzimuteEnd - packetAzimuteStart) / (float)sequencesPerPacket) * (i);

                for (int b = 0; b < modelInfo.blocksPerSequences; b++)
                {
                    byte[] blockBytes = PackSingelBlock(modelInfo, azimuteAngle, distances, packetFirstSequenceIndex + i, b);
                    Array.Copy(blockBytes, 0, packetBytes, blockId * dataBlockBytesSize, blockBytes.Length);
                    blockId++;
                }
            }


            //int timeStamp...
            int stampBytesOffset = blocksPerPacket * dataBlockBytesSize;

            //uint timeStamps = Time.realtimeSinceStartupAsDouble *//(60000000 * (uint)DateTime.UtcNow.Minute + 1000000 * (uint)DateTime.UtcNow.Second + 1000 * (uint)DateTime.UtcNow.Millisecond + (uint)(DateTime.UtcNow.Ticks % TimeSpan.TicksPerMillisecond) * 10);
            packetBytes[stampBytesOffset + 0] = (byte)((packetTimestamp >> 0) % 256);
            packetBytes[stampBytesOffset + 1] = (byte)((packetTimestamp >> 8) % 256);
            packetBytes[stampBytesOffset + 2] = (byte)((packetTimestamp >> 16) % 256);
            packetBytes[stampBytesOffset + 3] = (byte)((packetTimestamp >> 24) % 256);


            //Factory...
            packetBytes[stampBytesOffset + 4] = modelInfo.modeId;
            packetBytes[stampBytesOffset + 5] = modelInfo.productId;

            return packetBytes;
        }

        #endregion
    }
}
