using UnityEngine;
using UnityEditor;
using System.IO;

public static class ThermalPaletteGenerator
{
    private const int Width = 256;
    private const int Height = 1;
    private const string OutputPath = "Assets/_Project/Textures/ThermalPalettes";

    [MenuItem("Tools/Thermal/Generate Palettes")]
    public static void GenerateAllPalettes()
    {
        if (!Directory.Exists(OutputPath))
            Directory.CreateDirectory(OutputPath);

        GenerateWhiteHot();
        GenerateBlackHot();
        GenerateIronbow();

        AssetDatabase.Refresh();
        Debug.Log("Thermal palettes generated in " + OutputPath);
    }

    private static void GenerateWhiteHot()
    {
        var texture = new Texture2D(Width, Height, TextureFormat.RGB24, false);
        var pixels = new Color[Width];

        for (int i = 0; i < Width; i++)
        {
            float t = i / (float)(Width - 1);
            // Simple linear grayscale: cold = black, hot = white
            pixels[i] = new Color(t, t, t);
        }

        texture.SetPixels(pixels);
        texture.Apply();
        SaveTexture(texture, "ThermalPalette_WhiteHot.png");
        Object.DestroyImmediate(texture);
    }

    private static void GenerateBlackHot()
    {
        var texture = new Texture2D(Width, Height, TextureFormat.RGB24, false);
        var pixels = new Color[Width];

        for (int i = 0; i < Width; i++)
        {
            float t = i / (float)(Width - 1);
            // Inverted: cold = white, hot = black
            float v = 1f - t;
            pixels[i] = new Color(v, v, v);
        }

        texture.SetPixels(pixels);
        texture.Apply();
        SaveTexture(texture, "ThermalPalette_BlackHot.png");
        Object.DestroyImmediate(texture);
    }

    private static void GenerateIronbow()
    {
        var texture = new Texture2D(Width, Height, TextureFormat.RGB24, false);
        var pixels = new Color[Width];

        // Ironbow palette: black -> blue -> magenta -> red -> orange -> yellow -> white
        Color[] keyColors =
        {
            new Color(0.00f, 0.00f, 0.00f), // Black (coldest)
            new Color(0.00f, 0.00f, 0.50f), // Dark blue
            new Color(0.50f, 0.00f, 0.50f), // Magenta
            new Color(0.80f, 0.00f, 0.00f), // Red
            new Color(1.00f, 0.50f, 0.00f), // Orange
            new Color(1.00f, 1.00f, 0.00f), // Yellow
            new Color(1.00f, 1.00f, 1.00f), // White (hottest)
        };

        float[] keyPositions = { 0f, 0.15f, 0.35f, 0.55f, 0.70f, 0.85f, 1f };

        for (int i = 0; i < Width; i++)
        {
            float t = i / (float)(Width - 1);
            pixels[i] = SampleGradient(keyColors, keyPositions, t);
        }

        texture.SetPixels(pixels);
        texture.Apply();
        SaveTexture(texture, "ThermalPalette_Ironbow.png");
        Object.DestroyImmediate(texture);
    }

    private static Color SampleGradient(Color[] colors, float[] positions, float t)
    {
        for (int i = 0; i < positions.Length - 1; i++)
        {
            if (t >= positions[i] && t <= positions[i + 1])
            {
                float localT = (t - positions[i]) / (positions[i + 1] - positions[i]);
                return Color.Lerp(colors[i], colors[i + 1], localT);
            }
        }
        return colors[colors.Length - 1];
    }

    private static void SaveTexture(Texture2D texture, string filename)
    {
        byte[] bytes = texture.EncodeToPNG();
        string fullPath = Path.Combine(OutputPath, filename);
        File.WriteAllBytes(fullPath, bytes);

        AssetDatabase.ImportAsset(fullPath);
        var importer = AssetImporter.GetAtPath(fullPath) as TextureImporter;
        if (importer != null)
        {
            importer.textureType = TextureImporterType.Default;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.filterMode = FilterMode.Bilinear;
            importer.mipmapEnabled = false;
            importer.sRGBTexture = false;
            importer.SaveAndReimport();
        }
    }
}
