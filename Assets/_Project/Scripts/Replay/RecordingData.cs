using System;
using System.Collections.Generic;
using UnityEngine;

[Serializable]
public struct SensorSnapshot
{
    public string SensorType;
    public string SensorName;
    public string DisplayValue;
}

[Serializable]
public struct TransformSnapshot
{
    public int EntityIndex;
    public Vector3 Position;
    public Quaternion Rotation;
}

[Serializable]
public struct RecordedFrame
{
    public float Timestamp;
    public TransformSnapshot[] Transforms;
    public SensorSnapshot[] Sensors;
}

[Serializable]
public class RecordingData
{
    public List<RecordedFrame> Frames = new();
    public float TotalDuration => Frames.Count > 0 ? Frames[^1].Timestamp : 0f;

    public void Clear()
    {
        Frames.Clear();
    }
}
