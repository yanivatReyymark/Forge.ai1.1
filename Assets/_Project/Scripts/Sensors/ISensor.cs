public interface ISensor
{
    string SensorType { get; }
    string SensorName { get; }
    bool IsActive { get; }
    string GetStateDisplay();
}
