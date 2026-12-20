using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Lays out and styles the entry screen to match the Forge.ai design.
///
/// This is a tool rather than hand-authoring because the screen exists twice - as
/// `Prefabs/Network/NetworkUI.prefab` and as a plain (non-instanced) object in the Givat Nili
/// scene - and the two silently drifting apart is exactly the sort of thing nobody notices until a
/// build looks wrong. Running the tool on both keeps them identical, and re-running after a tweak
/// to the constants below re-applies everywhere.
///
/// It restyles in place: the existing input fields, dropdown and Host/Client/Viewer buttons are
/// moved and repainted rather than rebuilt, so every reference already wired on
/// <see cref="NetworkUIController"/> survives.
///
/// The backdrop is the supplied design PNG, used whole. The card drawn inside it is covered
/// exactly by the real, interactive card, so what shows through is the artwork, the title and the
/// side HUD decorations. Card bounds were measured off the PNG rather than eyeballed - see
/// <see cref="CardAnchorMin"/>.
/// </summary>
public static class EntryScreenSkin
{
    private const string BackdropPath = "Assets/_Project/UI/EntryScreenBackdrop.png";

    // Measured from the design PNG (1672x941) by edge-detecting the drawn card:
    // x 437..1232, y 60..740 with the origin at the bottom left.
    private static readonly Vector2 CardAnchorMin = new Vector2(437f / 1672f, 60f / 941f);
    private static readonly Vector2 CardAnchorMax = new Vector2(1232f / 1672f, 740f / 941f);

    // Palette sampled from the design.
    private static readonly Color CardFill = new Color32(0x10, 0x1A, 0x26, 0xFF);
    private static readonly Color CardBorder = new Color32(0x24, 0x3A, 0x4E, 0xFF);
    private static readonly Color FieldFill = new Color32(0x0A, 0x12, 0x1C, 0xFF);
    private static readonly Color FieldBorder = new Color32(0x25, 0x38, 0x49, 0xFF);
    private static readonly Color Accent = new Color32(0x59, 0xCC, 0xFA, 0xFF);
    private static readonly Color LabelGrey = new Color32(0xC2, 0xCD, 0xD6, 0xFF);
    private static readonly Color PlaceholderGrey = new Color32(0x5A, 0x6B, 0x7A, 0xFF);
    private static readonly Color TextWhite = new Color32(0xEC, 0xF2, 0xF6, 0xFF);
    private static readonly Color LaunchFill = new Color32(0x1E, 0x8C, 0xC8, 0xFF);

    // Layout inside the card, in canvas pixels measured from its top-left. Derived from the design
    // by scaling its 1672px width onto the 1920px canvas reference.
    private const float Pad = 59f;
    private const float FieldHeight = 54f;
    private const float LabelGap = 27f;

    [MenuItem("Tools/UI/Apply Entry Screen Skin")]
    public static void ApplyToAll()
    {
        EntryScreenIcons.EnsureGenerated();

        int done = 0;

        var inScene = Object.FindFirstObjectByType<NetworkUIController>(FindObjectsInactive.Include);
        if (inScene != null)
        {
            Apply(inScene);
            EditorUtility.SetDirty(inScene);

            // Save the scene, do not merely mark it dirty. The prefab half of this tool writes
            // itself to disk via SaveAsPrefabAsset, so leaving the scene copy unsaved makes the two
            // drift apart the moment the project is reopened or the scene reloaded without a manual
            // Ctrl+S - which is precisely the failure this tool exists to prevent. It cost a
            // debugging round once already: the console read "Applied to 2 target(s)" while only the
            // prefab had actually changed on disk.
            var scene = inScene.gameObject.scene;
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(scene);
            UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene);
            done++;
        }

        const string prefabPath = "Assets/_Project/Prefabs/Network/NetworkUI.prefab";
        var root = PrefabUtility.LoadPrefabContents(prefabPath);
        var inPrefab = root.GetComponentInChildren<NetworkUIController>(true);
        if (inPrefab != null)
        {
            Apply(inPrefab);
            PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
            done++;
        }
        PrefabUtility.UnloadPrefabContents(root);

