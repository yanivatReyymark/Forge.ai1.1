using UnityEditor;
using UnityEditor.SceneManagement;

/// <summary>
/// Makes the Play button always start in the lobby, whichever scene is open for editing.
///
/// Unity plays the scene that is open in the Editor, not Build Settings scene 0. With lobby + maps
/// that is a trap: the scene you usually have open is a map, a map no longer carries the rig, and
/// pressing Play there gives a silent, empty session - no entry screen, no NetworkManager, no
/// camera. EditorSceneManager.playModeStartScene swaps the lobby in for the duration of Play and
/// restores your open scenes afterwards, so editing a map and testing it are one click apart.
///
/// On by default; Tools > Scene > Lobby > Play From Lobby toggles it (per user, EditorPrefs) for
/// the rare case of driving a map that still has its own standalone rig switched on.
/// </summary>
[InitializeOnLoad]
public static class PlayFromLobby
{
    private const string PrefKey = "Forge.PlayFromLobby";
    private const string MenuPath = "Tools/Scene/Lobby/Play From Lobby";

    static PlayFromLobby()
    {
        // Deferred: the AssetDatabase is not guaranteed ready inside the static constructor.
        EditorApplication.delayCall += Apply;
    }

    private static bool Enabled
    {
        get => EditorPrefs.GetBool(PrefKey, true);
        set => EditorPrefs.SetBool(PrefKey, value);
    }

    [MenuItem(MenuPath, priority = 150)]
    private static void Toggle()
    {
        Enabled = !Enabled;
        Apply();
    }

    [MenuItem(MenuPath, true)]
    private static bool ToggleValidate()
    {
        Menu.SetChecked(MenuPath, Enabled);
        return true;
    }

    private static void Apply()
    {
        if (!Enabled)
        {
            EditorSceneManager.playModeStartScene = null;
            return;
        }

        var lobby = AssetDatabase.LoadAssetAtPath<SceneAsset>(LobbySetup.LobbyPath);
        EditorSceneManager.playModeStartScene = lobby;

        if (lobby == null)
            UnityEngine.Debug.LogWarning($"[PlayFromLobby] No lobby at {LobbySetup.LobbyPath} - Play uses the open scene. " +
                                         "Run Tools > Scene > Lobby > 1. Set Up Lobby Scene.");
    }
}
