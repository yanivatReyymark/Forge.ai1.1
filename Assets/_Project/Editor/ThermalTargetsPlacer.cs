using System.Globalization;
using System.Reflection;
using Realscape.Utils;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Places the IR calibration targets (ten LWIR reference boxes + two 500 C hot balls, built by
/// <see cref="ThermalBoxesSetup"/>) at a chosen point in the open map scene.
///
/// The point is either a WGS84 lat/lon - converted through the map's Georeference origin, the same
/// anchor ArduPilot's home uses (Unity x = east, z = north, origin = Georeference) - or the current
/// Scene View pivot. "Facing" is the compass heading the camera looks along when it faces the targets
/// (0 = looking north); the rows run across it, lowest emissivity on the left.
///
/// Menu: Tools > Sensors > Thermal Boxes > Place Calibration Targets...
/// </summary>
public class ThermalTargetsPlacer : EditorWindow
{
    private string _latLon = "";
    private float _facing;
    private int _originScene = -1;
    private bool _haveOrigin;
    private double _lat0, _lon0, _alt0;

    [MenuItem("Tools/Sensors/Thermal Boxes/Place Calibration Targets...")]
    private static void Open() => GetWindow<ThermalTargetsPlacer>(true, "IR calibration targets").minSize = new Vector2(420, 170);

    private void OnGUI()
    {
        Scene scene = SceneManager.GetActiveScene();
        EditorGUILayout.LabelField("Active scene", scene.name);
        // Searching every MonoBehaviour of a multi-GB map on each repaint is slow - cache per scene.
        if (scene.handle != _originScene) { _haveOrigin = TryGetOrigin(out _lat0, out _lon0, out _alt0); _originScene = scene.handle; }
        bool haveOrigin = _haveOrigin;
        double lat0 = _lat0, lon0 = _lon0, alt0 = _alt0;
        EditorGUILayout.LabelField("Georeference", haveOrigin
            ? string.Format(CultureInfo.InvariantCulture, "{0:0.000000}, {1:0.000000}", lat0, lon0)
            : "none in this scene - use the Scene View pivot");

        _latLon = EditorGUILayout.TextField(new GUIContent("Lat, Lon", "e.g. 32.7121, 35.0773 (Google Maps right-click copies this)"), _latLon);
        _facing = EditorGUILayout.Slider(new GUIContent("Facing (deg)", "Heading the camera looks along toward the targets. 0 = north, 90 = east."), _facing, 0f, 359f);

        EditorGUILayout.Space();
        using (new EditorGUI.DisabledScope(!haveOrigin))
            if (GUILayout.Button("Place at Lat, Lon"))
            {
                if (TryParse(_latLon, out double lat, out double lon))
                {
                    Vector3d enu = GeoUtils.LLAtoENU(lat, lon, alt0, lat0, lon0, alt0);
                    Place(new Vector3((float)enu.x, 0f, (float)enu.y), scene);
                }
                else Debug.LogError($"ThermalTargets: cannot read '{_latLon}' as 'lat, lon'.");
            }

        if (GUILayout.Button("Place at Scene View pivot"))
        {
            var sv = SceneView.lastActiveSceneView;
            if (sv == null) Debug.LogError("ThermalTargets: no Scene View open.");
            else Place(sv.pivot, scene);
        }
    }

    private void Place(Vector3 point, Scene scene)
    {
        // The rows are built across the facing direction, starting at the given point.
        ThermalBoxesSetup.BuildAt(point, _facing, scene);
        Selection.activeGameObject = GameObject.Find("ThermalBoxes");
        SceneView.lastActiveSceneView?.FrameSelected();
    }

    private static bool TryParse(string s, out double lat, out double lon)
    {
        lat = lon = 0;
        var parts = s.Split(new[] { ',', ' ', ';' }, System.StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2
            && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out lat)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out lon);
    }

    /// <summary>Realscape's Georeference, read by reflection (its script travels with the map, not with git).</summary>
    private static bool TryGetOrigin(out double lat, out double lon, out double alt)
    {
        lat = lon = alt = 0;
        const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        foreach (var mb in Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (mb == null || mb.GetType().Name != "Georeference") continue;
            var t = mb.GetType();
            FieldInfo a = t.GetField("originLat", F), b = t.GetField("originLon", F), c = t.GetField("originAlt", F);
            if (a == null || b == null || c == null) continue;
            lat = (double)a.GetValue(mb); lon = (double)b.GetValue(mb); alt = (double)c.GetValue(mb);
            return true;
        }
        return false;
    }
}
