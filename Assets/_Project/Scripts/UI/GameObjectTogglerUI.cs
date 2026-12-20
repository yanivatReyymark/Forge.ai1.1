using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class GameObjectTogglerUI : MonoBehaviour
{
    [SerializeField] private TMP_Text _label;
    [SerializeField] private Toggle _toggle;

    private GameObject _target;

    public void Initialize(GameObject target)
    {
        _target = target;
        _label.text = target.name;
        _toggle.onValueChanged.AddListener(OnToggleChanged);
    }

    /// <summary>
    /// The row outlives the thing it toggles.
    ///
    /// The target is a scene object the panel was built against, and plenty of them are destroyed
    /// while the panel is still up - the vehicle and its sensors are spawned and despawned by
    /// Netcode, and an environment switch tears down the whole scene. The row kept polling the
    /// destroyed object and threw MissingReferenceException every frame. With Error Pause on that
    /// also pauses play mode, which is indistinguishable from the UI freezing.
    ///
    /// Comparing against null is what catches this: Unity overloads == so a destroyed object
    /// compares equal to null even though the C# reference is still there.
    /// </summary>
    private void Update()
    {
        if (_target == null)
        {
            gameObject.SetActive(false);
            return;
        }

        _toggle.SetIsOnWithoutNotify(_target.activeSelf);
    }

    private void OnToggleChanged(bool isOn)
    {
        if (_target == null) return;

        _target.SetActive(isOn);
    }

    private void OnDestroy()
    {
        _toggle.onValueChanged.RemoveListener(OnToggleChanged);
    }
}
