using System.Linq;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Adds the environment dropdown to the entry screen and wires it to NetworkUIController.
///
/// Built as a tool rather than authored by hand for the reason already documented for
/// EntryScreenSkin: the entry screen exists in more than one place - once per environment scene,
/// since every environment carries its own copy of the rig - so editing one by hand leaves the
/// others silently on the old layout. Idempotent; running it twice is a no-op.
///
/// The panel is absolutely positioned with no layout group, so the row is rebuilt explicitly:
/// IP address / Environment / Vehicle Type as three equal columns where there were two.
/// </summary>
public static class EnvironmentDropdownInstaller
{
    private const string DropdownName = "Environment Dropdown";
    private const string LabelName = "Label Environment";

    // Measured off the existing panel rather than guessed.
    private const float RowLeft = 59f;
    private const float RowRight = 853.92f;
    private const float ColumnGap = 16f;
    private const float LabelY = -217f;
    private const float FieldY = -244f;

    [MenuItem("Tools/UI/Add Environment Dropdown (open scene)", priority = 50)]
    private static void InstallHere()
    {
        if (Install(out string message)) Debug.Log("[EnvDropdown] " + message);
        else Debug.LogError("[EnvDropdown] " + message);
    }

    [MenuItem("Tools/UI/Add Environment Dropdown (lobby)", priority = 51)]
    private static void InstallEverywhere()
    {
        // The entry screen exists only in the lobby now - map scenes carry no rig (or a parked,
        // inactive one), so there is nothing to install into them.
        foreach (var env in new[] { (SceneName: EnvironmentCatalog.LobbySceneName, Path: LobbySetup.LobbyPath) })
        {
            string path = System.IO.File.Exists(env.Path) ? env.Path : null;

            if (path == null) { Debug.LogWarning($"[EnvDropdown] lobby not found at {env.Path} - run Tools > Scene > Lobby > 1. Set Up Lobby Scene"); continue; }

            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            bool ok = Install(out string message);
            Debug.Log($"[EnvDropdown] {env.SceneName}: {message}");

            if (ok)
            {
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
            }
        }
    }

    public static bool Install(out string message)
    {
        var controller = Object.FindFirstObjectByType<NetworkUIController>();
        if (controller == null) { message = "no NetworkUIController in this scene"; return false; }

        var so = new SerializedObject(controller);
        var vehicleProp = so.FindProperty("vehicleDropdown");
        var envProp = so.FindProperty("environmentDropdown");

        if (vehicleProp.objectReferenceValue is not TMP_Dropdown vehicleDropdown)
        { message = "vehicleDropdown is not wired - cannot copy its styling"; return false; }

        var vehicleRect = vehicleDropdown.GetComponent<RectTransform>();
        var parent = vehicleRect.parent as RectTransform;

        var vehicleLabel = FindSibling(parent, "Label Vehicle Type");
        var ipField = FindSibling(parent, "Ip Text Feild");
        var ipLabel = FindSibling(parent, "Label Ip Text Feild");

        // Three equal columns across the same span the two used to occupy.
        float width = (RowRight - RowLeft - ColumnGap * 2f) / 3f;
        float col0 = RowLeft;
        float col1 = RowLeft + width + ColumnGap;
        float col2 = RowLeft + (width + ColumnGap) * 2f;

        Place(ipLabel, col0, LabelY, width);
        Place(ipField, col0, FieldY, width);

        var existing = FindSibling(parent, DropdownName);
        TMP_Dropdown dropdown;

        if (existing != null)
        {
            dropdown = existing.GetComponent<TMP_Dropdown>();
            message = "already present - repositioned and re-wired";
        }
        else
        {
            var clone = Object.Instantiate(vehicleRect.gameObject, parent);
            clone.name = DropdownName;
            dropdown = clone.GetComponent<TMP_Dropdown>();

            // The clone inherits the vehicle list; clear it so a half-populated dropdown is never
            // shown if Start has not run yet.
            dropdown.ClearOptions();
            dropdown.onValueChanged.RemoveAllListeners();

            if (vehicleLabel != null && FindSibling(parent, LabelName) == null)
            {
                var labelClone = Object.Instantiate(vehicleLabel.gameObject, parent);
                labelClone.name = LabelName;
                var text = labelClone.GetComponent<TMP_Text>();
                if (text != null) text.text = "Environment";
            }

            message = "created";
        }

        Place(dropdown.GetComponent<RectTransform>(), col1, FieldY, width);
        Place(FindSibling(parent, LabelName), col1, LabelY, width);
        Place(vehicleRect, col2, FieldY, width);
        Place(vehicleLabel, col2, LabelY, width);

        envProp.objectReferenceValue = dropdown;
        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(controller);

        return true;
    }

    private static RectTransform FindSibling(RectTransform parent, string name)
    {
        foreach (Transform t in parent)
            if (t.name == name) return t as RectTransform;
        return null;
    }

    private static void Place(RectTransform rect, float x, float y, float width)
    {
        if (rect == null) return;
        rect.anchoredPosition = new Vector2(x, y);
        rect.sizeDelta = new Vector2(width, rect.sizeDelta.y);
        EditorUtility.SetDirty(rect);
    }
}
