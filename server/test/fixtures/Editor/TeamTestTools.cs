using System;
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
}
