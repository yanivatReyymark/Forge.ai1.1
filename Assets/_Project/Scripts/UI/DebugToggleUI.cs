using UnityEngine;
using UnityEngine.UI;

public class DebugToggleUI : MonoBehaviour
{
    [SerializeField] private Toggle _toggle;

    void Update()
    {
        SimulationCamera.DrawDebug = _toggle.isOn;
    }
}
