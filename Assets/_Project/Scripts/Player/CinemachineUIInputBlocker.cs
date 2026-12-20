using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.EventSystems;

[RequireComponent(typeof(CinemachineInputAxisController))]
public class CinemachineUIInputBlocker : MonoBehaviour
{
    private CinemachineInputAxisController _inputController;

    private void Awake()
    {
        _inputController = GetComponent<CinemachineInputAxisController>();
    }

    private void Update()
    {
        // This runs every frame, so it is also what overrules anything that disabled the controller
        // from outside. CameraInputGate is how an outside caller gets a say - see TeleportOverlay,
        // which needs the pointer to aim rather than to orbit.
        if (CameraInputGate.Suppressed)
        {
            _inputController.enabled = false;
            return;
        }

        _inputController.enabled = EventSystem.current == null || !EventSystem.current.IsPointerOverGameObject();
    }
}
