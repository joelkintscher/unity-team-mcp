using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcp
{
    /// <summary>Keeps recent console messages, merged by text, across script reloads.</summary>
    [InitializeOnLoad]
    internal static class ConsoleLog
    {
        internal class Entry
        {
            public int Seq;
            public int Level; // 0 log, 1 warning, 2 error
            public string Message;
            public string Stack;
            public int Count;

            /// <summary>
            /// Whether it comes from the editor alone. Unity has bugs of its own, for example in its search of new projects.
            /// </summary>
            public bool IsFromEditor()
            {
                var lines = Stack.Split('\n').Select(l => l.Trim()).Where(l => l != "").ToArray();
                return lines.Any(l => l.StartsWith("UnityEditor.")) &&
                       lines.All(l => l.StartsWith("UnityEditor.") || l.StartsWith("UnityEngine.") || l.StartsWith("System."));
            }
        }

        private const string Key = "UnityMcp.Console";
        private const int Capacity = 500;
        private static readonly Regex CompileError = new Regex(@"^\S.*\(\d+,\d+\): error \w+:");

        private static readonly object Gate = new object();
        private static readonly LinkedList<Entry> Entries = new LinkedList<Entry>();
        private static readonly Dictionary<string, LinkedListNode<Entry>> ByText =
            new Dictionary<string, LinkedListNode<Entry>>();
        private static int seq;

        static ConsoleLog()
        {
            foreach (var entry in JsonConvert.DeserializeObject<List<Entry>>(SessionState.GetString(Key, "[]")))
            {
                ByText[TextOf(entry)] = Entries.AddLast(entry);
                seq = entry.Seq;
            }
            Application.logMessageReceivedThreaded += Add;
            // When the game ends, Unity stops passing messages on, although Add is still registered.
            EditorApplication.playModeStateChanged += state =>
            {
                if (state != PlayModeStateChange.EnteredEditMode) return;
                Application.logMessageReceivedThreaded -= Add;
                Application.logMessageReceivedThreaded += Add;
            };
            AssemblyReloadEvents.beforeAssemblyReload += () =>
            {
                lock (Gate) SessionState.SetString(Key, JsonConvert.SerializeObject(Entries));
            };
        }

        /// <summary>Unity reports the ones that are still there again.</summary>
        public static void ForgetCompileErrors()
        {
            lock (Gate)
            {
                foreach (var entry in Entries.Where(e => e.Level == 2 && CompileError.IsMatch(e.Message)).ToArray())
                {
                    ByText.Remove(TextOf(entry));
                    Entries.Remove(entry);
                }
            }
        }

        public static int LastSeq
        {
            get { lock (Gate) return seq; }
        }

        public static List<Entry> Since(int after, int minLevel)
        {
            lock (Gate) return Entries.Where(e => e.Seq > after && e.Level >= minLevel).ToList();
        }

        public static JToken Read(JObject p)
        {
            var level = (string)p["level"] == "error" ? 2 : (string)p["level"] == "log" ? 0 : 1;
            var found = Since((int?)p["since"] ?? 0, level);
            var limit = (int?)p["limit"] ?? 30;
            return new JObject
            {
                ["entries"] = ToJson(found.Skip(found.Count - limit)),
                ["omitted"] = Mathf.Max(0, found.Count - limit),
                ["lastSeq"] = LastSeq,
            };
        }

        public static JArray ToJson(IEnumerable<Entry> entries) => new JArray(entries.Select(e =>
        {
            var json = new JObject
            {
                ["seq"] = e.Seq,
                ["level"] = e.Level == 2 ? "error" : e.Level == 1 ? "warning" : "log",
                ["message"] = e.Message.Length > 2000 ? e.Message.Substring(0, 2000) + "..." : e.Message,
            };
            if (e.Count > 1) json["count"] = e.Count;
            // The first lines lead to the project's code; plain logs do not need them.
            if (e.Level > 0) json["stack"] = string.Join("\n", e.Stack.Split('\n').Where(l => l.Trim() != "").Take(6));
            return json;
        }));

        private static string TextOf(Entry e) => e.Level + e.Message + "\n" + e.Stack;

        private static void Add(string message, string stack, LogType type)
        {
            var entry = new Entry
            {
                Level = type == LogType.Log ? 0 : type == LogType.Warning ? 1 : 2,
                Message = message ?? "",
                Stack = stack ?? "",
                Count = 1,
            };
            var text = TextOf(entry);
            lock (Gate)
            {
                entry.Seq = ++seq;
                if (ByText.TryGetValue(text, out var known))
                {
                    entry.Count += known.Value.Count;
                    Entries.Remove(known);
                }
                ByText[text] = Entries.AddLast(entry);
                if (Entries.Count <= Capacity) return;
                ByText.Remove(TextOf(Entries.First.Value));
                Entries.RemoveFirst();
            }
        }
    }
}
