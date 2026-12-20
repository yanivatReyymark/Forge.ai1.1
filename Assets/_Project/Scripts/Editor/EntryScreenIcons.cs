using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Generates the three Connect As icons as sprite assets: a server stack (Host), a node graph
/// (Client) and an eye (Viewer).
///
/// They are drawn here rather than imported because the project has no icon set, and approximating
/// them out of UI rectangles reads as a placeholder. Everything is painted white with alpha, so a
/// single asset serves both the idle and selected states - <see cref="ConnectionRoleSelector"/>
/// just tints the Image.
///
/// Re-running overwrites the PNGs, so the shapes can be tuned by editing the constants and calling
/// the menu item again.
/// </summary>
public static class EntryScreenIcons
{
    public const string IconFolder = "Assets/_Project/UI/Icons";
    private const int Size = 128;

    public static string HostPath => IconFolder + "/icon_host.png";
    public static string ClientPath => IconFolder + "/icon_client.png";
    public static string ViewerPath => IconFolder + "/icon_viewer.png";

    [MenuItem("Tools/UI/Regenerate Entry Screen Icons")]
    public static void Generate()
    {
        Directory.CreateDirectory(IconFolder);

        Write(HostPath, DrawHost);
        Write(ClientPath, DrawClient);
        Write(ViewerPath, DrawViewer);

        AssetDatabase.Refresh();

        foreach (var path in new[] { HostPath, ClientPath, ViewerPath })
            ImportAsSprite(path);

        Debug.Log("[EntryScreenIcons] Wrote 3 icons to " + IconFolder);
    }

    /// <summary>Ensures the icons exist, generating them only when missing.</summary>
    public static void EnsureGenerated()
    {
        if (AssetDatabase.LoadAssetAtPath<Sprite>(HostPath) == null)
            Generate();
    }

    private static void Write(string path, System.Func<float, float, float> shape)
    {
        var tex = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
        var px = new Color32[Size * Size];

        // 3x3 supersampling - these are thin strokes, and aliasing on them is very visible at
        // the small size the cards render them.
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                float a = 0f;
                for (int sy = 0; sy < 3; sy++)
                    for (int sx = 0; sx < 3; sx++)
                    {
                        float u = (x + (sx + 0.5f) / 3f) / Size;
                        float v = (y + (sy + 0.5f) / 3f) / Size;
                        a += Mathf.Clamp01(shape(u, 1f - v));
                    }

                a /= 9f;
                px[y * Size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
            }
        }

