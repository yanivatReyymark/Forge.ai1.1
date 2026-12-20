using System.Collections.Generic;
using UnityEngine;

public class RecordingPlayer : MonoBehaviour
{
    public static RecordingPlayer Instance { get; private set; }

    private IReadOnlyList<Transform> _entities;
    private RecordingData _recordingData;
    private float _playbackTime;
    private bool _isPlaying;
    private bool _isPaused;

    public float PlaybackTime => _playbackTime;
    public float TotalDuration => _recordingData?.TotalDuration ?? 0f;
    public bool IsPlaying => _isPlaying;
    public bool IsPaused
    {
        get => _isPaused;
        set => _isPaused = value;
    }
    public RecordedFrame? CurrentFrame { get; private set; }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
    }

    private void Start()
    {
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
            StartPlayback();
        else
            StopPlayback();
    }

    public void StartPlayback()
    {
        _recordingData = SimulationRecorder.Instance.RecordingData;
        _entities = SimulationRecorder.Instance.RecordedEntities;

        if (_recordingData.Frames.Count == 0)
        {
            SimulationMode.Instance.SetMode(Mode.Play);
            return;
        }

        _playbackTime = 0f;
        _isPlaying = true;
        ApplyFrame(0);
    }

    public void StopPlayback()
    {
        _isPlaying = false;
        CurrentFrame = null;
    }

    public void SetPlaybackTime(float time)
    {
        _playbackTime = Mathf.Clamp(time, 0f, TotalDuration);
    }

    private void Update()
    {
        if (!_isPlaying)
            return;

        if (!_isPaused)
        {
            _playbackTime += Time.deltaTime;

            if (_playbackTime >= TotalDuration)
                _playbackTime = TotalDuration;
        }

        ApplyInterpolatedFrame();
    }

    private void ApplyInterpolatedFrame()
    {
        var frames = _recordingData.Frames;
        int frameIndex = FindFrameIndex(_playbackTime);

        if (frameIndex >= frames.Count - 1)
        {
            ApplyFrame(frames.Count - 1);
            return;
        }

        var frameA = frames[frameIndex];
        var frameB = frames[frameIndex + 1];
        float t = Mathf.InverseLerp(frameA.Timestamp, frameB.Timestamp, _playbackTime);

        CurrentFrame = frameA;

        for (int i = 0; i < _entities.Count && i < frameA.Transforms.Length && i < frameB.Transforms.Length; i++)
        {
            var entity = _entities[i];
            var snapA = frameA.Transforms[i];
            var snapB = frameB.Transforms[i];

            entity.position = Vector3.Lerp(snapA.Position, snapB.Position, t);
            entity.rotation = Quaternion.Slerp(snapA.Rotation, snapB.Rotation, t);
        }
    }

    private void ApplyFrame(int frameIndex)
    {
        var frame = _recordingData.Frames[frameIndex];
        CurrentFrame = frame;

        for (int i = 0; i < _entities.Count && i < frame.Transforms.Length; i++)
        {
            var entity = _entities[i];
            var snapshot = frame.Transforms[i];

            entity.position = snapshot.Position;
            entity.rotation = snapshot.Rotation;
        }
    }

    private int FindFrameIndex(float time)
    {
        var frames = _recordingData.Frames;
        int left = 0;
        int right = frames.Count - 1;

        while (left < right)
        {
            int mid = (left + right + 1) / 2;
            if (frames[mid].Timestamp <= time)
                left = mid;
            else
                right = mid - 1;
        }

        return left;
    }
}
