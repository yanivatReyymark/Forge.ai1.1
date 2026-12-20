using UnityEngine;

public class PhysicsUpdateController : MonoBehaviour
{
    // Start is called once before the first execution of Update after the MonoBehaviour is created
    void Start()
    {
        Physics.simulationMode = UnityEngine.SimulationMode.Script;
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = -1;
    }

    // Update is called once per frame
    void Update()
    {
        Physics.Simulate(Time.deltaTime);
    }
}
