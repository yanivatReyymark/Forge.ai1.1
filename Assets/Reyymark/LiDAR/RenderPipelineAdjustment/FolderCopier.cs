using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using UnityEngine;

public static class FolderCopier
{
    /// <summary>
    /// Copies a folder from source to destination using system shell commands.
    /// Works on Windows, macOS, and Linux.
    /// </summary>
    /// <param name="sourceDir">Full path to source directory</param>
    /// <param name="destDir">Full path to destination directory</param>
    public static void CopyFolder(string sourceDir, string destDir)
    {
        if (string.IsNullOrEmpty(sourceDir) || string.IsNullOrEmpty(destDir))
        {
            UnityEngine.Debug.LogError("Source or destination path is null or empty!");
            return;
        }

        if (!System.IO.Directory.Exists(sourceDir))
        {
            UnityEngine.Debug.LogError($"Source directory does not exist: {sourceDir}");
            return;
        }

        // Determine OS
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            RunWindowsCopy(sourceDir, destDir);
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ||
                 RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            RunUnixCopy(sourceDir, destDir);
        }
        else
        {
            UnityEngine.Debug.LogError("Unsupported OS for folder copy.");
        }
    }

    private static void RunWindowsCopy(string source, string dest)
    {
        // /E = copy all subdirectories including empty
        // /I = assume destination is a folder
        // /Y = overwrite without prompt
        string args = $"/C xcopy \"{source}\" \"{dest}\" /E /I /Y";

        ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", args)
        {
            CreateNoWindow = true,
            UseShellExecute = false
        };

        try
        {
            Process proc = Process.Start(psi);
            proc.WaitForExit();
            UnityEngine.Debug.Log($"Folder copied from {source} to {dest} on Windows!");
        }
        catch (Exception e)
        {
            UnityEngine.Debug.LogError($"Failed to copy folder on Windows: {e}");
        }
    }

    private static void RunUnixCopy(string source, string dest)
    {
        // -R = recursive, -f = force overwrite
        string args = $"-c \"cp -Rf '{source}' '{dest}'\"";

        ProcessStartInfo psi = new ProcessStartInfo("/bin/bash", args)
        {
            CreateNoWindow = true,
            UseShellExecute = false
        };

        try
        {
            Process proc = Process.Start(psi);
            proc.WaitForExit();
            UnityEngine.Debug.Log($"Folder copied from {source} to {dest} on Unix!");
        }
        catch (Exception e)
        {
            UnityEngine.Debug.LogError($"Failed to copy folder on Unix: {e}");
        }
    }
}
