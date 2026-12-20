using Ezereal;
using UnityEngine;

[RequireComponent(typeof(EzerealCarController))]
public class SwapLidarSensor : MonoBehaviour
{
    [SerializeField] private LiDAR.LidarSensor lidarSensor;
    [SerializeField] private Transform driveLidarPivot;
    [SerializeField] private Transform reverseLidarPivot;

    private EzerealCarController carController;
    private AutomaticGears lastGear;

    private Transform currentPivot = null;

    void Start()
    {
        carController = GetComponent<EzerealCarController>();
        lastGear = carController.currentGear;
        OnSwitchGear(carController.currentGear);
    }

    void Update()
    {
        if (carController.currentGear != lastGear)
        {
            OnSwitchGear(carController.currentGear);
            lastGear = carController.currentGear;
        }

        if (lidarSensor.gameObject.activeSelf != currentPivot.gameObject.activeSelf)
            lidarSensor.gameObject.SetActive(currentPivot.gameObject.activeSelf);
    }

    private void OnSwitchGear(AutomaticGears gears)
    {
        switch(gears)
        {
            case AutomaticGears.Drive:
                currentPivot = driveLidarPivot;
                lidarSensor.transform.localPosition = driveLidarPivot.localPosition;
                lidarSensor.transform.localEulerAngles = new Vector3(0.0f, 0.0f, 0.0f);
                break;
            case AutomaticGears.Reverse:
                currentPivot = reverseLidarPivot;
                lidarSensor.transform.localPosition = reverseLidarPivot.localPosition;
                lidarSensor.transform.localEulerAngles = new Vector3(0.0f, 180.0f, 0.0f);
                break;
        }
    }
}
