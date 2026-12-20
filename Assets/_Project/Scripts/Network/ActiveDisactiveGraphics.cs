using Unity.VisualScripting;
using UnityEngine;
using UnityEngine.InputSystem;

public class ActiveDisactiveGraphics : MonoBehaviour
{
    public GameObject mainCamera;

    private InputAction toggleAction;

    private void OnEnable()
    {
        toggleAction = new InputAction(type: InputActionType.Button, binding: "<Keyboard>/c");
        toggleAction.performed += OnToggle;
        toggleAction.Enable();
    }

    private void OnDisable()
    {
        toggleAction.Disable();
    }

    private void OnToggle(InputAction.CallbackContext context)
    {
        if (mainCamera != null)
        {
            mainCamera.SetActive(!mainCamera.activeSelf);
            ShowUI(mainCamera.activeSelf);
        }
    }

    private void ShowUI(bool show)
    {
        MainCanvas mainCanvas = FindAnyObjectByType<MainCanvas>(FindObjectsInactive.Include);
        if(mainCanvas != null)
            mainCanvas.gameObject.SetActive(show);

        ActiveRecorder(show);
    }

    private void ActiveRecorder(bool active)
    {
        SimulationRecorder simulationRecorder = SimulationRecorder.Instance;
        simulationRecorder.enabled = active;

        RecordingPlayer recordingPlayer = RecordingPlayer.Instance;
        recordingPlayer.enabled = active;

        ReplayModeController controller = recordingPlayer.gameObject.GetComponent<ReplayModeController>();
        controller.enabled = active;
    }
}
