using System;
using System.Runtime.InteropServices;
using UnityEngine;

public class BuildWindowChanger : MonoBehaviour
{
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
    [DllImport("user32.dll")]
    private static extern bool SetWindowText(IntPtr hwnd, string lpString);

    [DllImport("user32.dll")]
    private static extern IntPtr GetActiveWindow();
#endif

    public static void SetTitle(string title)
    {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        IntPtr hwnd = GetActiveWindow();
        SetWindowText(hwnd, title);
#endif
    }
}