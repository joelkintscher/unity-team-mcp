using System;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEditor;
using UnityEngine;

public static class TeamTestTools
{
    public static void Undo() => UnityEditor.Undo.PerformUndo();

    public static string Bake(int times, Vector3 at, string label = "none")
    {
        Debug.Log("baking " + label);
        return times + "x at " + at.y;
    }

    public static void Fail() => throw new InvalidOperationException("no light");


#if UNITY_EDITOR_WIN
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string kind, string title);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr a, IntPtr b);

    /// <summary>Opens a real dialog and answers it like a user would, but only after a while.</summary>
    public static void Ask(int seconds)
    {
        new Thread(() =>
        {
            Thread.Sleep(seconds * 1000);
            PostMessage(FindWindow("#32770", "Team test"), 0x0010, IntPtr.Zero, IntPtr.Zero);
        }) { IsBackground = true }.Start();
        EditorUtility.DisplayDialog("Team test", "Really?", "Yes", "No");
    }
#endif
}
