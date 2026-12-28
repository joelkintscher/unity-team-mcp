using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace UnityMcp
{
    /// <summary>Simulated input. Implemented in a separate assembly because the Input System package is optional.</summary>
    public interface IPlaytestInput
    {
        void Begin();
        /// <summary>Holds exactly these keys. Called again on every update while they stay pressed.</summary>
        void SetKeys(IReadOnlyList<string> keys);
        void SetMouse(Vector2 position, bool left, bool right);
        /// <summary>Releases everything and restores the project's settings.</summary>
        void End();
    }

    /// <summary>
    /// Plays the game step by step. Entering play mode usually reloads all scripts, so the test is kept in SessionState
    /// and picked up again afterwards.
    /// </summary>
    [InitializeOnLoad]
    public static class Playtest
    {
        private enum Phase { Entering, Playing, Leaving, Finished }

        private class Run
        {
            public string Id;
            public Phase Phase;
            public JObject Test;
            public double PhaseStarted;
            public string PreviousStartScene;
            public int ConsoleStart;
            public JObject Report;
            public List<string> Images = new List<string>(); // Labels; image n is n.jpg.
            public string Library; // The compiled "code" steps.
        }

        private class StepFailed : Exception
        {
            public StepFailed(string message) : base(message) { }
        }

        private const string Key = "UnityMcp.Playtest";
        private const int MaxImages = 8;
        private const int ImageSize = 1024;

        public static IPlaytestInput Input;
        public static Action<GameObject> ClickUi;

        private static Run run;

        // Only valid while playing.
        private static IEnumerator<object> script;
        private static string failure;
        private static JArray steps;
        private static JObject currentStep;
        private static float stepStarted;
        private static bool inputStarted;
        private static bool keepsRunning;
        private static bool previousRunInBackground;
        private static int firstFrame;
        private static float firstTime;
        private static float worstFrame;
        private static PerformanceRecorder performance;
        private static Hotspots hotspots;
        private static Queue<System.Reflection.MethodInfo> code;

        static Playtest()
        {
            var saved = SessionState.GetString(Key, "");
            if (saved != "") run = JsonConvert.DeserializeObject<Run>(saved);
            if (run != null && run.Phase == Phase.Playing) Leave(false, "Scripts were recompiled during the test.");
            EditorApplication.update += Update;
        }

        internal static object Start(JObject test)
        {
            EditorCommands.RequireEditMode();
            if (run != null && run.Phase != Phase.Finished) throw new CommandException("Another playtest is still running.");
            EditorCommands.RequireCompiled();
            foreach (var step in (JArray)test["steps"]) RequireSupport((string)step["do"]);
            if (test["scene"] != null && AssetDatabase.LoadAssetAtPath<SceneAsset>((string)test["scene"]) == null)
                throw new CommandException($"There is no scene at \"{test["scene"]}\".");

            var snippets = test["steps"].Select((step, i) => ($"step {i + 1}", (string)step["code"], (string)step["do"]))
                .Where(s => s.Item3 == "code").Select(s => (s.Item1, s.Item2)).ToArray();
            if (snippets.Length == 0) return Start(test, null);
            var compilation = new CodeRunner.Compilation(snippets);
            return new Pending
            {
                Poll = () =>
                {
                    var library = compilation.Poll();
                    if (library == null) return null;
                    EditorCommands.RequireEditMode();
                    return Start(test, library);
                },
            };
        }

        private static JToken Start(JObject test, string library)
        {
            var startScene = test["scene"] == null ? null : AssetDatabase.LoadAssetAtPath<SceneAsset>((string)test["scene"]);
            var previous = EditorSceneManager.playModeStartScene;
            run = new Run
            {
                Id = (string)test["id"],
                Test = test,
                Library = library,
                PreviousStartScene = previous == null ? "" : AssetDatabase.GetAssetPath(previous),
            };
            if (startScene != null) EditorSceneManager.playModeStartScene = startScene;
            run.ConsoleStart = ConsoleLog.LastSeq; // Before Awake and Start, whose errors count too.
            Enter(Phase.Entering);
            // Answer first; entering play mode reloads this assembly.
            Bridge.AfterAnswer(() =>
            {
                if (run.Phase != Phase.Entering) return; // Stopped already.
                // Screenshots need a game view that renders.
                EditorApplication.ExecuteMenuItem("Window/General/Game");
                EditorApplication.EnterPlaymode();
            });
            return true;
        }

        internal static JToken Status(JObject p)
        {
            if (run == null || run.Id != (string)p["id"]) return new JObject { ["state"] = "unknown" };
            if (run.Phase != Phase.Finished) return new JObject { ["state"] = "running" };
            var report = (JObject)run.Report.DeepClone();
            report["images"] = new JArray(run.Images.Select((label, i) => new JObject
            {
                ["label"] = label,
                ["image"] = Convert.ToBase64String(File.ReadAllBytes(ImageFile(i))),
                ["mime"] = "image/jpeg",
            }));
            return new JObject { ["state"] = "finished", ["report"] = report };
        }

        internal static JToken Stop(JObject p)
        {
            if (run == null || run.Id != (string)p["id"] || run.Phase >= Phase.Leaving) return false;
            Leave(false, "Stopped.");
            return true;
        }

        private static void RequireSupport(string kind)
        {
            if (Input == null && SimulatesInput(kind))
                throw new CommandException($"\"{kind}\" cannot simulate input in this project. {InputDetection.Hint}");
            if (ClickUi == null && kind == "click_ui") throw new CommandException("\"click_ui\" needs the uGUI package.");
        }

        private static bool SimulatesInput(string kind) => kind == "hold" || kind == "mouse" || kind == "monkey";

        private static void Enter(Phase phase)
        {
            run.Phase = phase;
            run.PhaseStarted = EditorApplication.timeSinceStartup;
            SessionState.SetString(Key, JsonConvert.SerializeObject(run));
        }

        private static void Update()
        {
            if (run == null) return;
            var elapsed = EditorApplication.timeSinceStartup - run.PhaseStarted;
            switch (run.Phase)
            {
                case Phase.Entering:
                    if (EditorApplication.isPlaying) KeepRunning();
                    if (EditorApplication.isPlaying && Time.frameCount > 1) Begin();
                    else if (elapsed > 60) Leave(false, "Unity did not enter play mode.");
                    break;
                case Phase.Playing:
                    if (!EditorApplication.isPlaying) Leave(false, "Play mode was stopped from outside.");
                    else if (elapsed > (double)run.Test["timeout"]) Leave(false, $"Timed out in step {steps.Count}.");
                    else Advance();
                    break;
                case Phase.Leaving:
                    if (EditorApplication.isPlayingOrWillChangePlaymode)
                    {
                        EditorApplication.ExitPlaymode();
                        break;
                    }
                    EditorSceneManager.playModeStartScene = run.PreviousStartScene == ""
                        ? null
                        : AssetDatabase.LoadAssetAtPath<SceneAsset>(run.PreviousStartScene);
                    if (run.Library != null) CodeRunner.Delete(run.Library);
                    Enter(Phase.Finished);
                    break;
            }
        }

        /// <summary>The user may be working in another window, where the game would stand still, even before its first frame.</summary>
        private static void KeepRunning()
        {
            if (keepsRunning) return;
            keepsRunning = true;
            previousRunInBackground = Application.runInBackground;
            Application.runInBackground = true;
        }

        private static void Begin()
        {
            Enter(Phase.Playing);
            Directory.CreateDirectory(Path.GetDirectoryName(ImageFile(0)));
            steps = new JArray();
            currentStep = null;
            firstFrame = Time.frameCount;
            firstTime = Time.unscaledTime;
            worstFrame = 0;
            performance = new PerformanceRecorder();
            hotspots = (bool?)run.Test["profile"] ?? false ? new Hotspots() : null;
            code = run.Library == null ? null : new Queue<System.Reflection.MethodInfo>(CodeRunner.Load(run.Library));
            failure = null;
            script = Script();
            if (Input == null) return;
            inputStarted = true;
            Input.Begin();
        }

        private static void Advance()
        {
            EditorApplication.isPaused = false; // The console's "Error Pause" would stall the test.
            worstFrame = Mathf.Max(worstFrame, Time.unscaledDeltaTime);
            performance.Sample();
            try
            {
                if (failure == null && !(bool)run.Test["allowErrors"] && ConsoleLog.Since(run.ConsoleStart, 2).Any(e => !e.IsFromEditor()))
                    throw new StepFailed("The console shows errors.");
                if (script.MoveNext()) return;
                Leave(failure == null, failure);
            }
            catch (Exception e) when (failure == null)
            {
                failure = e is StepFailed || e is CommandException ? e.Message : e.ToString();
                if (currentStep != null)
                {
                    currentStep["ok"] = false;
                    currentStep["reason"] = failure;
                }
                script.Dispose();
                script = FailureScreenshot();
            }
            catch (Exception)
            {
                Leave(false, failure); // Only the screenshot failed; the original failure is what matters.
            }
        }

        private static void Leave(bool passed, string reason)
        {
            script?.Dispose();
            script = null;
            if (inputStarted)
            {
                inputStarted = false;
                Input.End();
            }
            if (keepsRunning)
            {
                keepsRunning = false;
                Application.runInBackground = previousRunInBackground;
            }
            var started = steps != null;
            var seconds = started ? Time.unscaledTime - firstTime : 0;
            run.Report = new JObject { ["passed"] = passed };
            if (reason != null) run.Report["reason"] = reason;
            if (InputDetection.State == "limited" && run.Test["steps"].Any(s => SimulatesInput((string)s["do"])))
                run.Report["inputWarning"] = InputDetection.Hint;
            if (started)
            {
                run.Report["steps"] = steps;
                run.Report["seconds"] = Math.Round(seconds, 1);
                run.Report["performance"] = performance.Finish();
                run.Report["performance"]["averageFps"] = seconds > 0 ? Math.Round((Time.frameCount - firstFrame) / seconds) : 0;
                run.Report["performance"]["worstFrameMs"] = Math.Round(worstFrame * 1000);
                if (hotspots != null) run.Report["performance"]["hotspots"] = hotspots.Finish();
                run.Report["console"] = ConsoleLog.ToJson(ConsoleLog.Since(run.ConsoleStart, 1).Take(20));
            }
            steps = null;
            Enter(Phase.Leaving);
            EditorApplication.ExitPlaymode();
        }

        private static IEnumerator<object> FailureScreenshot()
        {
            var capture = Screenshots.CaptureGame(ImageSize);
            var deadline = Time.unscaledTime + 3;
            byte[] jpg;
            while ((jpg = capture()) == null && Time.unscaledTime < deadline) yield return null;
            if (jpg != null) AddImage("At the failure", jpg);
        }

        private static IEnumerator<object> Script()
        {
            foreach (var step in ((JArray)run.Test["steps"]).Cast<JObject>())
            {
                currentStep = new JObject { ["do"] = step["do"] };
                steps.Add(currentStep);
                stepStarted = Time.unscaledTime;
                using (var work = Perform(step))
                    while (work.MoveNext()) yield return null;
                currentStep["ok"] = true;
                yield return null;
            }
        }

        private static IEnumerator<object> Perform(JObject step)
        {
            var duration = (float?)step["seconds"] ?? 0;
            string seen;
            switch ((string)step["do"])
            {
                case "wait":
                    while (Elapsed < duration) yield return null;
                    break;

                case "assert":
                    currentStep["check"] = Check.Describe(step);
                    if (!Check.Holds(step, out seen)) throw new StepFailed($"Expected {Check.Describe(step)}, but {seen}.");
                    break;

                case "wait_until":
                    currentStep["check"] = Check.Describe(step);
                    var limit = (float?)step["timeout"] ?? 10;
                    while (!Check.Holds(step, out seen))
                    {
                        if (Elapsed > limit)
                            throw new StepFailed($"Waited {limit}s for {Check.Describe(step)}, but {seen}.");
                        yield return null;
                    }
                    currentStep["after"] = Math.Round(Elapsed, 2);
                    break;

                case "hold":
                    var held = step["keys"].Select(k => (string)k).ToList();
                    currentStep["keys"] = step["keys"];
                    var startFrame = Time.frameCount;
                    // At least two frames, or the game could miss the press.
                    while (Elapsed < duration || Time.frameCount < startFrame + 2)
                    {
                        Input.SetKeys(held);
                        yield return null;
                    }
                    Input.SetKeys(Array.Empty<string>());
                    break;

                case "mouse":
                    var view = Handles.GetMainGameViewSize();
                    var position = new Vector2((float)step["at"][0] * view.x, (float)step["at"][1] * view.y);
                    var button = (string)step["click"];
                    Input.SetMouse(position, false, false);
                    if (button == null) break;
                    foreach (var pressed in new[] { true, false })
                    {
                        for (var frame = Time.frameCount; Time.frameCount < frame + 2;) yield return null;
                        Input.SetMouse(position, pressed && button == "left", pressed && button == "right");
                    }
                    break;

                case "click_ui":
                    currentStep["object"] = step["object"];
                    var element = Scenes.FindAnywhere((string)step["object"]);
                    if (element == null) throw new StepFailed($"{step["object"]} does not exist.");
                    ClickUi(element);
                    break;

                case "code":
                    var invocation = new Invocation("The code", code.Dequeue());
                    while (!invocation.IsDone) yield return null;
                    var returned = invocation.Returned;
                    currentStep["returned"] = returned;
                    if (returned.Type == JTokenType.Boolean && !(bool)returned) throw new StepFailed("The code returned false.");
                    break;

                case "screenshot":
                    if (run.Images.Count >= MaxImages) throw new StepFailed($"At most {MaxImages} screenshots per test.");
                    var capture = Screenshots.CaptureGame(ImageSize);
                    byte[] jpg;
                    while ((jpg = capture()) == null) yield return null;
                    AddImage((string)step["label"] ?? $"Step {steps.Count}", jpg);
                    break;

                case "monkey":
                    var seed = (int?)step["seed"] ?? Environment.TickCount;
                    currentStep["seed"] = seed;
                    var random = new System.Random(seed);
                    var keys = step["keys"].Select(k => (string)k).ToArray();
                    while (Elapsed < duration)
                    {
                        // One or two keys, or none for a moment, held for 0.1 to 0.6 seconds.
                        var pick = Enumerable.Range(0, random.Next(3)).Select(_ => keys[random.Next(keys.Length)]).Distinct().ToList();
                        var until = Elapsed + 0.1f + (float)random.NextDouble() * 0.5f;
                        while (Elapsed < until && Elapsed < duration)
                        {
                            Input.SetKeys(pick);
                            yield return null;
                        }
                    }
                    Input.SetKeys(Array.Empty<string>());
                    break;

                default:
                    throw new StepFailed("Unknown step. Update the Unity package and the MCP server together.");
            }
        }

        private static float Elapsed => Time.unscaledTime - stepStarted;

        private static void AddImage(string label, byte[] jpg)
        {
            File.WriteAllBytes(ImageFile(run.Images.Count), jpg);
            run.Images.Add(label);
        }

        private static string ImageFile(int index) => Path.Combine(Bridge.StateDir, "playtests", run.Id, $"{index}.jpg");
    }
}
