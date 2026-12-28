using System;
using System.Globalization;

namespace UnityEngine
{
    public struct Vector2 { public float x, y; public Vector2(float x, float y) { this.x = x; this.y = y; } }
    public struct Vector2Int { public int x, y; public Vector2Int(int x, int y) { this.x = x; this.y = y; } }
    public struct Vector3Int { public int x, y, z; public Vector3Int(int x, int y, int z) { this.x = x; this.y = y; this.z = z; } }
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public static Vector3 one => new Vector3(1, 1, 1);
        public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
    }
    public struct Vector4 { public float x, y, z, w; public Vector4(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; } }
    public struct Color { public float r, g, b, a; public Color(float r, float g, float b, float a = 1) { this.r = r; this.g = g; this.b = b; this.a = a; } }
    public struct Quaternion
    {
        public Vector3 euler;
        public Vector3 eulerAngles => euler;
        public static Quaternion Euler(Vector3 v) => new Quaternion { euler = v };
    }
    public struct Rect { public float x, y, width, height; public Rect(float x, float y, float w, float h) { this.x = x; this.y = y; width = w; height = h; } }
    public struct Bounds { public Vector3 center, size; public Bounds(Vector3 center, Vector3 size) { this.center = center; this.size = size; } }
    public struct LayerMask
    {
        public int value;
        private static readonly string[] Names = { "Default", "TransparentFX", "Ignore Raycast", "", "Water", "UI", "Enemy" };
        public static int NameToLayer(string name) => Array.IndexOf(Names, name);
        public static string LayerToName(int layer) => layer < Names.Length ? Names[layer] : "";
    }
    public static class Mathf
    {
        public static int Min(int a, int b) => Math.Min(a, b);
        public static float Min(float a, float b) => Math.Min(a, b);
        public static int Max(int a, int b) => Math.Max(a, b);
        public static float Max(float a, float b) => Math.Max(a, b);
    }
    public static class ColorUtility
    {
        public static bool TryParseHtmlString(string s, out Color color)
        {
            color = default;
            if (s == "red") { color = new Color(1, 0, 0); return true; }
            if (s.Length != 7 || s[0] != '#' || !int.TryParse(s.Substring(1), NumberStyles.HexNumber, null, out var n)) return false;
            color = new Color((n >> 16 & 255) / 255f, (n >> 8 & 255) / 255f, (n & 255) / 255f);
            return true;
        }
    }
}
