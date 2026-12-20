using Ezereal;
using System.Collections;
using System.ComponentModel;
using System.Linq;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

public class NetworkUIController : MonoBehaviour
{
    [Header("UI Panel")]
    [SerializeField] private GameObject panel;
    [SerializeField] private GameObject uiCanvas;
    [SerializeField] private GameObject exeptionPanel;
    [SerializeField] private GameObject connectionOverlayPanel;

    [Header("Optional IP Input")]
    [SerializeField] private string ipAddress = "127.0.0.1";


    [Header("Vehicle Selection")]
    [Tooltip("Player prefabs offered in the dropdown. Each one must also be registered in DefaultNetworkPrefabs.asset. " +
             "Leave empty to keep whatever Player Prefab is assigned on the NetworkManager.")]
    [SerializeField] private GameObject[] vehiclePrefabs;
    [SerializeField] private TMPro.TMP_Dropdown vehicleDropdown;

    [Header("Start Position")]
    [Tooltip("Pre-filled from this scene's Vehicle Spawn Point and editable. Leave them alone to " +
             "start where the scene says; clear any one of them to fall back to the spawn point.")]
    [SerializeField] private TMPro.TMP_InputField startXField;
    [SerializeField] private TMPro.TMP_InputField startYField;
    [SerializeField] private TMPro.TMP_InputField startZField;

    [Header("Environment Selection")]
    [Tooltip("Lists every map scene under Assets/Scenes except the lobby. Picking one only selects " +
             "it; Launch loads it additively next to the lobby before the session starts.")]
    [SerializeField] private TMPro.TMP_Dropdown environmentDropdown;

    [Header("Others")]
    public string truckName;

    /// <summary>How this instance joins the session. Chosen on the entry screen before launching.</summary>
    public enum ConnectionRole { Host = 0, Client = 1, Viewer = 2 }

    [Header("Connect As")]
    [Tooltip("Which role Launch will use. The entry screen sets this from the Connect As buttons.")]
    [SerializeField] private ConnectionRole selectedRole = ConnectionRole.Host;

    /// <summary>Raised when the operator picks a different role, so the UI can show which is active.</summary>
    public event System.Action<ConnectionRole> RoleChanged;

    public ConnectionRole SelectedRole => selectedRole;

    private TMPro.TMP_Text exeptionText;
    private bool isViewer = false;
    private bool isConnected = false;
    private Coroutine timeoutCoroutine;
    private int selectedVehicle;
    private int selectedEnvironment = -1;
    private bool launching;

    private const string LastMapPref = "Forge.LastMap";

    /// <summary>
    /// True when this entry screen lives in the lobby, which owns the rig and loads maps on Launch.
    /// False for an environment scene that still carries its own rig and was opened directly -
    /// that one launches in place, as every scene did before the lobby existed.
    /// </summary>
    private bool InLobby => EnvironmentCatalog.IsLobby(gameObject.scene.name);

    private void Awake()
    {
        // Make sure panel is visible at start
        panel.SetActive(true);
    }
    private void Start()
    {
        exeptionText = exeptionPanel.transform.Find("Text")?.GetComponent<TMPro.TMP_Text>();

        SetupVehicleDropdown();
        SetupEnvironmentDropdown();
        SetupStartPosition();

        RegisterWithNetworkManager();
    }

    /// <summary>
    /// Defensive registration.
    ///
    /// ConnectionApprovalCallback is a single-delegate property that throws if something is already
    /// registered, and the events double-subscribe if this runs twice against the same manager.
    /// Both happen when a NetworkManager survives a scene load and the incoming scene brings its
    /// own controller - the throw then aborts the rest of Start() and leaves the entry screen
    /// half-initialised. EnvironmentCatalog retires the old manager before switching, so this
    /// should not trigger; it is here so that if it ever does, the screen still works.
    /// </summary>
    private void RegisterWithNetworkManager()
    {
        var manager = NetworkManager.Singleton;
        if (manager == null)
        {
            Debug.LogError("[NetworkUIController] No NetworkManager in the scene - Launch will not work.");
            return;
        }

        manager.OnClientConnectedCallback -= OnClientConnected;
        manager.OnClientConnectedCallback += OnClientConnected;
        manager.OnClientDisconnectCallback -= OnClientDisconnected;
        manager.OnClientDisconnectCallback += OnClientDisconnected;

        if (manager.ConnectionApprovalCallback == null)
            manager.ConnectionApprovalCallback = ApprovalCheck;
        else if (manager.ConnectionApprovalCallback.Target as Object != this)
            Debug.LogWarning("[NetworkUIController] A ConnectionApprovalCallback was already registered " +
                             "on this NetworkManager - leaving it in place. This usually means a manager " +
                             "survived a scene load.");
    }

