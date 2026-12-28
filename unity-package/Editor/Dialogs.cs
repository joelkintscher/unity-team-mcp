using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace UnityMcp
{
    /// <summary>
    /// Finds a dialog that keeps the editor waiting for the user, so that agents learn about it instead of running into a
    /// timeout. Works from any thread. Only implemented for Windows.
    /// </summary>
    internal static class Dialogs
    {
#if UNITY_EDITOR_WIN
        private const uint GetText = 0x000D;
        private const uint AbortIfHung = 0x0002;

        private delegate bool Visit(IntPtr window, IntPtr parameter);

        [DllImport("user32.dll")] private static extern bool EnumWindows(Visit visit, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, Visit visit, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeout(
            IntPtr window, uint message, IntPtr size, StringBuilder text, uint flags, uint milliseconds, out IntPtr result);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();

        /// <summary>Title, text and buttons of the open dialog, or null.</summary>
        public static string Describe()
        {
            string found = null;
            var own = GetCurrentProcessId();
            EnumWindows((window, _) =>
            {
                GetWindowThreadProcessId(window, out var process);
                if (process == own && IsWindowVisible(window) && ClassOf(window) == "#32770") found = Read(window);
                return found == null;
            }, IntPtr.Zero);
            return found;
        }

        private static string Read(IntPtr dialog)
        {
            var texts = new List<string> { TextOf(dialog) };
            var buttons = new List<string>();
            var progress = false;
            EnumChildWindows(dialog, (child, _) =>
            {
                var kind = ClassOf(child);
                progress |= kind == "msctls_progress32";
                var text = IsWindowVisible(child) ? TextOf(child) : "";
                if (text != "") (kind == "Button" ? buttons : texts).Add(kind == "Button" ? $"[{text.Replace("&", "")}]" : text);
                return true;
            }, IntPtr.Zero);
            // A progress bar goes away by itself.
            return progress || buttons.Count == 0 ? null : $"{string.Join(" - ", texts)} {string.Join(" ", buttons)}";
        }

        private static string ClassOf(IntPtr window)
        {
            var name = new StringBuilder(64);
            GetClassName(window, name, name.Capacity);
            return name.ToString();
        }

        private static string TextOf(IntPtr window)
        {
            var text = new StringBuilder(1000);
            SendMessageTimeout(window, GetText, (IntPtr)text.Capacity, text, AbortIfHung, 200, out _);
            return Regex.Replace(text.ToString(), @"\s+", " ").Trim();
        }
#else
        public static string Describe() => null;
#endif
    }
}
