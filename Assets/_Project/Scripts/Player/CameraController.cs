using UnityEngine;
using UnityEngine.InputSystem;

public class CameraController : MonoBehaviour
{
    [SerializeField] private GameObject _farCamera;
    [SerializeField] private GameObject _insideCamera;

    private bool _isFarView = true;


    private void Awake()
    {
        _isFarView = true;
        UpdateCameraView();
    }

    void OnSwitchCamera()
    {
        _isFarView = !_isFarView;
        UpdateCameraView();
    }

    private void UpdateCameraView()
    {
        _farCamera.SetActive(_isFarView);
        _insideCamera.SetActive(!_isFarView);
    }
}