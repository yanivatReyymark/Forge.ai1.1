using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The "Debug" toggle's sensor frustums and labels, drawn as a screen overlay.
///
/// Each frustum is projected through the camera that shows the main view and drawn with IMGUI, so
/// it lands exactly where that camera puts the sensor - viewport rect, camera-relative rendering
/// and all. It replaces ALINE's in-game drawing, which under HDRP drew the frustums several metres
/// away from the sensors in the main view (the sensors themselves were where they belong).
///
/// Callers queue a frustum every frame from Update (<see cref="SimulationCamera.DrawFrustum"/>);
/// what was not queued this frame is not drawn.
/// </summary>
public class DebugFrustumOverlay : MonoBehaviour
{
    private struct Item
    {
        public Vector3 origin;
        public Vector3 c0, c1, c2, c3;
        public string label;
        public int frame;
    }

    private static readonly List<Item> Items = new();
    private static DebugFrustumOverlay _instance;
    private GUIStyle _labelStyle;

    private static readonly Color LineColour = new Color(1f, 1f, 1f, 0.85f);
    private const float LineWidth = 1.5f;

    public static void Queue(Vector3 origin, Vector3[] corners, string label)
    {
        if (_instance == null)
        {
            var host = new GameObject("DebugFrustumOverlay");
            DontDestroyOnLoad(host);
            _instance = host.AddComponent<DebugFrustumOverlay>();
        }

        int frame = Time.frameCount;
        if (Items.Count > 0 && Items[0].frame != frame) Items.Clear();
        Items.Add(new Item { origin = origin, c0 = corners[0], c1 = corners[1], c2 = corners[2], c3 = corners[3], label = label, frame = frame });
    }

    private void OnGUI()
    {
        if (Event.current.type != EventType.Repaint || Items.Count == 0) return;
        GUI.matrix = Matrix4x4.identity;     // screen pixels: the points come from WorldToScreenPoint
        if (Items[0].frame != Time.frameCount) { Items.Clear(); return; }

        Camera view = MainView();
        if (view == null) return;

        if (_labelStyle == null)
            _labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, fontStyle = FontStyle.Bold, normal = { textColor = Color.white } };

        // Clip to the main view's own rectangle, so lines never run over the camera tiles.
        Rect px = view.pixelRect;
        var clip = new Rect(px.x, Screen.height - px.yMax, px.width, px.height);
        GUI.BeginClip(clip);
        Color old = GUI.color;
        foreach (var it in Items)
        {
            Segment(view, clip, it.origin, it.c0); Segment(view, clip, it.origin, it.c1);
            Segment(view, clip, it.origin, it.c2); Segment(view, clip, it.origin, it.c3);
            Segment(view, clip, it.c0, it.c1); Segment(view, clip, it.c1, it.c2);
            Segment(view, clip, it.c2, it.c3); Segment(view, clip, it.c3, it.c0);

            if (ToGui(view, clip, it.origin, out Vector2 o))
            {
                GUI.color = Color.white;
                GUI.Label(new Rect(o.x + 4f, o.y - 9f, 200f, 20f), it.label, _labelStyle);
            }
        }
        GUI.color = old;
        GUI.EndClip();
    }

    /// <summary>The camera drawing the main view: the MainCamera, else the deepest on-screen camera.</summary>
    private static Camera MainView()
    {
        Camera main = Camera.main;
        if (main != null && main.isActiveAndEnabled && main.targetTexture == null) return main;

        Camera best = null;
        foreach (var c in Camera.allCameras)
            if (c.targetTexture == null && (best == null || c.depth > best.depth)) best = c;
        return best;
    }

    private static bool ToGui(Camera cam, Rect clip, Vector3 world, out Vector2 gui)
    {
        Vector3 s = cam.WorldToScreenPoint(world);
        gui = new Vector2(s.x - clip.x, Screen.height - s.y - clip.y);
        return s.z > cam.nearClipPlane;
    }

    /// <summary>One line, clipped against the near plane so a point behind the camera cannot flip across the screen.</summary>
    private static void Segment(Camera cam, Rect clip, Vector3 a, Vector3 b)
    {
        Transform t = cam.transform;
        float near = cam.nearClipPlane + 0.01f;
        float za = Vector3.Dot(a - t.position, t.forward);
        float zb = Vector3.Dot(b - t.position, t.forward);
        if (za < near && zb < near) return;
        if (za < near) a = Vector3.Lerp(a, b, (near - za) / (zb - za));
        else if (zb < near) b = Vector3.Lerp(b, a, (near - zb) / (za - zb));

        ToGui(cam, clip, a, out Vector2 pa);
        ToGui(cam, clip, b, out Vector2 pb);
        Line(pa, pb);
    }

    private static void Line(Vector2 a, Vector2 b)
    {
        Vector2 d = b - a;
        float len = d.magnitude;
        if (len < 0.5f || len > 20000f) return;
        Matrix4x4 m = GUI.matrix;
        GUI.color = LineColour;
        GUIUtility.RotateAroundPivot(Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg, a);
        GUI.DrawTexture(new Rect(a.x, a.y - LineWidth * 0.5f, len, LineWidth), Texture2D.whiteTexture);
        GUI.matrix = m;
    }
}
