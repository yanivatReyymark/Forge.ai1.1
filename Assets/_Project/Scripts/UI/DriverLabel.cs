using UnityEngine;

/// <summary>
/// A large label, top-left, that says who is driving the vehicle right now: the operator at the
/// keyboard, ArduPilot, or ROS 2 /cmd_vel - and, under ArduPilot, whether it is actually moving the
/// vehicle or holding it braked. Lockstep makes the keyboard silently ineffective, so this must
/// never be left to inference.
///
/// Shown only once a vehicle exists (not in the lobby). Stacks under the F8 panel when that is open;
/// the ArduPilot detail panel stacks under this one via <see cref="Bottom"/>.
/// </summary>
public class DriverLabel : MonoBehaviour
{
    /// <summary>Screen y just below the label (10 when it is not shown).</summary>
    public static float Bottom { get; private set; } = 10f;

    private GameObject _vehicle;
    private float _nextSearch;
    private GUIStyle _style, _textStyle;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        Bottom = 10f;
        if (FindFirstObjectByType<DriverLabel>(FindObjectsInactive.Include) != null) return;
        var host = new GameObject("DriverLabel");
        DontDestroyOnLoad(host);
        host.AddComponent<DriverLabel>();
    }

    private void Update()
    {
        if (_vehicle == null && Time.unscaledTime >= _nextSearch)
        {
            _vehicle = VehicleTeleporter.FindDrivenVehicle();
            _nextSearch = Time.unscaledTime + 0.5f;
        }
        if (_vehicle == null) Bottom = 10f;
    }

    private void OnGUI()
    {
        UiScale.Apply();
        if (_vehicle == null) return;
        if (SimulationMode.Instance != null && SimulationMode.Instance.IsReplayMode) { Bottom = 10f; return; }

        Describe(out string text, out Color colour);

        if (_style == null)
        {
            _style = new GUIStyle(GUI.skin.box)
            {
                alignment = TextAnchor.MiddleLeft, fontSize = 26, fontStyle = FontStyle.Bold, richText = true,
                wordWrap = false, padding = new RectOffset(14, 14, 8, 8),
            };
            _textStyle = new GUIStyle(_style) { normal = { background = null } };
        }

        var content = new GUIContent(text);
        Vector2 size = _style.CalcSize(content);
        float y = Ros2Monitor.Visible ? Ros2Monitor.PanelBottom + 6f : 10f;
        var rect = new Rect(10f, y, Mathf.Max(size.x, 360f), size.y);

        // A coloured bar on the left edge, so the state reads at a glance even without the text.
        Color old = GUI.color;
        GUI.Box(rect, GUIContent.none, _style);
        GUI.color = colour;
        GUI.DrawTexture(new Rect(rect.x, rect.y, 8f, rect.height), Texture2D.whiteTexture);
        GUI.color = old;
        GUI.Label(new Rect(rect.x + 6f, rect.y, rect.width, rect.height), content, _textStyle);

        Bottom = rect.yMax;
    }

    private static void Describe(out string text, out Color colour)
    {
        switch (ArduPilotBridge.State)
        {
            case ArduPilotBridge.Control.Driving:
                text = Paint("ARDUPILOT IS DRIVING", "#60ff60") + "   <size=16>F6 to drive yourself</size>";
                colour = new Color(0.38f, 1f, 0.38f); return;
            case ArduPilotBridge.Control.Manual:
                text = Paint("YOU ARE DRIVING", "#ffffff") + "   <size=16>keyboard - ArduPilot standing by, F6 hands back</size>";
                colour = new Color(0.35f, 0.65f, 1f); return;
            case ArduPilotBridge.Control.HoldingOperator:
                text = Paint("ARDUPILOT IN CONTROL", "#ffb040") + "   <size=16>holding - F7 lets it drive, F6 to drive yourself</size>";
                colour = new Color(1f, 0.69f, 0.25f); return;
            case ArduPilotBridge.Control.HoldingDisarmed:
                text = Paint("ARDUPILOT IN CONTROL", "#ffb040") + "   <size=16>holding - ArduPilot is disarmed</size>";
                colour = new Color(1f, 0.69f, 0.25f); return;
            case ArduPilotBridge.Control.Stopping:
                text = Paint("STOPPING", "#ffb040") + "   <size=16>ArduPilot disconnected - keyboard takes over at rest</size>";
                colour = new Color(1f, 0.69f, 0.25f); return;
            case ArduPilotBridge.Control.Paused:
                text = Paint("PAUSED - NOBODY IS DRIVING", "#ff5050") + "   <size=16>fault - see Resume below</size>";
                colour = new Color(1f, 0.31f, 0.31f); return;
        }

        if (Ros2CmdVelDriver.InControl)
        {
            text = Paint("ROS 2 /cmd_vel IS DRIVING", "#c890ff");
            colour = new Color(0.78f, 0.56f, 1f); return;
        }

        text = Paint("YOU ARE DRIVING", "#ffffff") + "   <size=16>keyboard" +
               (ArduPilotBridge.State == ArduPilotBridge.Control.Listening ? " - ArduPilot not connected"
                : ArduPilotBridge.State == ArduPilotBridge.Control.Off ? " - F6 starts ArduPilot" : "") + "</size>";
        colour = new Color(0.35f, 0.65f, 1f);
    }

    private static string Paint(string s, string hex) => $"<color={hex}>{s}</color>";
}
