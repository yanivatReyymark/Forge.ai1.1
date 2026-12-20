using System.IO;
using System.Linq;
using System.Text;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Arranges the seven sensor tiles into a cross that matches where the cameras physically look:
/// front on top, back below, left and right on their own sides, with the centre cell deliberately
/// left empty for the vehicle map.
///
/// Why a tool and not hand-authoring: <c>GivatNili060826.unity</c> is serialised as **binary**, so
/// the layout cannot be edited, diffed or even searched outside the Editor. A menu item is the only
/// reviewable, repeatable way to apply this.
///
/// The tiles are found through <see cref="CameraPanelsList"/>, which already names each one by role,
/// so nothing here depends on GameObject names or sibling order. <c>TruckNetworkSetup.Assign()</c>
/// binds the actual cameras at runtime; this only moves the rects.
///
/// **Everything here reports what it did.** A layout tool that silently no-ops is worse than one
/// that fails loudly - the first run of this cost a debugging round because there was no way to tell
/// "it ran and the result is wrong" from "it never ran". Hence the Play-mode guard, the per-tile
/// before/after log, and the read-only <see cref="Diagnose"/> companion.
/// </summary>
public static class SensorPanelLayout
{
    // Geometry, in the same idiom the panel already uses: pixel offsets from the parent's top-left
    // corner, on a regular grid. Anchoring to fractions of the parent is NOT an option here -
    // 'Cameras' is a 1282 x 100 strip and its 300 x 300 tiles overflow it by design, so fractions of
    // it would squash the whole cross into a 100px band.
    //
    // The 3 x 3 cross needs one more row than the old 3 x 2 grid, so the cells shrink to keep the
    // panel's footprint unchanged - the light sensor-readout panel sits directly underneath and must
    // not be overlapped. 3 x 210 = 630 tall, against the old 2 x 310 = 620. Centred on the old grid
    // so nothing appears to jump. Nudge these three if you want the tiles bigger or elsewhere.
    private const float CellSize  = 200f;
    private const float CellPitch = 210f;          // cell + 10px gap
    private static readonly Vector2 Origin = new Vector2(330.8f, -5f);   // top-left of cell (0,0)

    private const string CaptionName = "Modality Caption";
    private const string CaptionText = "corners:\nfront-mast\nmodalities\n(one viewpoint)";

    // ------------------------------------------------------------------ apply

    [MenuItem("Tools/UI/Apply Sensor Cross Layout")]
    public static void Apply()
    {
        // Editor edits made during Play mode are thrown away the moment you leave it. Without this
        // guard the tool "works", logs success, and leaves no trace - which is exactly how the first
        // attempt at this looked like a no-op.
        if (EditorApplication.isPlaying)
        {
            EditorUtility.DisplayDialog(
                "Sensor cross layout",
                "The Editor is in Play mode.\n\n" +
                "Any change made now would be discarded when Play mode ends. " +
                "Stop Play mode and run this again.",
                "OK");
            return;
        }

        var panels = Object.FindFirstObjectByType<CameraPanelsList>(FindObjectsInactive.Include);
        if (panels == null)
        {
            EditorUtility.DisplayDialog(
                "Sensor cross layout",
                "No CameraPanelsList was found in the open scene.\n\n" +
                "Open the scene that carries the sensor panel (GivatNili060826.unity) and run again.",
                "OK");
            return;
        }

        var tiles = Tiles(panels);

        var missing = tiles.Where(t => t.Item2 == null).Select(t => t.Item1).ToArray();
        if (missing.Length > 0)
            Debug.LogWarning("[SensorPanelLayout] Unassigned on CameraPanelsList, skipped: "
                             + string.Join(", ", missing));

        RectTransform parent = FindCommonParent(tiles);
        if (parent == null)
        {
            Debug.LogError("[SensorPanelLayout] The tiles share no RectTransform parent - nothing "
                           + "was changed. Run Tools > UI > Log Sensor Panel Layout to see why.");
            return;
        }

        DisableLayoutGroup(parent);

        var log = new StringBuilder();
        log.AppendLine($"[SensorPanelLayout] Parent '{parent.name}' "
                       + $"({parent.rect.width:F0} x {parent.rect.height:F0} px). Tiles moved:");

        // ---- the cross, on the centre column and middle row ------------------------------------
        // The centre cell (1,1) is left empty on purpose: it is where the vehicle map goes, and an
        // empty hole reads as "reserved" rather than as a tile that failed to load.
        Place(log, "FrontVis", panels.FrontVisCam, 1, 0);
        Place(log, "LeftVis",  panels.LeftVisCam,  0, 1);
        Place(log, "RightVis", panels.RightVisCam, 2, 1);
        Place(log, "BackVis",  panels.BackVisCam,  1, 2);

        // ---- the mast modalities, on the diagonal corners --------------------------------------
        // Corners rather than a row: it puts them visually off the cross's axes, which is the whole
        // point - they are not directions, they are one viewpoint rendered three ways.
        Place(log, "Nir",     panels.NirCam,          0, 0);
        Place(log, "Thermal", panels.ThermalCam,      2, 0);
        Place(log, "Seg",     panels.SegmentationCam, 0, 2);

        if (panels.SegmentationCam != null && !panels.SegmentationCam.gameObject.activeSelf)
            log.AppendLine("  note: SegmentationCam is inactive, so its corner will read empty.");

        BuildCaption(parent);   // fills the free (2,2) corner

        // Ordering the tiles to match the layout keeps the Hierarchy readable - and doubles as proof
        // the tool actually ran, since the Hierarchy order visibly changes.
        SetOrder(panels.FrontVisCam, panels.LeftVisCam, panels.RightVisCam, panels.BackVisCam,
                 panels.NirCam, panels.ThermalCam, panels.SegmentationCam);

        EditorUtility.SetDirty(panels);
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(panels.gameObject.scene);

        log.AppendLine("Hierarchy order under the parent is now Front, Left, Right, Back, Nir, "
                       + "Thermal, Seg - if it is not, this did not run.");
        log.Append("The scene is dirty but NOT saved: look at it, then Ctrl+S to keep, "
                   + "or Ctrl+Z to revert.");
        Report(log.ToString());
    }

