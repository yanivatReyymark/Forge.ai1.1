#if UNITY_EDITOR

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class PipelineAdjustment
{
    private const string HdrpPrefix = "com.unity.render-pipelines.high-definition";
    private const string UrpPrefix  = "com.unity.render-pipelines.universal";


    [MenuItem("Tools/RenderPipeline/Lidar asset URP Adjustment")]
    public static void AdjustUrp()
    {
        AdjustRenderPipelinePackage(UrpPrefix, "URP", "Runtime/UniversalRenderPipeline.cs");
    }

    [MenuItem("Tools/RenderPipeline/Lidar asset HDRP Adjustment")]
    public static void AdjustHdrp()
    {
        AdjustRenderPipelinePackage(HdrpPrefix, "HDRP", "Runtime/RenderPipeline/HDRenderPipeline.cs");
    }

    public static void AdjustRenderPipelinePackage(string pipelinePrefix, string pipelineName, string renderPipelineFilePath)
    {
        string projectRoot = Directory.GetParent(Application.dataPath).FullName;
        string packagesPath = Path.Combine(projectRoot, "Packages");
        string packageCachePath = Path.Combine(projectRoot, "Library", "PackageCache");
        string pipelinePackageTarget = "";

        // Check if already already embedded
        bool alreadyExistsInPackages = Directory
            .GetDirectories(packagesPath)
            .Select(Path.GetFileName)
            .Any(name => name.StartsWith(pipelinePrefix));

        if (alreadyExistsInPackages)
        {
            UnityEngine.Debug.Log($"{pipelineName} package already exists in Packages (any version). Skipping copy.");
            pipelinePackageTarget = Path.Combine(packagesPath, Directory.GetDirectories(packagesPath).Select(Path.GetFileName).First(name => name.StartsWith(pipelinePrefix)));
        }
        else
        {
            if (!Directory.Exists(packageCachePath))
            {
                UnityEngine.Debug.LogError("PackageCache folder not found.");
                return;
            }

            // Find render pipeline package in cache (any version)
            string pipelinePackageSource = Directory
                .GetDirectories(packageCachePath, pipelinePrefix + "@*")
                .FirstOrDefault();

            if (pipelinePackageSource == null)
            {
                UnityEngine.Debug.LogError($"{pipelineName} package not found in PackageCache.");
                return;
            }


            // Save intent before copying

            pipelinePackageTarget = Path.Combine(packagesPath, pipelinePrefix);

            EditorPrefs.SetBool("AdjustPipeline_AfterEmbed", true);
            EditorPrefs.SetString("AdjustPipeline_Prefix", pipelinePrefix);
            EditorPrefs.SetString("AdjustPipeline_Name", pipelineName);
            EditorPrefs.SetString("AdjustPipeline_File", renderPipelineFilePath);
            EditorPrefs.SetString("AdjustPipeline_TargetFolder", pipelinePackageTarget);

            // Target folder (no version suffix -> embedded package)
            
            FolderCopier.CopyFolder(pipelinePackageSource.Replace('\\', '/'), pipelinePackageTarget.Replace('\\', '/'));

            AssetDatabase.Refresh();
            EditorApplication.delayCall += () =>
            {
                UnityEditor.Compilation.CompilationPipeline.RequestScriptCompilation();
            };

        }
    }

    private static void RestartUnityWithProject(string projectPath)
    {
        // Save all modified scenes
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            return;

        // Get Unity editor path
        string unityEditorPath = EditorApplication.applicationPath;

        // Prepare process info to restart Unity with the same project
        ProcessStartInfo startInfo = new ProcessStartInfo
        {
            FileName = unityEditorPath,
            Arguments = $"-projectPath \"{projectPath}\"",
            UseShellExecute = true
        };

        // Start new Unity process
        try
        {
            Process.Start(startInfo);
        }
        catch (Exception e)
        {
            UnityEngine.Debug.LogError("Failed to restart Unity: " + e);
            return;
        }

        // Exit current editor instance
        EditorApplication.Exit(0);
    }
}

[InitializeOnLoad]
public static class PipelineAdjustmentPostEmbed
{
    private const string codeBlockForRenderMethod = @"
        // [Reyymark addition codeblock] - render all cameras with override shader without all HDRP/URP heavy stuff
        // The camera override shader should be encoded into its name as: name=""Camera Name|$|Shader Name""

        List<Camera> otherCameras = new List<Camera>();
        Dictionary<string, Shader> shaderCache = new Dictionary<string, Shader>();

        foreach (Camera camera in cameras)
        {
            string[] parts = camera.name.Split(new string[] { ""|$|"" }, StringSplitOptions.None);
            if (parts.Length == 2 && camera.cameraType == CameraType.Game)
            {
                string shaderName = parts[1].Trim();
                if (!shaderCache.TryGetValue(shaderName, out Shader overrideShader))
                {
                    overrideShader = Shader.Find(shaderName);
                    if (overrideShader != null)
                        shaderCache[shaderName] = overrideShader;
                    else
                    {
                        UnityEngine.Debug.LogWarning($""Override shader not found: {shaderName} for camera {camera.name}"");
                        continue;
                    }
                }

                CommandBuffer cameraBuffer = new CommandBuffer { name = ""Render Camera"" };
                cameraBuffer.BeginSample(""Render Camera"");

                renderContext.SetupCameraProperties(camera);

                if (!camera.TryGetCullingParameters(out ScriptableCullingParameters cullingParameters))
                    continue;

                CullingResults cullingResults = renderContext.Cull(ref cullingParameters);

                DrawingSettings drawingSettings = new DrawingSettings();
                drawingSettings.SetShaderPassName(0, new ShaderTagId(""DepthOnly""));
                drawingSettings.SetShaderPassName(1, new ShaderTagId(""SRPDefaultUnlit""));
                drawingSettings.SetShaderPassName(2, new ShaderTagId(""Vertex""));
                drawingSettings.overrideShader = overrideShader;

                FilteringSettings filteringSettings = new FilteringSettings(RenderQueueRange.all);
                renderContext.DrawRenderers(cullingResults, ref drawingSettings, ref filteringSettings);

                cameraBuffer.EndSample(""Render Camera"");
                renderContext.ExecuteCommandBuffer(cameraBuffer);
                cameraBuffer.Clear();
                renderContext.Submit();
            }
            else
            {
                otherCameras.Add(camera); // Keep regular cameras
            }
        }

