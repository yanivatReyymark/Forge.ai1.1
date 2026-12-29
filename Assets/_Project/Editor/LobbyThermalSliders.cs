using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Copies the two IR sliders (AtmosphereTempBar, BoxesTempBar) from Givat Nili 11.09.26's parked HUD
/// into the lobby's HUD, so every map gets them. They were authored in that scene's own Canvas, which
/// the lobby conversion switched off - since then no map had them.
///
/// Copied, not rebuilt, so the layout, sprites, fonts and the LWIR material reference come across as
/// authored. Idempotent: an existing copy in the lobby is replaced. The map scene is not modified.
///
/// Menu: Tools > Scene > Lobby > 3. Copy IR Sliders Into Lobby
/// </summary>
public static class LobbyThermalSliders
{
    private const string SourceScene = "Assets/Scenes/GivatNili110926.unity";
    private static readonly string[] SliderNames = { "BoxesTempBar", "AtmosphereTempBar" };

    [MenuItem("Tools/Scene/Lobby/3. Copy IR Sliders Into Lobby", priority = 143)]
    private static void Copy()
    {
        if (EditorApplication.isPlaying) { Debug.LogError("[Lobby] Stop Play first."); return; }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(SourceScene) == null)
        {
            Debug.LogError($"[Lobby] {SourceScene} not found - it carries the authored sliders.");
            return;
        }

        Scene lobby = EditorSceneManager.OpenScene(LobbySetup.LobbyPath, OpenSceneMode.Single);
        Transform target = FindPath(lobby, "Canvas", "RightSide");
        if (target == null) { Debug.LogError("[Lobby] Canvas/RightSide not found in the lobby."); return; }

        EditorUtility.DisplayProgressBar("IR sliders", "Opening Givat Nili 11.09.26 (large scene)...", 0.3f);
        Scene source = default;
        try
        {
            source = EditorSceneManager.OpenScene(SourceScene, OpenSceneMode.Additive);
            Transform from = FindPath(source, LobbySetup.StandalonePrefix + "Canvas", "RightSide")
                             ?? FindPath(source, "Canvas", "RightSide");
            if (from == null) { Debug.LogError("[Lobby] RightSide not found in the source HUD."); return; }

            int copied = 0;
            foreach (string n in SliderNames)
            {
                Transform src = from.Find(n);
                if (src == null) { Debug.LogWarning($"[Lobby] {n} not found in the source HUD."); continue; }

                Transform old = target.Find(n);
                if (old != null) Object.DestroyImmediate(old.gameObject);

                var copy = Object.Instantiate(src.gameObject, target, false);
                copy.name = n;
                copy.transform.SetAsLastSibling();
                copy.SetActive(false);   // ThermalControlsVisibility shows them while an IR tile is enlarged
                copied++;
            }

            EditorSceneManager.MarkSceneDirty(lobby);
            EditorSceneManager.SaveScene(lobby);
            Debug.Log($"[Lobby] Copied {copied} IR slider(s) into Canvas/RightSide and saved the lobby.");
        }
        finally
        {
            if (source.IsValid()) EditorSceneManager.CloseScene(source, true);
            EditorUtility.ClearProgressBar();
        }
    }

    private static Transform FindPath(Scene scene, string root, string child)
    {
        foreach (var go in scene.GetRootGameObjects())
            if (go.name == root)
                return go.transform.Find(child);
        return null;
    }
}