    private void OnClientConnected(ulong clientId)
    {
        if (clientId != NetworkManager.Singleton.LocalClientId)
            return;

        isConnected = true;

        if (timeoutCoroutine != null)
            StopCoroutine(timeoutCoroutine);

        if (isViewer) // Viewer Client
            StartCoroutine(SetupViewer());
        else //Simulation Node Client connected
        {
            HidePanel();
            DisableMaterialChangers();
            BuildWindowChanger.SetTitle(Application.productName + "[" + Application.version + "] Simulation Node Client");
        }
    }

    private void OnClientDisconnected(ulong clientId)
    {
        /*
        if (clientId != NetworkManager.Singleton.LocalClientId)
            return;

        if (!isConnected)
        {
            // Failed to connect
            exeptionPanel.gameObject.SetActive(true);
            exeptionText.text = "Connection failed or timed out";
            connectionOverlayPanel.SetActive(false);
        }
        else
        {
            Debug.Log("Disconnected after connection");
        }
         */
    }

    private void ApprovalCheck(NetworkManager.ConnectionApprovalRequest request, NetworkManager.ConnectionApprovalResponse response)
    {
        // Decode client type
        string clientType = System.Text.Encoding.UTF8.GetString(request.Payload);

        if (clientType == "viewer")
        {
            // Viewer: do not spawn a player prefab
            response.CreatePlayerObject = false;
        }
        else
        {
            // Regular player: spawn player prefab
            response.CreatePlayerObject = true;
        }

        response.Approved = true; // allow the connection
    }

    private IEnumerator ConnectionTimeout(float timeout = 5.0f)
    {
        yield return new WaitForSeconds(timeout);

        if (!isConnected)
        {
            exeptionPanel.gameObject.SetActive(true);
            exeptionText.text = "Connection timeout";
            connectionOverlayPanel.SetActive(false);

            NetworkManager.Singleton.Shutdown();
        }
    }

    public void OnClickHost()
    {
        byte[] payload = System.Text.Encoding.UTF8.GetBytes("player"); // Indicate this client is a player
        NetworkManager.Singleton.NetworkConfig.ConnectionData = payload;

        ApplySelectedVehicle();
        ApplyStartPosition();

        // StartHost returns false when the transport could not start - almost always because
        // another process still holds UDP 7777 (a running build, a second Editor, or a host that
        // was shut down a moment ago and has not released the socket yet).
        //
        // The panel used to be hidden regardless. The result was a black viewport reading
        // "No cameras rendering" with no entry screen to go back to, because nothing had spawned:
        // the one visible symptom of a failed launch was the opposite of what it looked like, which
        // is a UI bug rather than a networking one. Keep the screen up and say what happened.
        if (!NetworkManager.Singleton.StartHost())
        {
            ShowLaunchFailure(
                "Could not start the host.\n\n" +
                "UDP port 7777 is already in use - usually a Forge.ai build still running, a " +
                "second Editor, or a previous host that has not released the socket yet.\n\n" +
                "Close the other instance and press Launch again.");
            return;
        }

        HidePanel();

        DisableMaterialChangers(); //Disable material changer mechanizem becouse this scripts called a lot and resume lot of resources

        BuildWindowChanger.SetTitle(Application.productName + "[" + Application.version + "] Host(Server + One Simulation Node)");
    }