    // ------------------------------------------------------------------ diagnose

    /// <summary>
    /// Read-only. Prints the structure the layout depends on, so a failure can be diagnosed from the
    /// Console instead of guessed at - the scene being binary means there is no other way to look.
    /// </summary>
    [MenuItem("Tools/UI/Log Sensor Panel Layout (read-only)")]
    public static void Diagnose()
    {
        var panels = Object.FindFirstObjectByType<CameraPanelsList>(FindObjectsInactive.Include);
        if (panels == null)
        {
            Debug.LogWarning("[SensorPanelLayout] No CameraPanelsList in the open scene.");
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"[SensorPanelLayout] Diagnose - play mode: {EditorApplication.isPlaying}");
        sb.AppendLine($"CameraPanelsList is on '{Path(panels.transform)}'");

        RectTransform parent = FindCommonParent(Tiles(panels));
        if (parent != null)
        {
            sb.AppendLine($"Common parent: '{Path(parent)}'  "
                          + $"rect {parent.rect.width:F0} x {parent.rect.height:F0}");
            sb.AppendLine("  components: " + Components(parent));
        }

        foreach (var (role, tile) in Tiles(panels))
        {
            if (tile == null) { sb.AppendLine($"  {role,-14} <unassigned>"); continue; }

            var rt = (RectTransform)tile.transform;
            sb.AppendLine($"  {role,-14} '{tile.name}' active={tile.gameObject.activeInHierarchy} "
                          + $"anchors {V(rt.anchorMin)}..{V(rt.anchorMax)} "
                          + $"offs {V(rt.offsetMin)}..{V(rt.offsetMax)} "
                          + $"size {rt.rect.width:F0}x{rt.rect.height:F0}");
            sb.AppendLine($"                 components: {Components(rt)}");
        }

        Report(sb.ToString());
    }

