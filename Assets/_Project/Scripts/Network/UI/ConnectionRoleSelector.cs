using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Shows which of Host / Client / Viewer is selected on the entry screen.
///
/// The three options are a choice, not three actions - <see cref="NetworkUIController.OnClickLaunch"/>
/// is what connects. This component owns nothing but the appearance: it listens for the controller's
/// role change and repaints the option cards.
///
/// Arrays are indexed by <see cref="NetworkUIController.ConnectionRole"/>, so element 0 is Host,
/// 1 is Client, 2 is Viewer. The entry screen builder wires them in that order.
/// </summary>
public class ConnectionRoleSelector : MonoBehaviour
{
    [SerializeField] private NetworkUIController controller;

    [Header("Option cards, in role order: Host, Client, Viewer")]
    [Tooltip("The card's outer Image, which reads as its border - the fill is a child underneath.")]
    [SerializeField] private Image[] cards;
    [SerializeField] private Image[] icons;
    [SerializeField] private TMP_Text[] labels;

    [Header("Colours")]
    [SerializeField] private Color cardIdle = new Color(0.141f, 0.220f, 0.290f, 1f);
    [SerializeField] private Color cardSelected = new Color(0.349f, 0.800f, 0.980f, 1f);
    [SerializeField] private Color contentIdle = new Color(0.62f, 0.71f, 0.78f, 1f);
    [SerializeField] private Color contentSelected = new Color(0.349f, 0.800f, 0.980f, 1f);

    private void Awake()
    {
        if (controller == null)
            controller = GetComponentInParent<NetworkUIController>();
    }

    private void OnEnable()
    {
        if (controller == null) return;
        controller.RoleChanged += Repaint;
        Repaint(controller.SelectedRole);
    }

    private void OnDisable()
    {
        if (controller != null)
            controller.RoleChanged -= Repaint;
    }

    private void Repaint(NetworkUIController.ConnectionRole role)
    {
        int selected = (int)role;

        for (int i = 0; i < cards.Length; i++)
        {
            bool on = i == selected;

            if (cards[i] != null)
                cards[i].color = on ? cardSelected : cardIdle;

            if (i < icons.Length && icons[i] != null)
                icons[i].color = on ? contentSelected : contentIdle;

            if (i < labels.Length && labels[i] != null)
                labels[i].color = on ? contentSelected : contentIdle;
        }
    }
}