    /// <summary>
    /// Leaves the entry screen up and reports why the launch did not happen. Without this a failed
    /// launch is indistinguishable from a successful one that rendered nothing.
    /// </summary>
    private void ShowLaunchFailure(string message)
    {
        Debug.LogError("[NetworkUIController] " + message.Replace("\n\n", " "));

        SetOverlay(false, null);

        if (exeptionPanel == null || exeptionText == null) return;
        exeptionPanel.SetActive(true);
        exeptionText.text = message;
    }

    public void OnClickClient()
    {
        // Optional: set IP address
        var transport = NetworkManager.Singleton.GetComponent<UnityTransport>();
        transport.ConnectionData.Address = ipAddress;

        byte[] payload = System.Text.Encoding.UTF8.GetBytes("player"); // Indicate this client is a player
        NetworkManager.Singleton.NetworkConfig.ConnectionData = payload;

        isViewer = false;
        isConnected = false;
        ApplySelectedVehicle();
        ApplyStartPosition();

        if (!NetworkManager.Singleton.StartClient()) //with player prefab
        {
            ShowLaunchFailure($"Could not start the client.\n\nThe transport refused to start " +
                              $"against {ipAddress}. Check the address and that a host is running.");
            return;
        }

        timeoutCoroutine = StartCoroutine(ConnectionTimeout());
        connectionOverlayPanel.SetActive(true);
    }

    public void OnClickViewer()
    {
        var transport = NetworkManager.Singleton.GetComponent<UnityTransport>();
        transport.ConnectionData.Address = ipAddress;

        byte[] payload = System.Text.Encoding.UTF8.GetBytes("viewer"); // Indicate this client is a viewer
        NetworkManager.Singleton.NetworkConfig.ConnectionData = payload;

        isViewer = true;
        isConnected = false;
        NetworkManager.Singleton.StartClient();

        timeoutCoroutine = StartCoroutine(ConnectionTimeout());
        connectionOverlayPanel.SetActive(true);
    }
    private IEnumerator SetupViewer(float timeoutSeconds = 3.0f)
    {
        NetTruck target = null;
        float elapsed = 0f;

        while (target == null && elapsed < timeoutSeconds)
        {
            target = NetTruck.FindTruckByName(truckName);
            elapsed += Time.deltaTime;
            yield return null; // wait next frame
        }

        if (target == null)
        {
            // Show exeption text
            exeptionPanel.gameObject.SetActive(true);
            exeptionText.text = "Truck '" + truckName + "' not found";
            connectionOverlayPanel.SetActive(false);

            if (NetworkManager.Singleton.IsClient)
                NetworkManager.Singleton.Shutdown();

            yield break;
        }

        var setup = target.GetComponent<TruckNetworkSetup>();
        setup.Assign(true);

        BuildWindowChanger.SetTitle(Application.productName + "[" + Application.version + "] Viewer Client(Connected To " + truckName + ")");

        /*
        SimulationRecorder simulationRecorder = FindAnyObjectByType<SimulationRecorder>();
        if (simulationRecorder != null)
            simulationRecorder.PreperClientRecording(target.GetComponent<NetworkObject>().OwnerClientId);
        */

        HidePanel();
    }

    /// <summary>
    /// Fills the dropdown from <see cref="vehiclePrefabs"/> so the option labels never drift
    /// from the actual prefabs. Does nothing when either reference is missing.
    /// </summary>
    private void SetupVehicleDropdown()
    {
        if (vehicleDropdown == null || vehiclePrefabs == null || vehiclePrefabs.Length == 0)
            return;

        var options = new System.Collections.Generic.List<string>();
        foreach (GameObject prefab in vehiclePrefabs)
            options.Add(prefab != null ? prefab.name : "(missing)");

        vehicleDropdown.ClearOptions();
        vehicleDropdown.AddOptions(options);

        // Start on whichever prefab the NetworkManager is already configured with, so the
        // dropdown reflects reality instead of silently overriding it.
        GameObject current = NetworkManager.Singleton.NetworkConfig.PlayerPrefab;
        selectedVehicle = System.Array.IndexOf(vehiclePrefabs, current);
        if (selectedVehicle < 0)
            selectedVehicle = 0;

        vehicleDropdown.SetValueWithoutNotify(selectedVehicle);
        vehicleDropdown.onValueChanged.AddListener(OnSelectVehicle);
    }

