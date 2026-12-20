using UnityEngine;

public class TruckNameTag : MonoBehaviour
{
    [SerializeField] private NetTruck netTruck;

    private TMPro.TMP_Text text;

    private void Start()
    {
        text = GetComponent<TMPro.TMP_Text>();
    }

    private void Update()
    {
        if (Camera.main == null)
            return;

        Transform mainCameraTransform = Camera.main.transform;
        text.transform.LookAt(text.transform.position + mainCameraTransform.forward, mainCameraTransform.up);
        text.text = netTruck.truckName.Value.ToString();
    }
}
