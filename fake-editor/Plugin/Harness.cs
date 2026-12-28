using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcp
{
    internal static class Screenshots
    {
        public static object Take(JObject p) => new JObject { ["image"] = "anBn", ["mime"] = "image/jpeg", ["shows"] = (string)p["view"] };
        public static Func<byte[]> CaptureGame(int size)
        {
            var polls = 0;
            return () => ++polls < 3 ? null : new byte[] { 1, 2, 3 };
        }
    }

    [InitializeOnLoad]
    internal class HarnessInput : IPlaytestInput
    {
        static HarnessInput()
        {
            Playtest.Input = new HarnessInput();
            Playtest.ClickUi = o => o.name = "Clicked";
        }
        public void Begin() { }
        public void SetKeys(IReadOnlyList<string> keys) { FakeInput.Keys.Clear(); FakeInput.Keys.UnionWith(keys); }
        public void SetMouse(Vector2 position, bool left, bool right) { }
        public void End() => FakeInput.Keys.Clear();
    }

    /// <summary>Plays the role of the Test Framework, including the script reload in the middle of play mode tests.</summary>
    [InitializeOnLoad]
    internal class HarnessTests : ITestRunner
    {
        private const string Key = "Harness.Tests";
        static HarnessTests()
        {
            TestRuns.Runner = new HarnessTests();
            var pending = SessionState.GetString(Key, "");
            if (pending == "") return;
            SessionState.SetString(Key, "");
            EditorApplication.delayCall += () => Finish(pending.Split(','));
        }
        public string Run(bool playMode, string[] names)
        {
            if (names.Contains("Hang")) return "id";
            if (!playMode) Finish(names);
            else
            {
                SessionState.SetString(Key, string.Join(",", names));
                EditorApplication.ReloadScripts();
            }
            return "id";
        }
        public void Cancel(string run) => Debug.Log("cancelled " + run);
        private static void Finish(string[] names) => TestRuns.Finished(names.Where(n => n != "None").Select(n => new TestOutcome
        {
            Name = n, Status = n.StartsWith("Bad") ? "Failed" : "Passed", Message = n.StartsWith("Bad") ? "Expected 1" : null,
        }).ToList());
    }
}