        cameras = otherCameras;";


    static PipelineAdjustmentPostEmbed()
    {
        if (!EditorPrefs.GetBool("AdjustPipeline_AfterEmbed"))
            return;

        EditorPrefs.DeleteKey("AdjustPipeline_AfterEmbed");

        string prefix                = EditorPrefs.GetString("AdjustPipeline_Prefix");
        string name                  = EditorPrefs.GetString("AdjustPipeline_Name");
        string file                  = EditorPrefs.GetString("AdjustPipeline_File");
        string pipelinePackageTarget = EditorPrefs.GetString("AdjustPipeline_TargetFolder");

        EditorPrefs.DeleteKey("AdjustPipeline_AfterEmbed");
        EditorPrefs.DeleteKey("AdjustPipeline_Prefix");
        EditorPrefs.DeleteKey("AdjustPipeline_Name");
        EditorPrefs.DeleteKey("AdjustPipeline_File");
        EditorPrefs.DeleteKey("AdjustPipeline_TargetFolder");

        ContinueAdjust(prefix, name, file, pipelinePackageTarget);
    }

    static void ContinueAdjust(string pipelinePrefix, string pipelineName, string renderPipelineFilePath, string pipelinePackageTarget)
    {
        string projectRoot = Directory.GetParent(Application.dataPath).FullName;
        string packagesPath = Path.Combine(projectRoot, "Packages");

        string renderPipelineCsFile = Path.Combine(pipelinePackageTarget, renderPipelineFilePath);

        int insertLine = DetectLargeRenderMethod(
            renderPipelineCsFile,
            "[Reyymark addition codeblock]",
            out bool alreadyEmbedded
        );

        if (insertLine > 0 && !alreadyEmbedded)
            InjectCodeBlockAtLine(renderPipelineCsFile, insertLine, codeBlockForRenderMethod);

        AssetDatabase.Refresh();

        UnityEngine.Debug.Log($"{pipelineName} adjusted successfully.");
    }

    private static int DetectLargeRenderMethod(string renderPipelineCsFile, string signature, out bool foundSignature)
    {
        foundSignature = false;

        if (!File.Exists(renderPipelineCsFile))
        {
            UnityEngine.Debug.LogError($"File not found: {renderPipelineCsFile}");
            return -1;
        }

        string[] lines = File.ReadAllLines(renderPipelineCsFile);
        bool inRenderMethod = false;
        bool bodyStarted = false;
        int braceDepth = 0;
        int renderStartLine = -1;
        int bodyStartedLine = -1;

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];

            // Detect Render method signature
            if (!inRenderMethod && line.Contains(" Render(") && line.Contains("ScriptableRenderContext") && line.Contains("List<Camera> cameras"))
            {
                inRenderMethod = true;
                renderStartLine = i;
                bodyStarted = false;
                braceDepth = 0;
            }

            if (inRenderMethod)
            {
                // Start counting braces only after the first '{'
                if (!bodyStarted)
                {
                    if (line.Contains("{"))
                    {
                        bodyStarted = true;
                        bodyStartedLine = i + 1;
                        // Count all braces on this line
                        braceDepth += line.Count(c => c == '{');
                        braceDepth -= line.Count(c => c == '}');
                    }
                }
                else
                {
                    // Count all braces
                    braceDepth += line.Count(c => c == '{');
                    braceDepth -= line.Count(c => c == '}');

                    if (line.Contains(signature))
                        foundSignature = true;
                }

                // Method ends if brace depth is zero or negative (safer)
                if (bodyStarted && braceDepth <= 0)
                {
                    int methodLength = i - renderStartLine + 1;
                    if (methodLength > 50)
                    {
                        UnityEngine.Debug.Log($"Detected large Render method starting at line {renderStartLine + 1} (length {methodLength} lines).");
                        return bodyStartedLine;
                    }
                    else
                    {
                        // Small Render method, reset state to look for next candidate
                        inRenderMethod = false;
                    }
                }
            }
        }

        UnityEngine.Debug.LogWarning("No Render method with more than 100 lines found.");
        return -1;
    }

    private static void InjectCodeBlockAtLine(string filePath, int insertAfterLine, string codeBlock)
    {
        if (!File.Exists(filePath))
        {
            UnityEngine.Debug.LogError($"File not found: {filePath}");
            return;
        }

        string[] lines = File.ReadAllLines(filePath);
        List<string> newLines = new List<string>();

        for (int i = 0; i < lines.Length; i++)
        {
            newLines.Add(lines[i]);

            // Insert code block after the detected line (1-based)
            if (i == insertAfterLine - 1)
            {
                newLines.Add(codeBlock);
            }
        }

        File.WriteAllLines(filePath, newLines);
        UnityEngine.Debug.Log($"Injected code block into {filePath} after line {insertAfterLine}.");
        UnityEditor.AssetDatabase.Refresh();

        // Force Unity to recompile the modified script
        UnityEditor.AssetDatabase.ImportAsset(filePath, UnityEditor.ImportAssetOptions.ForceUpdate);
        UnityEditor.AssetDatabase.Refresh();
    }

}

#endif