    public void OnSelectVehicle(int index)
    {
        selectedVehicle = index;
    }

    // ---------------------------------------------------------------------------------------
    // Start position
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Shows the scene's own spawn coordinate as the starting value, so the operator is editing a
    /// real position rather than filling three empty boxes. The scene is the source of truth: any
    /// coordinate typed for a previous environment is dropped here, because the entry screen is
    /// rebuilt on every scene load and the numbers would otherwise belong to a different map.
    /// </summary>
    private void SetupStartPosition()
    {
        VehicleSpawnPoint.ClearPositionOverride();

        if (startXField == null || startYField == null || startZField == null)
            return;

        // In the lobby no map is loaded yet, so there is no spawn point to show. Empty fields mean
        // "the map's own spawn point"; typing a coordinate overrides it.
        if (InLobby)
        {
            startXField.SetTextWithoutNotify("");
            startYField.SetTextWithoutNotify("");
            startZField.SetTextWithoutNotify("");
            return;
        }

        var spawn = VehicleSpawnPoint.Find();
        if (spawn == null)
        {
            Debug.LogWarning($"[NetworkUIController] No VehicleSpawnPoint in '{gameObject.scene.name}' - " +
                             "the start position fields start empty. Run Tools > Scene > Place Spawn On Road.");
            return;
        }

        Vector3 p = spawn.transform.position;
        startXField.SetTextWithoutNotify(p.x.ToString("0.##"));
        startYField.SetTextWithoutNotify(p.y.ToString("0.##"));
        startZField.SetTextWithoutNotify(p.z.ToString("0.##"));
    }

    /// <summary>
    /// Reads the three fields into the override that <see cref="TruckNetworkSetup"/> consults when
    /// the vehicle spawns. Called just before the session starts, not on every keystroke, so a
    /// half-typed number is never briefly live.
    ///
    /// Anything unparseable clears the override rather than guessing: starting at the scene's own
    /// spawn point is a sane outcome, dropping the vehicle at a coordinate built from a typo is not.
    /// </summary>
    private void ApplyStartPosition()
    {
        VehicleSpawnPoint.ClearPositionOverride();

        if (startXField == null || startYField == null || startZField == null)
            return;

        // All three left empty is the normal lobby case: start at the map's spawn point.
        if (string.IsNullOrWhiteSpace(startXField.text) &&
            string.IsNullOrWhiteSpace(startYField.text) &&
            string.IsNullOrWhiteSpace(startZField.text))
            return;

        if (!TryParse(startXField.text, out float x) ||
            !TryParse(startYField.text, out float y) ||
            !TryParse(startZField.text, out float z))
        {
            var spawn = VehicleSpawnPoint.Find();
            if (spawn != null)
                Debug.LogWarning("[NetworkUIController] Start position is incomplete or not a number - " +
                                 $"starting at the scene's spawn point {spawn.transform.position} instead.");
            return;
        }

        var typed = new Vector3(x, y, z);

        // Only an actual edit counts as an override; matching the spawn point leaves the scene in
        // charge, so the spawn point's own rotation and its ground correction both still apply.
        var point = VehicleSpawnPoint.Find();
        if (point != null && Vector3.Distance(point.transform.position, typed) < 0.01f)
            return;

        VehicleSpawnPoint.SetPositionOverride(typed);
        Debug.Log($"[NetworkUIController] Start position overridden to {typed}.");
    }

    /// <summary>
    /// Invariant culture, deliberately. The operator may be on a locale whose decimal separator is
    /// a comma, but the numbers shown in the fields are written by ToString("0.##") with a dot, so
    /// parsing them back under the current culture would fail on the values this screen itself put
    /// there.
    /// </summary>
    private static bool TryParse(string text, out float value)
    {
        return float.TryParse(text, System.Globalization.NumberStyles.Float,
                              System.Globalization.CultureInfo.InvariantCulture, out value);
    }