    /// <summary>
    /// Writes the full report to <c>Logs/SensorPanelLayout.txt</c> as well as the Console. Unity's
    /// Console list shows only the first two lines of a message - the rest is visible solely in the
    /// detail pane - so a multi-line report read from the list looks truncated and led to a wasted
    /// round of guessing. A file is quotable, diffable, and readable from outside the Editor.
    /// </summary>
    private static void Report(string body)
    {
        string dir = System.IO.Path.Combine(
            Directory.GetParent(Application.dataPath).FullName, "Logs");
        string file = System.IO.Path.Combine(dir, "SensorPanelLayout.txt");

        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(file, body);
            Debug.Log(body + "\n\n(full report also written to Logs/SensorPanelLayout.txt)");
        }
        catch (System.Exception e)
        {
            Debug.Log(body);
            Debug.LogWarning("[SensorPanelLayout] Could not write the report file: " + e.Message);
        }
    }

    private static string V(Vector2 v) => $"({v.x:F2},{v.y:F2})";

    /// <summary>
    /// Lists components, marking disabled Behaviours. Whether the GridLayoutGroup is still enabled
    /// is the single most useful fact when this layout appears not to have applied, and a plain type
    /// list hides it.
    /// </summary>
    private static string Components(Component c) =>
        string.Join(", ", c.GetComponents<Component>()
                           .Where(x => x != null)
                           .Select(x => x is Behaviour b && !b.enabled
                                        ? x.GetType().Name + "(disabled)"
                                        : x.GetType().Name));

    private static string Path(Transform t)
    {
        string p = t.name;
        while (t.parent != null) { t = t.parent; p = t.name + "/" + p; }
        return p;
    }

    private static (string, CameraUI)[] Tiles(CameraPanelsList p) => new[]
    {
        ("FrontVis",     p.FrontVisCam),
        ("LeftVis",      p.LeftVisCam),
        ("RightVis",     p.RightVisCam),
        ("BackVis",      p.BackVisCam),
        ("Nir",          p.NirCam),
        ("Thermal",      p.ThermalCam),
        ("Segmentation", p.SegmentationCam),
    };

    // ------------------------------------------------------------------ placement

    /// <summary>
    /// Puts a tile in cell (col, row) of the 3 x 3 grid, row 0 at the top. Offsets are set directly
    /// rather than through anchoredPosition/sizeDelta so the result does not depend on the tile's
    /// pivot, which is not uniform across these seven.
    /// </summary>
    private static void Place(StringBuilder log, string role, CameraUI tile, int col, int row)
    {
        if (tile == null) return;

        var rt = (RectTransform)tile.transform;
        Undo.RecordObject(rt, "Apply Sensor Cross Layout");

        string before = $"{V(rt.offsetMin)}..{V(rt.offsetMax)}";

        SetCell(rt, col, row);
        EditorUtility.SetDirty(rt);

        log.AppendLine($"  {role,-9} cell({col},{row})  {before}  ->  {V(rt.offsetMin)}..{V(rt.offsetMax)}");
    }

    private static void SetCell(RectTransform rt, int col, int row)
    {
        float x    = Origin.x + col * CellPitch;
        float yTop = Origin.y - row * CellPitch;

        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(0f, 1f);
        rt.offsetMin = new Vector2(x, yTop - CellSize);
        rt.offsetMax = new Vector2(x + CellSize, yTop);
    }

    private static void SetOrder(params CameraUI[] tiles)
    {
        int i = 0;
        foreach (var t in tiles)
            if (t != null) t.transform.SetSiblingIndex(i++);
    }

    private static RectTransform FindCommonParent((string, CameraUI)[] tiles)
    {
        RectTransform parent = null;

        foreach (var (role, tile) in tiles)
        {
            if (tile == null) continue;
            var p = tile.transform.parent as RectTransform;
            if (p == null) continue;

            if (parent == null) parent = p;
            else if (p != parent)
                Debug.LogWarning($"[SensorPanelLayout] Tile '{role}' sits under '{p.name}' while the "
                                 + $"others sit under '{parent.name}'. It was still placed, but the "
                                 + "two parents will not line up.");
        }

        return parent;
    }

    /// <summary>
    /// A LayoutGroup on the container drives its children's rects every frame and would quietly
    /// overwrite everything set here - the tool would appear to do nothing at all. Disabling rather
    /// than removing keeps the change reversible.
    /// </summary>
    private static void DisableLayoutGroup(RectTransform parent)
    {
        var group = parent.GetComponent<LayoutGroup>();
        if (group == null || !group.enabled) return;

        Undo.RecordObject(group, "Apply Sensor Cross Layout");
        group.enabled = false;
        EditorUtility.SetDirty(group);

        Debug.LogWarning($"[SensorPanelLayout] Disabled the {group.GetType().Name} on "
                         + $"'{parent.name}'. It positions its children every frame and would have "
                         + "overridden this layout. Re-enable it to go back to the old grid.");
    }

    // ------------------------------------------------------------------ caption

    private static void BuildCaption(RectTransform parent)
    {
        var existing = parent.Find(CaptionName) as RectTransform;
        TextMeshProUGUI text = existing != null ? existing.GetComponent<TextMeshProUGUI>() : null;

        if (text == null)
        {
            var go = new GameObject(CaptionName, typeof(RectTransform));
            Undo.RegisterCreatedObjectUndo(go, "Apply Sensor Cross Layout");
            go.transform.SetParent(parent, false);
            existing = (RectTransform)go.transform;
            text = go.AddComponent<TextMeshProUGUI>();
        }

        text.text = CaptionText;
        text.fontSize = 15f;
        text.color = new Color32(0x7C, 0x8B, 0x99, 0xFF);
        text.alignment = TextAlignmentOptions.Center;
        text.raycastTarget = false;

        // The one cell the layout does not use, so the legend costs no space at all.
        SetCell(existing, 2, 2);

        EditorUtility.SetDirty(text);
    }
}
