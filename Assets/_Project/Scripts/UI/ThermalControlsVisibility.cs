using UnityEngine;

/// <summary>
/// Shows the two temperature sliders only while an IR camera tile is enlarged.
///
/// They are scene controls for the LWIR image - ambient temperature, and a global offset on the
/// thermal test boxes - and they are only readable against the image they change. Sitting in the
/// HUD permanently, they took a strip of the right-hand column at all times for a view that is
/// usually not on screen.
///
/// Installs itself rather than being dropped into a scene, for the reason that keeps recurring
/// here: the HUD exists once per environment scene, so anything authored by hand has to be
/// re-authored in each one and again for every environment the photogrammetry pipeline adds.
///
/// It drives the sliders' own GameObjects (AtmosphereTempBar and BoxesTempBar) rather than a
/// container. They are direct children of 'RightSide', which also holds the camera panel, the
/// sensors panel and the object list - hiding that would take the whole HUD with it.
/// </summary>
public class ThermalControlsVisibility : MonoBehaviour
{
    private AtmosphereTemperatureBarUI _atmosphere;
    private BoxesTemperatureBarUI _boxes;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (FindFirstObjectByType<ThermalControlsVisibility>(FindObjectsInactive.Include) != null) return;

        var host = new GameObject("ThermalControlsVisibility");
        host.AddComponent<ThermalControlsVisibility>();
        DontDestroyOnLoad(host);
    }

    private void OnEnable()
    {
        CameraPanelMaximizer.MaximizedChanged += Apply;
        Apply(CameraPanelMaximizer.Maximized);
    }

    private void OnDisable()
    {
        CameraPanelMaximizer.MaximizedChanged -= Apply;

        // Leave the HUD as it was found, so a scene unloading mid-enlargement cannot strand the
        // sliders hidden in the next one.
        Show(true);
    }

    /// <summary>
    /// Re-found whenever a reference has gone stale. This object survives scene loads and the
    /// sliders do not, so caching them once would silently stop working after the first
    /// environment switch.
    /// </summary>
    private void Find()
    {
        if (_atmosphere == null)
            _atmosphere = FindLive<AtmosphereTemperatureBarUI>();

        if (_boxes == null)
            _boxes = FindLive<BoxesTemperatureBarUI>();
    }

    /// <summary>
    /// The lobby's slider, not a map's. GivatNili110926 still carries its own HUD copy under its
    /// switched-off "[standalone] Canvas"; picking that one would toggle an object no-one can see.
    /// </summary>
    private static T FindLive<T>() where T : Component
    {
        T fallback = null;
        foreach (var s in FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (!s.transform.root.name.StartsWith("[standalone] ")) return s;
            fallback ??= s;
        }
        return fallback;
    }

    private void Apply(SimulationCamera maximized)
    {
        // Both IR cameras count. The boxes offset changes what either of them sees; the ambient
        // slider is LWIR-only, so on a maximized ThermalCamera it is present but inert.
        Show(maximized is LWIRCamera || maximized is ThermalCamera);
    }

    private void Show(bool visible)
    {
        Find();

        if (_atmosphere != null && _atmosphere.gameObject.activeSelf != visible)
            _atmosphere.gameObject.SetActive(visible);

        if (_boxes != null && _boxes.gameObject.activeSelf != visible)
            _boxes.gameObject.SetActive(visible);
    }

    /// <summary>
    /// The sliders start hidden, and a scene that has just loaded has no enlarged camera - but the
    /// HUD is built over several frames, so the first Apply can run before the sliders exist.
    /// </summary>
    private void Start() => Apply(CameraPanelMaximizer.Maximized);

    private const float RescanSeconds = 0.5f;
    private float _nextRescan;

    private void Update()
    {
        if (_atmosphere != null && _boxes != null) return;

        // Throttled, because a scene that simply has no temperature sliders - Givat Nili 090826,
        // Taiwan, Isfiya - never satisfies the check, and an unthrottled FindFirstObjectByType pair
        // would then run on every frame forever.
        if (Time.unscaledTime < _nextRescan) return;
        _nextRescan = Time.unscaledTime + RescanSeconds;

        Apply(CameraPanelMaximizer.Maximized);
    }
}