    /// <summary>
    /// Lists the maps found under Assets/Scenes and preselects the one used last time. Choosing
    /// only selects - nothing is loaded until Launch, so browsing the list costs nothing.
    ///
    /// Outside the lobby (an environment scene opened directly) the environment is the scene we
    /// are in, so the dropdown just shows it and is locked.
    /// </summary>
    private void SetupEnvironmentDropdown()
    {
        EnvironmentCatalog.Refresh();
        var maps = EnvironmentCatalog.Environments;

        if (environmentDropdown == null)
        {
            selectedEnvironment = maps.Count > 0 ? 0 : -1;
            return;
        }

        environmentDropdown.onValueChanged.RemoveListener(OnSelectEnvironment);
        environmentDropdown.ClearOptions();

        if (!InLobby)
        {
            environmentDropdown.AddOptions(new System.Collections.Generic.List<string> { gameObject.scene.name });
            environmentDropdown.interactable = false;
            return;
        }

        if (maps.Count == 0)
        {
            environmentDropdown.AddOptions(new System.Collections.Generic.List<string>
                { $"(no maps in {EnvironmentCatalog.MapsFolder})" });
            environmentDropdown.interactable = false;
            selectedEnvironment = -1;
            Debug.LogWarning($"[NetworkUIController] No map scenes under {EnvironmentCatalog.MapsFolder}. " +
                             "Maps are local-only (not in git) - copy one in to launch.");
            return;
        }

        environmentDropdown.AddOptions(EnvironmentCatalog.DisplayNames.ToList());
        environmentDropdown.interactable = true;

        int last = EnvironmentCatalog.IndexOf(PlayerPrefs.GetString(LastMapPref, ""));
        selectedEnvironment = last >= 0 ? last : 0;
        environmentDropdown.SetValueWithoutNotify(selectedEnvironment);
        environmentDropdown.onValueChanged.AddListener(OnSelectEnvironment);
    }

    public void OnSelectEnvironment(int index)
    {
        selectedEnvironment = index;
    }

    /// <summary>
    /// Loads the selected map additively, then starts the session in the chosen role.
    ///
    /// Every role loads the map itself, a viewer included - the simulation is not meant to run
    /// across machines, and Netcode's scene management is switched off (see
    /// <see cref="DisableNetcodeSceneSync"/>), so nothing would deliver it from the host.
    /// </summary>
    private IEnumerator LaunchRoutine()
    {
        launching = true;
        try
        {
            if (InLobby)
            {
                var maps = EnvironmentCatalog.Environments;
                if (selectedEnvironment < 0 || selectedEnvironment >= maps.Count)
                {
                    ShowLaunchFailure($"No map selected.\n\nMaps are the scenes under {EnvironmentCatalog.MapsFolder} " +
                                      "(other than the lobby). They are not in git - copy one into that folder.");
                    yield break;
                }

                var map = maps[selectedEnvironment];
                PlayerPrefs.SetString(LastMapPref, map.SceneName);

                string failure = null;
                SetOverlay(true, $"Loading {map.DisplayName}...");
                yield return MapLoader.Load(map,
                    p => SetOverlay(true, $"Loading {map.DisplayName}...  {p * 100f:0}%"),
                    null,
                    error => failure = error);

                if (failure != null)
                {
                    ShowLaunchFailure(failure);
                    yield break;
                }
                SetOverlay(false, null);
            }

            DisableNetcodeSceneSync();

            switch (selectedRole)
            {
                case ConnectionRole.Client: OnClickClient(); break;
                case ConnectionRole.Viewer: OnClickViewer(); break;
                default: OnClickHost(); break;
            }
        }
        finally
        {
            launching = false;
        }
    }

    /// <summary>
    /// Netcode's scene management would, on every client connect, tell the client to load each
    /// scene the host has open - by build-list hash. Maps loaded from the folder are not in the
    /// build list, so that sync fails. Nothing here relies on it: there are no in-scene
    /// NetworkObjects, and every node loads its own map. Set in code, not only in the scene, so a
    /// re-serialised NetworkManager cannot quietly switch it back on.
    /// </summary>
    private static void DisableNetcodeSceneSync()
    {
        var manager = NetworkManager.Singleton;
        if (manager != null && !manager.IsListening)
            manager.NetworkConfig.EnableSceneManagement = false;
    }

