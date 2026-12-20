using TMPro;
using UnityEngine;
using UnityEngine.UI;

[RequireComponent(typeof(RawImage))]
public class CameraUI : MonoBehaviour
{
    [SerializeField] public SimulationCamera _camera;
    [SerializeField] private TextMeshProUGUI _labelText;

    private RawImage _image;

    private void Start()
    {
        _image = GetComponent<RawImage>();
    }

    private void Update()
    {
        if (_camera == null)
            return;

        if (_camera.isActiveAndEnabled)
        {
            _image.texture = _camera.RenderTexture;
            _image.color = Color.white;
        }
        else
        {
            _image.texture = null;
            _image.color = Color.black;
        }
        string camName = _camera.name;
        if (camName.EndsWith("Cam"))
            camName = camName.Substring(0, camName.Length - 3);
        _labelText.text = $"{camName} ({_camera.ActualFps} FPS)";
    }
}