        Debug.Log("[EntryScreenSkin] Applied to " + done + " target(s), both saved to disk.");
    }

    public static void Apply(NetworkUIController controller)
    {
        var rootRect = controller.GetComponent<RectTransform>();
        StretchFull(rootRect);

        RemoveLegacyChrome(controller);

        BuildBackdrop(controller, rootRect);
        RectTransform card = BuildCard(rootRect);

        float y = 56f;
        y = BuildSectionHeader(card, "CONNECTION SETTINGS", y) + 34f;

        y = BuildField(card, controller, "Name Text Feild", "Vehicle Name", "Enter vehicle name",
                       Pad, CardWidthInner(), y);

        // IP and vehicle type share a row, 60/35 as in the design.
        float inner = CardWidthInner();
        float leftW = inner * 0.603f;
        float rightW = inner * 0.352f;
        float gapX = inner - leftW - rightW;

        float rowY = y + 24f;
        BuildField(card, controller, "Ip Text Feild", "IP Address", "127.0.0.1", Pad, leftW, rowY);
        y = BuildDropdown(card, controller, "Vehicle Type", Pad + leftW + gapX, rightW, rowY);

        y = BuildSectionHeader(card, "CONNECT AS", y + 44f) + 36f;
        y = BuildRoleRow(card, controller, y);

        BuildLaunch(card, controller, y + 46f);

        BuildVersionLabel(rootRect);

        RaiseOverlays(controller);
    }

    /// <summary>
    /// Drops the pieces the design replaces: the old headings (the backdrop draws the title, and
    /// the section captions are rebuilt with rules), and any duplicate role button left inside the
    /// card by an earlier run of this tool.
    /// </summary>
    private static void RemoveLegacyChrome(NetworkUIController controller)
    {
        foreach (var name in new[] { "Panel Title", "Connection Setting", "Connect As Text" })
        {
            var t = FindDeep(controller.transform, name);
            if (t != null) Object.DestroyImmediate(t.gameObject);
        }

        // A duplicate is one that sits under the generated card while the original still exists
        // outside it. Remove the copy, never the original.
        var card = Find(controller.transform, "Card");
        if (card == null) return;

        foreach (var name in new[] { "Host", "Client", "Viewer" })
        {
            var outside = FindOutside(controller.transform, card, name);
            if (outside == null) continue;

            var inside = FindDeep(card, name);
            if (inside != null && inside != outside)
                Object.DestroyImmediate(inside.gameObject);
        }
    }

    private static RectTransform FindOutside(Transform root, Transform excluded, string name)
    {
        if (root == excluded) return null;
        if (root.name == name) return root as RectTransform;

        for (int i = 0; i < root.childCount; i++)
        {
            var hit = FindOutside(root.GetChild(i), excluded, name);
            if (hit != null) return hit;
        }
        return null;
    }

    // ---------------------------------------------------------------- backdrop & card

    private static void BuildBackdrop(NetworkUIController controller, RectTransform root)
    {
        var img = controller.GetComponent<Image>();
        if (img == null) img = controller.gameObject.AddComponent<Image>();

        var sprite = AssetDatabase.LoadAssetAtPath<Sprite>(BackdropPath);
        if (sprite == null)
        {
            Debug.LogWarning("[EntryScreenSkin] Backdrop not found at " + BackdropPath
                             + " - falling back to a flat colour.");
            img.sprite = null;
            img.color = new Color32(0x05, 0x09, 0x0F, 0xFF);
            return;
        }

        img.sprite = sprite;
        img.color = Color.white;
        img.type = Image.Type.Simple;

        // preserveAspect must stay OFF, and it is not a cosmetic choice. It was true here, which
        // letterboxed the artwork whenever the game window was not exactly 16:9 - so the live scene
        // showed through around the entry screen, and worse, the card drawn *inside* the artwork
        // shrank away from the real interactive card, whose anchors are normalised against the full
        // root rect. Stretching guarantees both: full coverage, and the drawn card staying exactly
        // under the real one at any window aspect. The artwork is authored 16:9, so at the intended
        // aspect there is no distortion at all.
        img.preserveAspect = false;
    }

    private static RectTransform BuildCard(RectTransform root)
    {
        RectTransform border = Find(root, "Card");
        if (border == null)
        {
            border = NewRect("Card", root);
            border.SetSiblingIndex(0);
        }

        border.anchorMin = CardAnchorMin;
        border.anchorMax = CardAnchorMax;
        border.offsetMin = Vector2.zero;
        border.offsetMax = Vector2.zero;
        Paint(border, CardBorder);

        RectTransform fill = Find(border, "Fill");
        if (fill == null) fill = NewRect("Fill", border);
        StretchFull(fill);
        fill.offsetMin = new Vector2(2f, 2f);
        fill.offsetMax = new Vector2(-2f, -2f);
        Paint(fill, CardFill);

        return fill;
    }

    private static float CardWidthInner()
    {
        // Card is 795/1672 of the canvas width, on a 1920 reference.
        return (1232f - 437f) / 1672f * 1920f - Pad * 2f;
    }

    // ---------------------------------------------------------------- pieces

    /// <summary>Cyan letterspaced caption with a rule running out to each side, as in the design.</summary>
    private static float BuildSectionHeader(RectTransform card, string text, float y)
    {
        string id = "Header " + text;
        RectTransform row = Find(card, id) ?? NewRect(id, card);
        TopLeft(row, Pad, y, CardWidthInner(), 22f);

        var label = GetOrAddText(row, "Label", text, 19f, Accent, TextAlignmentOptions.Center);
        label.characterSpacing = 12f;
        label.fontStyle = FontStyles.Bold;
        StretchFull(label.rectTransform);

        float side = CardWidthInner() * 0.5f - text.Length * 7.2f - 18f;
        MakeRule(row, "RuleLeft", 0f, side);
        MakeRule(row, "RuleRight", CardWidthInner() - side, side);

        return y + 22f;
    }

    private static void MakeRule(RectTransform parent, string name, float x, float width)
    {
        RectTransform r = Find(parent, name) ?? NewRect(name, parent);
        TopLeft(r, x, 10f, Mathf.Max(0f, width), 1f);
        Paint(r, new Color(Accent.r, Accent.g, Accent.b, 0.28f));
    }

    private static float BuildField(RectTransform card, NetworkUIController controller,
                                    string existingName, string label, string placeholder,
                                    float x, float width, float y)
    {
        var caption = GetOrAddText(card, "Label " + existingName, label, 20f, LabelGrey, TextAlignmentOptions.Left);
        TopLeft(caption.rectTransform, x, y, width, 24f);

        RectTransform field = FindDeep(card.root, existingName);
        if (field == null)
        {
            Debug.LogWarning("[EntryScreenSkin] Input '" + existingName + "' not found - skipping.");
            return y + LabelGap + FieldHeight;
        }

        field.SetParent(card, false);
        TopLeft(field, x, y + LabelGap, width, FieldHeight);
        StyleInput(field, placeholder);

        return y + LabelGap + FieldHeight;
    }

    private static void StyleInput(RectTransform field, string placeholder)
    {
        Paint(field, FieldBorder);

        // A 1px inset fill gives a crisp border without needing a bordered sprite.
        RectTransform fill = Find(field, "Fill");
        if (fill == null)
        {
            fill = NewRect("Fill", field);
            fill.SetSiblingIndex(0);
        }
        StretchFull(fill);
        fill.offsetMin = new Vector2(1f, 1f);
        fill.offsetMax = new Vector2(-1f, -1f);
        Paint(fill, FieldFill);

        var input = field.GetComponent<TMP_InputField>();
        if (input == null) return;

        var area = field.Find("Text Area") as RectTransform;
        if (area != null)
        {
            area.anchorMin = Vector2.zero;
            area.anchorMax = Vector2.one;
            area.offsetMin = new Vector2(18f, 2f);
            area.offsetMax = new Vector2(-18f, -2f);
        }

        if (input.textComponent != null)
        {
            input.textComponent.color = TextWhite;
            input.textComponent.fontSize = 20f;
            input.textComponent.alignment = TextAlignmentOptions.Left;
        }

        if (input.placeholder is TMP_Text ph)
        {
            ph.text = placeholder;
            ph.color = PlaceholderGrey;
            ph.fontSize = 20f;
            ph.alignment = TextAlignmentOptions.Left;
        }
    }

    private static float BuildDropdown(RectTransform card, NetworkUIController controller,
                                       string label, float x, float width, float y)
    {
        var caption = GetOrAddText(card, "Label Vehicle Type", label, 20f, LabelGrey, TextAlignmentOptions.Left);
        TopLeft(caption.rectTransform, x, y, width, 24f);

        RectTransform dd = FindDeep(card.root, "Dropdown");
        if (dd == null)
        {
            var so = new SerializedObject(controller);
            var found = so.FindProperty("vehicleDropdown").objectReferenceValue as TMP_Dropdown;
            dd = found != null ? found.GetComponent<RectTransform>() : null;
        }

        if (dd == null)
        {
            Debug.LogWarning("[EntryScreenSkin] Vehicle dropdown not found - skipping.");
            return y + LabelGap + FieldHeight;
        }

        dd.SetParent(card, false);
        TopLeft(dd, x, y + LabelGap, width, FieldHeight);

        Paint(dd, FieldBorder);
        RectTransform fill = Find(dd, "Fill");
        if (fill == null)
        {
            fill = NewRect("Fill", dd);
            fill.SetSiblingIndex(0);
        }
        StretchFull(fill);
        fill.offsetMin = new Vector2(1f, 1f);
        fill.offsetMax = new Vector2(-1f, -1f);
        Paint(fill, FieldFill);

        var lbl = dd.Find("Label") as RectTransform;
        if (lbl != null)
        {
            lbl.anchorMin = Vector2.zero;
            lbl.anchorMax = Vector2.one;
            lbl.offsetMin = new Vector2(18f, 0f);
            lbl.offsetMax = new Vector2(-42f, 0f);
            var t = lbl.GetComponent<TMP_Text>();
            if (t != null) { t.color = TextWhite; t.fontSize = 20f; }
        }

        // Design-time caption only: the dropdown's label is driven by its options, so setting the
        // text directly would be overwritten. NetworkUIController.SetupVehicleDropdown clears these
        // and fills in the real vehicle names when the screen starts.
        var dropdown = dd.GetComponent<TMP_Dropdown>();
        if (dropdown != null)
        {
            dropdown.ClearOptions();
            dropdown.AddOptions(new System.Collections.Generic.List<string> { "Select vehicle type" });
            dropdown.RefreshShownValue();
        }

        var arrow = dd.Find("Arrow") as RectTransform;
        if (arrow != null)
        {
            arrow.anchorMin = new Vector2(1f, 0.5f);
            arrow.anchorMax = new Vector2(1f, 0.5f);
            arrow.pivot = new Vector2(1f, 0.5f);
            arrow.anchoredPosition = new Vector2(-16f, 0f);
            arrow.sizeDelta = new Vector2(20f, 20f);
            var img = arrow.GetComponent<Image>();
            if (img != null) img.color = LabelGrey;
        }

        return y + LabelGap + FieldHeight;
    }

    private static float BuildRoleRow(RectTransform card, NetworkUIController controller, float y)
    {
        const float cardH = 168f;
        float inner = CardWidthInner();
        float gap = 34f;
        float w = (inner - gap * 2f) / 3f;

        string[] names = { "Host", "Client", "Viewer" };
        string[] icons = { EntryScreenIcons.HostPath, EntryScreenIcons.ClientPath, EntryScreenIcons.ViewerPath };

        var backgrounds = new Image[3];
        var iconImages = new Image[3];
        var labels = new TMP_Text[3];

        for (int i = 0; i < 3; i++)
        {
            // Always reuse the three buttons that already exist - creating them here instead would
            // leave the originals behind as duplicates, still wired to connect on click.
            RectTransform option = FindDeep(card.root, names[i]);
            if (option == null)
            {
                Debug.LogWarning("[EntryScreenSkin] Role button '" + names[i] + "' not found - skipping.");
                continue;
            }
            option.SetParent(card, false);
            TopLeft(option, Pad + i * (w + gap), y, w, cardH);

            // Outer image is the border - that is what the selector tints cyan - and a 1px inset
            // child carries the constant dark fill.
            var bg = option.GetComponent<Image>();
            if (bg == null) bg = option.gameObject.AddComponent<Image>();
            bg.sprite = RoundedSprite();
            bg.type = Image.Type.Sliced;
            bg.color = i == 0 ? Accent : FieldBorder;
            backgrounds[i] = bg;

            RectTransform optionFill = Find(option, "Fill");
            if (optionFill == null)
            {
                optionFill = NewRect("Fill", option);
                optionFill.SetSiblingIndex(0);
            }
            StretchFull(optionFill);
            optionFill.offsetMin = new Vector2(2f, 2f);
            optionFill.offsetMax = new Vector2(-2f, -2f);
            Paint(optionFill, FieldFill);
            var fillImg = optionFill.GetComponent<Image>();
            fillImg.raycastTarget = false;

            var btn = option.GetComponent<Button>();
            if (btn == null) btn = option.gameObject.AddComponent<Button>();
            btn.targetGraphic = bg;
            btn.transition = Selectable.Transition.None;
            WireRole(btn, controller, i);

            RectTransform iconRect = Find(option, "Icon") ?? NewRect("Icon", option);
            iconRect.anchorMin = new Vector2(0.5f, 1f);
            iconRect.anchorMax = new Vector2(0.5f, 1f);
            iconRect.pivot = new Vector2(0.5f, 1f);
            iconRect.anchoredPosition = new Vector2(0f, -34f);
            iconRect.sizeDelta = new Vector2(52f, 52f);
            var iconImg = iconRect.GetComponent<Image>();
            if (iconImg == null) iconImg = iconRect.gameObject.AddComponent<Image>();
            iconImg.sprite = AssetDatabase.LoadAssetAtPath<Sprite>(icons[i]);
            iconImg.preserveAspect = true;
            iconImg.raycastTarget = false;
            iconImg.color = i == 0 ? Accent : LabelGrey;
            iconImages[i] = iconImg;

            // The original label lives on a child called "Text (TMP)"; reuse it if it is there.
            var existing = option.Find("Text (TMP)");
            TMP_Text label = existing != null ? existing.GetComponent<TMP_Text>() : null;
            if (label == null)
                label = GetOrAddText(option, "Text (TMP)", names[i], 26f, LabelGrey, TextAlignmentOptions.Center);

            label.text = names[i];
            label.fontSize = 26f;
            label.alignment = TextAlignmentOptions.Center;
            // Host is the default role, so paint the initial state here too - ConnectionRoleSelector
            // only repaints from OnEnable, which means edit mode would otherwise show it unstyled.
            label.color = i == 0 ? Accent : LabelGrey;
            label.raycastTarget = false;
            var lr = label.rectTransform;
            lr.anchorMin = new Vector2(0f, 0f);
            lr.anchorMax = new Vector2(1f, 0f);
            lr.pivot = new Vector2(0.5f, 0f);
            lr.anchoredPosition = new Vector2(0f, 26f);
            lr.sizeDelta = new Vector2(0f, 34f);
            labels[i] = label;
        }

        var selector = card.GetComponentInParent<ConnectionRoleSelector>();
        if (selector == null)
            selector = controller.gameObject.AddComponent<ConnectionRoleSelector>();

        var sel = new SerializedObject(selector);
        sel.FindProperty("controller").objectReferenceValue = controller;
        SetArray(sel.FindProperty("cards"), backgrounds);
        SetArray(sel.FindProperty("icons"), iconImages);
        SetArray(sel.FindProperty("labels"), labels);

        // Set the colours explicitly rather than leaning on the field initialisers. A component that
        // has already been serialised keeps its stored values, so editing the defaults in C# would
        // not reach it - which showed up as the selector repainting the cyan border dark navy at
        // runtime while the Editor looked correct.
        sel.FindProperty("cardIdle").colorValue = FieldBorder;
        sel.FindProperty("cardSelected").colorValue = Accent;
        sel.FindProperty("contentIdle").colorValue = LabelGrey;
        sel.FindProperty("contentSelected").colorValue = Accent;

        sel.ApplyModifiedPropertiesWithoutUndo();

        return y + cardH;
    }

    private static void BuildLaunch(RectTransform card, NetworkUIController controller, float y)
    {
        RectTransform launch = Find(card, "Launch") ?? NewRect("Launch", card);
        TopLeft(launch, Pad, y, CardWidthInner(), 86f);

        var img = launch.GetComponent<Image>();
        if (img == null) img = launch.gameObject.AddComponent<Image>();
        img.sprite = RoundedSprite();
        img.type = Image.Type.Sliced;
        img.color = LaunchFill;

        var btn = launch.GetComponent<Button>();
        if (btn == null) btn = launch.gameObject.AddComponent<Button>();
        btn.targetGraphic = img;
        WireLaunch(btn, controller);

        var label = GetOrAddText(launch, "Text (TMP)", "LAUNCH SIMULATION", 30f, Color.white,
                                 TextAlignmentOptions.Center);
        label.fontStyle = FontStyles.Bold;
        label.characterSpacing = 8f;
        StretchFull(label.rectTransform);
    }

    /// <summary>
    /// Small build-version label in the bottom-right corner, matching the one already shown in the
    /// main simulation HUD (<see cref="BuildVersionUI"/>). Reuses that same component rather than a
    /// literal string, so it always reflects <c>Application.version</c> - one place to bump, not two.
    /// </summary>
    private static void BuildVersionLabel(RectTransform root)
    {
        // Readable rather than decorative: at 16px in PlaceholderGrey this landed in the corner the
        // letterboxed backdrop left uncovered, dark grey over the live scene, and was invisible.
        var label = GetOrAddText(root, "Version", "v", 18f, LabelGrey, TextAlignmentOptions.Right);

        var rt = label.rectTransform;
        rt.anchorMin = new Vector2(1f, 0f);
        rt.anchorMax = new Vector2(1f, 0f);
        rt.pivot = new Vector2(1f, 0f);
        rt.anchoredPosition = new Vector2(-24f, 16f);
        rt.sizeDelta = new Vector2(160f, 24f);
        rt.SetAsLastSibling();

        if (label.GetComponent<BuildVersionUI>() == null)
            label.gameObject.AddComponent<BuildVersionUI>();
    }

    /// <summary>The exception and connecting panels must stay above the new card.</summary>
    private static void RaiseOverlays(NetworkUIController controller)
    {
        var so = new SerializedObject(controller);
        foreach (var n in new[] { "exeptionPanel", "connectionOverlayPanel" })
        {
            var go = so.FindProperty(n).objectReferenceValue as GameObject;
            if (go != null) go.transform.SetAsLastSibling();
        }
    }

    // ---------------------------------------------------------------- wiring

    private static void WireRole(Button btn, NetworkUIController controller, int role)
    {
        for (int i = btn.onClick.GetPersistentEventCount() - 1; i >= 0; i--)
            UnityEditor.Events.UnityEventTools.RemovePersistentListener(btn.onClick, i);

        UnityEditor.Events.UnityEventTools.AddIntPersistentListener(
            btn.onClick, controller.SelectRole, role);
    }

    private static void WireLaunch(Button btn, NetworkUIController controller)
    {
        for (int i = btn.onClick.GetPersistentEventCount() - 1; i >= 0; i--)
            UnityEditor.Events.UnityEventTools.RemovePersistentListener(btn.onClick, i);

        UnityEditor.Events.UnityEventTools.AddPersistentListener(btn.onClick, controller.OnClickLaunch);
    }

    private static void SetArray<T>(SerializedProperty prop, T[] values) where T : Object
    {
        prop.arraySize = values.Length;
        for (int i = 0; i < values.Length; i++)
            prop.GetArrayElementAtIndex(i).objectReferenceValue = values[i];
    }

    // ---------------------------------------------------------------- small helpers

    private static Sprite RoundedSprite()
    {
        return AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
    }

    private static RectTransform Find(Transform parent, string name)
    {
        var t = parent.Find(name);
        return t as RectTransform;
    }

    /// <summary>
    /// Finds an existing widget anywhere under the screen. The controls start out as children of
    /// the root and end up inside the card once this tool has run, so a direct child lookup only
    /// works the first time - and on the second run it would quietly build a duplicate instead.
    /// </summary>
    private static RectTransform FindDeep(Transform root, string name)
    {
        if (root.name == name) return root as RectTransform;

        for (int i = 0; i < root.childCount; i++)
        {
            var hit = FindDeep(root.GetChild(i), name);
            if (hit != null) return hit;
        }
        return null;
    }

    private static RectTransform NewRect(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        return (RectTransform)go.transform;
    }

    private static void StretchFull(RectTransform rt)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
    }

    /// <summary>Places a rect by its top-left corner, in pixels from the parent's top-left.</summary>
    private static void TopLeft(RectTransform rt, float x, float y, float w, float h)
    {
        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(0f, 1f);
        rt.pivot = new Vector2(0f, 1f);
        rt.anchoredPosition = new Vector2(x, -y);
        rt.sizeDelta = new Vector2(w, h);
    }

    private static void Paint(RectTransform rt, Color color)
    {
        var img = rt.GetComponent<Image>();
        if (img == null) img = rt.gameObject.AddComponent<Image>();
        img.sprite = RoundedSprite();
        img.type = Image.Type.Sliced;
        img.color = color;
    }

    private static TMP_Text GetOrAddText(Transform parent, string name, string text, float size,
                                         Color color, TextAlignmentOptions align)
    {
        var existing = parent.Find(name);
        TextMeshProUGUI t = existing != null ? existing.GetComponent<TextMeshProUGUI>() : null;

        if (t == null)
        {
            var rt = existing as RectTransform ?? NewRect(name, parent);
            t = rt.GetComponent<TextMeshProUGUI>();
            if (t == null) t = rt.gameObject.AddComponent<TextMeshProUGUI>();
        }

        t.text = text;
        t.fontSize = size;
        t.color = color;
        t.alignment = align;
        t.raycastTarget = false;
        return t;
    }
}