    /// <summary>
    /// Borrows the "connecting" overlay to show load progress. Its own text is restored on hide,
    /// because the same overlay is shown again moments later by OnClickClient/OnClickViewer.
    /// </summary>
    private void SetOverlay(bool visible, string text)
    {
        if (connectionOverlayPanel == null) return;

        var label = connectionOverlayPanel.GetComponentInChildren<TMPro.TMP_Text>(true);
        if (label != null && overlayDefaultText == null) overlayDefaultText = label.text;

        if (label != null) label.text = visible && text != null ? text : overlayDefaultText;
        connectionOverlayPanel.SetActive(visible);
    }

    private string overlayDefaultText;

    /// <summary>
    /// Netcode reads NetworkConfig.PlayerPrefab when the session starts, so the swap has to
    /// happen before StartHost/StartClient. Viewers spawn no player object and are unaffected.
    /// </summary>
    private void ApplySelectedVehicle()
    {
        if (vehiclePrefabs == null || vehiclePrefabs.Length == 0)
            return;

        if (selectedVehicle < 0 || selectedVehicle >= vehiclePrefabs.Length)
            return;

        GameObject prefab = vehiclePrefabs[selectedVehicle];
        if (prefab == null)
        {
            Debug.LogWarning($"[NetworkUIController] Vehicle slot {selectedVehicle} is empty - keeping the current Player Prefab.");
            return;
        }

        NetworkManager.Singleton.NetworkConfig.PlayerPrefab = prefab;
        Debug.Log($"[NetworkUIController] Player Prefab set to '{prefab.name}'.");
    }

    /// <summary>
    /// Picks the role without connecting. The entry screen shows Host/Client/Viewer as a choice
    /// followed by a single Launch button, rather than three buttons that each connect on click.
    /// </summary>
    public void SelectRole(int role)
    {
        selectedRole = (ConnectionRole)role;
        RoleChanged?.Invoke(selectedRole);
    }

    /// <summary>
    /// Loads the selected map (in the lobby) and connects using whichever role is selected.
    /// Ignored while a launch is already in progress - a map load takes long enough to invite a
    /// second click, and two overlapping loads would leave two maps open.
    /// </summary>
    public void OnClickLaunch()
    {
        if (launching) return;
        if (exeptionPanel != null) exeptionPanel.SetActive(false);
        StartCoroutine(LaunchRoutine());
    }

    public void OnChangeTruckName(string newName)
    {
        truckName = newName;
    }
    public void OnChangeIp(string ipString)
    {
        ipAddress = (ipString != null && ipString.Length > 0) ? ipString : "127.0.0.1";
    }

    private void HidePanel()
    {
        NetworkManager.Singleton.OnClientConnectedCallback -= OnClientConnected;
        NetworkManager.Singleton.OnClientDisconnectCallback -= OnClientDisconnected;
        panel.SetActive(false);
    }

    /// <summary>
    /// Switches off the Modular Houses MaterialChanger components, which are expensive and are
    /// called constantly.
    ///
    /// Matched by type *name* rather than by type, on purpose. `MaterialChanger` is declared in
    /// `Assets/Modular Houses`, which is ~3.2 GB and deliberately excluded from the repository -
    /// so a `using ModularHouse;` here meant the project could not compile from a clean checkout
    /// at all. That went unnoticed only because nobody had ever cloned it fresh.
    ///
    /// The photogrammetry environments contain no MaterialChangers; this matters only for the
    /// placeholder scene, and it now costs nothing when the asset is absent.
    /// </summary>
    private void DisableMaterialChangers()
    {
        foreach (var behaviour in FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Exclude,
                                                                   FindObjectsSortMode.None))
        {
            if (behaviour != null && behaviour.GetType().Name == "MaterialChanger")
                behaviour.enabled = false;
        }
    }
}