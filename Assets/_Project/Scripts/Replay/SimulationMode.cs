using System;
using UnityEngine;

public enum Mode
{
    Play,
    Replay
}

public class SimulationMode : MonoBehaviour
{
    public static SimulationMode Instance { get; private set; }

    public event Action<Mode> OnModeChanged;

    [SerializeField] private Mode _currentMode = Mode.Play;

    public Mode CurrentMode => _currentMode;
    public bool IsReplayMode => _currentMode == Mode.Replay;
    public bool IsPlayMode => _currentMode == Mode.Play;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
    }

    public void SetMode(Mode mode)
    {
        if (_currentMode == mode)
            return;

        _currentMode = mode;
        OnModeChanged?.Invoke(_currentMode);
    }

    public void ToggleMode()
    {
        SetMode(_currentMode == Mode.Play ? Mode.Replay : Mode.Play);
    }
}
