using System.Text;
using UnityEngine;
using TMPro;

public class SensorsPanelUI : MonoBehaviour
{
    [Header("UI References")]
    [SerializeField] private TextMeshProUGUI _sensorsText;

    [Header("Sensors")]
    [SerializeField] public Transform _sensorsRoot;

    private ISensor[] _sensors;
    private readonly StringBuilder _sb = new();


    private void Update()
    {
        if (_sensorsRoot == null)
            return;

        if(_sensors == null)
            _sensors = _sensorsRoot.GetComponentsInChildren<ISensor>();
        
        UpdateDisplay();
    }

    private void UpdateDisplay()
    {
        if (SimulationMode.Instance.IsReplayMode)
            UpdateReplayDisplay();
        else
            UpdateLiveDisplay();
    }

    private void UpdateLiveDisplay()
    {
        _sb.Clear();
        int i = 0;

        while (i < _sensors.Length)
        {
            var sensor = _sensors[i];
            string sensorType = sensor.SensorType;

            // Count how many consecutive sensors share the same type
            int groupEnd = i + 1;
            while (groupEnd < _sensors.Length && _sensors[groupEnd].SensorType == sensorType)
                groupEnd++;

            int groupSize = groupEnd - i;

            if (groupSize == 1)
            {
                string line = $"<b>{sensor.SensorName} ({sensorType})</b>\n{sensor.GetStateDisplay()}";
                if (!sensor.IsActive)
                    line = $"<color=red>{line}</color>";
                _sb.AppendLine(line);
            }
            else
            {
                string suffix = FindCommonSuffix(i, groupEnd);
                _sb.AppendLine($"<b>{sensorType}s</b>");

                for (int j = i; j < groupEnd; j++)
                {
                    var s = _sensors[j];
                    string shortName = StripSuffix(s.SensorName, suffix);
                    string line = $"  {shortName}  {s.GetStateDisplay()}";
                    if (!s.IsActive)
                        line = $"<color=red>{line}</color>";
                    _sb.AppendLine(line);
                }
            }

            _sb.AppendLine();
            i = groupEnd;
        }

        _sensorsText.text = _sb.ToString();
    }

    private void UpdateReplayDisplay()
    {
        var currentFrame = RecordingPlayer.Instance.CurrentFrame;
        if (currentFrame == null)
            return;

        _sb.Clear();
        var sensors = currentFrame.Value.Sensors;
        int i = 0;

        while (i < sensors.Length)
        {
            string sensorType = sensors[i].SensorType;

            int groupEnd = i + 1;
            while (groupEnd < sensors.Length && sensors[groupEnd].SensorType == sensorType)
                groupEnd++;

            int groupSize = groupEnd - i;

            if (groupSize == 1)
            {
                _sb.AppendLine($"<b>{sensors[i].SensorName} ({sensorType})</b>");
                _sb.AppendLine(sensors[i].DisplayValue);
            }
            else
            {
                string suffix = FindCommonSuffixSnapshots(sensors, i, groupEnd);
                _sb.AppendLine($"<b>{sensorType}s</b>");

                for (int j = i; j < groupEnd; j++)
                {
                    string shortName = StripSuffix(sensors[j].SensorName, suffix);
                    _sb.AppendLine($"  {shortName}  {sensors[j].DisplayValue}");
                }
            }

            _sb.AppendLine();
            i = groupEnd;
        }

        _sensorsText.text = _sb.ToString();
    }

    private string FindCommonSuffix(int start, int end)
    {
        string first = _sensors[start].SensorName;
        string suffix = first;

        for (int i = start + 1; i < end; i++)
        {
            suffix = CommonSuffix(suffix, _sensors[i].SensorName);
            if (suffix.Length == 0) return "";
        }

        return suffix.Length < first.Length ? suffix : "";
    }

    private static string FindCommonSuffixSnapshots(SensorSnapshot[] sensors, int start, int end)
    {
        string first = sensors[start].SensorName ?? "";
        string suffix = first;

        for (int i = start + 1; i < end; i++)
        {
            suffix = CommonSuffix(suffix, sensors[i].SensorName ?? "");
            if (suffix.Length == 0) return "";
        }

        return suffix.Length < first.Length ? suffix : "";
    }

    private static string CommonSuffix(string a, string b)
    {
        int ia = a.Length - 1, ib = b.Length - 1;
        while (ia >= 0 && ib >= 0 && a[ia] == b[ib])
        {
            ia--;
            ib--;
        }
        return a[(ia + 1)..];
    }

    private static string StripSuffix(string name, string suffix)
    {
        if (suffix.Length > 0 && name.EndsWith(suffix))
            return name[..^suffix.Length];
        return name;
    }
}
