using UnityEngine;

public class CameraPanelsList : MonoBehaviour
{
    [SerializeField] public CameraUI SegmentationCam;
    [SerializeField] public CameraUI NirCam;
    [SerializeField] public CameraUI FrontVisCam;
    [SerializeField] public CameraUI ThermalCam;
    [SerializeField] public CameraUI LeftVisCam;
    [SerializeField] public CameraUI BackVisCam;
    [SerializeField] public CameraUI RightVisCam;

    private void Awake()
    {
        if (!TryGetComponent<CameraPanelMaximizer>(out _))
            gameObject.AddComponent<CameraPanelMaximizer>();
    }
}
