using System.Linq;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Adds the three start-position fields to the entry screen and wires them to NetworkUIController.
///
/// A tool rather than hand-authoring, for the reason already documented for EntryScreenSkin and
/// EnvironmentDropdownInstaller: the entry screen exists once per environment scene, because every
/// environment carries its own copy of the rig. Editing one by hand leaves the others on the old
/// layout, silently. Idempotent - running it twice repositions and re-wires without duplicating.
///
/// The fields go on the **Name row** rather than on a row of their own. The panel is absolutely
/// positioned inside a card whose height is a fraction of the screen, and the content already runs
/// to 700 px of the ~780 px available; a fourth row would need ~95 px that is not there, and
/// finding it would mean restyling the Connect As cards and the Launch button. The name row spends
/// all 795 px of the panel width on a single truck name, so splitting it costs nothing: name on the
/// left, X / Y / Z on the right.
/// </summary>
public static class StartPositionInstaller
{
    private const string NameFieldName = "Name Text Feild";
    private const string NameLabelName = "Label Name Text Feild";
    private const string CoordLabelName = "Label Start Position";

    private static readonly string[] FieldNames = { "Start X Field", "Start Y Field", "Start Z Field" };
    private static readonly string[] Axes = { "X", "Y", "Z" };
    private static readonly string[] Properties = { "startXField", "startYField", "startZField" };

    // Measured off the existing panel rather than guessed. See NetworkUI.prefab.
    private const float RowLeft = 59f;
    private const float RowRight = 853.92f;
    private const float NameWidth = 390f;
    private const float BlockGap = 16f;
    private const float FieldGap = 8f;
    private const float LabelY = -112f;
    private const float FieldY = -139f;

    [MenuItem("Tools/UI/Add Start Position Fields (open scene)", priority = 52)]
    private static void InstallHere()
    {
        if (Install(out string message)) Debug.Log("[StartPos] " + message);
        else Debug.LogError("[StartPos] " + message);
    }

    [MenuItem("Tools/UI/Add Start Position Fields (lobby)", priority = 53)]
    private static void InstallEverywhere()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        string reopen = EditorSceneManager.GetActiveScene().path;

        // The entry screen exists only in the lobby now - map scenes carry no rig (or a parked,
        // inactive one), so there is nothing to install into them.
        foreach (var env in new[] { (SceneName: EnvironmentCatalog.LobbySceneName, Path: LobbySetup.LobbyPath) })
        {
            string path = System.IO.File.Exists(env.Path) ? env.Path : null;

            if (path == null) { Debug.LogWarning($"[StartPos] lobby not found at {env.Path} - run Tools > Scene > Lobby > 1. Set Up Lobby Scene"); continue; }

            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            bool ok = Install(out string message);
            Debug.Log($"[StartPos] {env.SceneName}: {message}");

            if (ok)
            {
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
            }
        }

        if (!string.IsNullOrEmpty(reopen)) EditorSceneManager.OpenScene(reopen, OpenSceneMode.Single);
    }

    public static bool Install(out string message)
    {
        var controller = Object.FindFirstObjectByType<NetworkUIController>();
        if (controller == null) { message = "no NetworkUIController in this scene"; return false; }

        var panel = FindPanelRoot(controller);
        if (panel == null) { message = $"could not find '{NameFieldName}' - is this the entry screen?"; return false; }

        var nameField = FindChild(panel, NameFieldName);
        var nameLabel = FindChild(panel, NameLabelName);

        float coordLeft = RowLeft + NameWidth + BlockGap;
        float coordSpan = RowRight - coordLeft;
        float fieldWidth = (coordSpan - FieldGap * 2f) / 3f;

        Place(nameLabel, RowLeft, LabelY, NameWidth);
        Place(nameField, RowLeft, FieldY, NameWidth);

        // One label over the whole X/Y/Z block: three labels reading "X", "Y", "Z" over three boxes
        // already placeholdered "X", "Y", "Z" is noise.
        var coordLabel = FindChild(panel, CoordLabelName);
        if (coordLabel == null && nameLabel != null)
        {
            var clone = Object.Instantiate(nameLabel.gameObject, panel);
            clone.name = CoordLabelName;
            coordLabel = clone.GetComponent<RectTransform>();
        }
        if (coordLabel != null)
        {
            var text = coordLabel.GetComponent<TMP_Text>();
            if (text != null) text.text = "Start Position  (X / Y / Z)";
            Place(coordLabel, coordLeft, LabelY, coordSpan);
        }

        var so = new SerializedObject(controller);
        bool created = false;

        for (int i = 0; i < 3; i++)
        {
            var existing = FindChild(panel, FieldNames[i]);
            TMP_InputField field;

            if (existing != null)
            {
                field = existing.GetComponent<TMP_InputField>();
            }
            else
            {
                var clone = Object.Instantiate(nameField.gameObject, panel);
                clone.name = FieldNames[i];
                field = clone.GetComponent<TMP_InputField>();
                created = true;

                // The clone inherits the name field's wiring - including its persistent call to
                // NetworkUIController.OnChangeTruckName. Left in place, typing a coordinate would
                // rename the truck, and the viewer would then fail to find it by name.
                ClearPersistentCalls(field);

                field.text = string.Empty;
                field.contentType = TMP_InputField.ContentType.DecimalNumber;

                var placeholder = field.placeholder as TMP_Text;
                if (placeholder != null) placeholder.text = Axes[i];
            }

            Place(field.GetComponent<RectTransform>(),
                  coordLeft + (fieldWidth + FieldGap) * i, FieldY, fieldWidth);

            so.FindProperty(Properties[i]).objectReferenceValue = field;
        }

        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(controller);

        message = created
            ? $"created - name field narrowed to {NameWidth:0} px, three {fieldWidth:0} px coordinate fields added"
            : "already present - repositioned and re-wired";
        return true;
    }

    /// <summary>The panel object the row lives on, found via the name field rather than by path.</summary>
    private static RectTransform FindPanelRoot(NetworkUIController controller)
    {
        foreach (var field in controller.GetComponentsInChildren<TMP_InputField>(true))
            if (field.name == NameFieldName) return field.transform.parent as RectTransform;
        return null;
    }

    private static RectTransform FindChild(RectTransform parent, string name)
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

    /// <summary>
    /// Strips the inspector-assigned event wiring a clone carries over. Done through SerializedObject
    /// because persistent listeners are serialized data, not runtime delegates - RemoveAllListeners
    /// only clears the runtime ones and would leave every inspector-assigned call intact.
    /// </summary>
    private static void ClearPersistentCalls(TMP_InputField field)
    {
        var so = new SerializedObject(field);
        foreach (var path in new[] { "m_OnValueChanged", "m_OnEndEdit", "m_OnSubmit", "m_OnSelect", "m_OnDeselect" })
        {
            var calls = so.FindProperty($"{path}.m_PersistentCalls.m_Calls");
            calls?.ClearArray();
        }
        so.ApplyModifiedPropertiesWithoutUndo();
    }
}
