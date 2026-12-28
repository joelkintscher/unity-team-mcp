using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace UnityMcp
{
    /// <summary>Starts test runs. Implemented in a separate assembly because the Test Framework package is optional.</summary>
    public interface ITestRunner
    {
        /// <summary>Returns an id for Cancel. Names are full test names or prefixes; empty runs everything.</summary>
        string Run(bool playMode, string[] names);
        void Cancel(string run);
        /// <summary>True until the framework has cleaned up, which includes opening the previous scenes again.</summary>
        bool Busy { get; }
    }

    public class TestOutcome
    {
        public string Name;
        public string Status; // Passed, Failed, Skipped, Inconclusive
        public string Message;
        public string Stack;
    }

    /// <summary>Keeps track of a test run across the script reloads that play mode tests cause.</summary>
    [InitializeOnLoad]
    public static class TestRuns
    {
        private class Run
        {
            public string Id;
            public string FrameworkId;
            public double Started;
            public double Timeout;
            public JObject Report;
        }

        private const string Key = "UnityMcp.TestRun";
        private const int MaxFailures = 30;

        public static ITestRunner Runner;
        private static Run run;

        static TestRuns()
        {
            var saved = SessionState.GetString(Key, "");
            if (saved != "") run = JsonConvert.DeserializeObject<Run>(saved);
            EditorApplication.update += () =>
            {
                if (run != null && run.Report == null && EditorApplication.timeSinceStartup - run.Started > run.Timeout)
                    Abort($"Timed out after {run.Timeout}s.");
            };
        }

        internal static JToken Start(JObject p)
        {
            EditorCommands.RequireEditMode();
            if (Runner == null) throw new CommandException("The project does not have the Test Framework package.");
            if (run != null && run.Report == null) throw new CommandException("Another test run has not finished yet.");
            EditorCommands.RequireCompiled();
            // The framework would ask the user whether to save, and the editor would hang until they answer.
            var dirty = Scenes.Open().Where(s => s.isDirty).Select(s => s.path == "" ? "(unsaved scene)" : s.path).ToArray();
            if (dirty.Length > 0)
                throw new CommandException($"Unsaved changes in {string.Join(", ", dirty)}. Save them with unity_edit (save_scene) first.");

            run = new Run
            {
                Id = (string)p["id"],
                Started = EditorApplication.timeSinceStartup,
                Timeout = (double)p["timeout"],
            };
            Save();
            var playMode = (string)p["mode"] == "play";
            var names = p["tests"]?.Select(t => (string)t).ToArray() ?? new string[0];
            // Answer first; the run may reload this assembly.
            Bridge.AfterAnswer(() =>
            {
                if (run.Report != null) return; // Stopped already.
                try
                {
                    run.FrameworkId = Runner.Run(playMode, names);
                    Save();
                }
                catch (Exception e)
                {
                    Failed($"The Test Framework could not start: {e.Message}");
                }
            });
            return true;
        }

        internal static JToken Status(JObject p)
        {
            if (run == null || run.Id != (string)p["id"]) return new JObject { ["state"] = "unknown" };
            // The last result arrives before play mode ends and the previous scenes are open again.
            if (run.Report == null || EditorApplication.isPlayingOrWillChangePlaymode || Runner != null && Runner.Busy) return new JObject { ["state"] = "running" };
            return new JObject { ["state"] = "finished", ["report"] = run.Report.DeepClone() };
        }

        internal static JToken Stop(JObject p)
        {
            if (run == null || run.Id != (string)p["id"] || run.Report != null) return false;
            Abort("Stopped.");
            return true;
        }

        /// <summary>Called by the runner when all tests are through.</summary>
        public static void Finished(IReadOnlyList<TestOutcome> outcomes)
        {
            if (run == null || run.Report != null) return; // Started by the user in the Test Runner window.
            var failed = outcomes.Where(o => o.Status == "Failed").ToArray();
            var report = new JObject
            {
                ["passed"] = outcomes.Count > 0 && failed.Length == 0,
                ["counts"] = JObject.FromObject(outcomes.GroupBy(o => o.Status).ToDictionary(g => g.Key, g => g.Count())),
                ["seconds"] = Math.Round(EditorApplication.timeSinceStartup - run.Started, 1),
                ["failures"] = new JArray(failed.Take(MaxFailures).Select(o => new JObject
                {
                    ["test"] = o.Name,
                    ["message"] = o.Message,
                    ["stack"] = o.Stack,
                })),
            };
            if (failed.Length > MaxFailures) report["omitted"] = failed.Length - MaxFailures;
            if (outcomes.Count == 0) report["reason"] = "No test matched. Check the names and the mode (edit or play).";
            Report(report);
        }

        /// <summary>Called by the runner when the run could not take place.</summary>
        public static void Failed(string reason)
        {
            if (run != null && run.Report == null) Report(new JObject { ["passed"] = false, ["reason"] = reason });
        }

        private static void Abort(string reason)
        {
            if (run.FrameworkId != null) Runner?.Cancel(run.FrameworkId);
            Report(new JObject { ["passed"] = false, ["reason"] = reason });
        }

        private static void Report(JObject report)
        {
            run.Report = report;
            Save();
        }

        private static void Save() => SessionState.SetString(Key, JsonConvert.SerializeObject(run));
    }
}
