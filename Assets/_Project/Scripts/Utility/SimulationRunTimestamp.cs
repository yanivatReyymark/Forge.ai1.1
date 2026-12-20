using System;

public static class SimulationRunTimestamp
{
    private static string _current;

    public static string Current => _current ??= DateTime.Now.ToString("yyyyMMdd_HHmmss");

    [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Reset() => _current = null;
}