        tex.SetPixels32(px);
        tex.Apply();
        File.WriteAllBytes(path, tex.EncodeToPNG());
        Object.DestroyImmediate(tex);
    }

    private static void ImportAsSprite(string path)
    {
        var imp = AssetImporter.GetAtPath(path) as TextureImporter;
        if (imp == null) return;

        imp.textureType = TextureImporterType.Sprite;
        imp.spriteImportMode = SpriteImportMode.Single;
        imp.alphaIsTransparency = true;
        imp.mipmapEnabled = false;
        imp.filterMode = FilterMode.Bilinear;
        imp.SaveAndReimport();
    }

    // --- shape helpers, all in 0..1 space, returning coverage ---

    private static float Rect(float u, float v, float x0, float y0, float x1, float y1)
    {
        return (u >= x0 && u <= x1 && v >= y0 && v <= y1) ? 1f : 0f;
    }

    private static float RectOutline(float u, float v, float x0, float y0, float x1, float y1, float t)
    {
        if (Rect(u, v, x0, y0, x1, y1) <= 0f) return 0f;
        bool inner = u > x0 + t && u < x1 - t && v > y0 + t && v < y1 - t;
        return inner ? 0f : 1f;
    }

    private static float Disc(float u, float v, float cx, float cy, float r)
    {
        float d = Mathf.Sqrt((u - cx) * (u - cx) + (v - cy) * (v - cy));
        return d <= r ? 1f : 0f;
    }

    private static float Ring(float u, float v, float cx, float cy, float r, float t)
    {
        float d = Mathf.Sqrt((u - cx) * (u - cx) + (v - cy) * (v - cy));
        return (d <= r && d >= r - t) ? 1f : 0f;
    }

    private static float Segment(float u, float v, float ax, float ay, float bx, float by, float t)
    {
        float dx = bx - ax, dy = by - ay;
        float len2 = dx * dx + dy * dy;
        float s = len2 <= 0f ? 0f : Mathf.Clamp01(((u - ax) * dx + (v - ay) * dy) / len2);
        float px = ax + s * dx, py = ay + s * dy;
        float d = Mathf.Sqrt((u - px) * (u - px) + (v - py) * (v - py));
        return d <= t * 0.5f ? 1f : 0f;
    }

    // --- the three icons ---

    /// <summary>Server stack: three racks, each with a status dot.</summary>
    private static float DrawHost(float u, float v)
    {
        float a = 0f;
        float t = 0.035f;

        for (int i = 0; i < 3; i++)
        {
            float y0 = 0.16f + i * 0.245f;
            a = Mathf.Max(a, RectOutline(u, v, 0.18f, y0, 0.82f, y0 + 0.19f, t));
            a = Mathf.Max(a, Disc(u, v, 0.29f, y0 + 0.095f, 0.032f));
            a = Mathf.Max(a, Rect(u, v, 0.56f, y0 + 0.078f, 0.72f, y0 + 0.112f));
        }

        return a;
    }

    /// <summary>Node graph: one node above two, joined - the shape used for a connected client.</summary>
    private static float DrawClient(float u, float v)
    {
        float a = 0f;
        float r = 0.105f;
        float stroke = 0.036f;

        Vector2 top = new Vector2(0.5f, 0.20f);
        Vector2 left = new Vector2(0.22f, 0.74f);
        Vector2 right = new Vector2(0.78f, 0.74f);

        a = Mathf.Max(a, Segment(u, v, top.x, top.y, left.x, left.y, stroke));
        a = Mathf.Max(a, Segment(u, v, top.x, top.y, right.x, right.y, stroke));
        a = Mathf.Max(a, Segment(u, v, left.x, left.y, right.x, right.y, stroke));

        // Punch the nodes out of the lines, then draw the rings, so the joints stay clean.
        if (Disc(u, v, top.x, top.y, r + 0.012f) > 0f
            || Disc(u, v, left.x, left.y, r + 0.012f) > 0f
            || Disc(u, v, right.x, right.y, r + 0.012f) > 0f)
            a = 0f;

        a = Mathf.Max(a, Ring(u, v, top.x, top.y, r, stroke));
        a = Mathf.Max(a, Ring(u, v, left.x, left.y, r, stroke));
        a = Mathf.Max(a, Ring(u, v, right.x, right.y, r, stroke));

        return a;
    }

    /// <summary>Eye: two arcs meeting at the corners, with an iris.</summary>
    private static float DrawViewer(float u, float v)
    {
        float a = 0f;
        float stroke = 0.038f;

        // The lids are arcs of two large circles centred well above and below the icon.
        float cyUp = 0.5f + 0.62f;
        float cyDn = 0.5f - 0.62f;
        float rad = 0.80f;

        float dUp = Mathf.Sqrt((u - 0.5f) * (u - 0.5f) + (v - cyUp) * (v - cyUp));
        float dDn = Mathf.Sqrt((u - 0.5f) * (u - 0.5f) + (v - cyDn) * (v - cyDn));

        bool inSpan = u > 0.09f && u < 0.91f;
        if (inSpan && Mathf.Abs(dUp - rad) <= stroke * 0.5f) a = 1f;
        if (inSpan && Mathf.Abs(dDn - rad) <= stroke * 0.5f) a = 1f;

        a = Mathf.Max(a, Ring(u, v, 0.5f, 0.5f, 0.175f, stroke));
        a = Mathf.Max(a, Disc(u, v, 0.5f, 0.5f, 0.072f));

        return a;
    }
}
