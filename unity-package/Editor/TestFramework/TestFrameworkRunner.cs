using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.TestTools.TestRunner.Api;
using UnityEngine;

namespace UnityMcp
{
    [InitializeOnLoad]
    internal class TestFrameworkRunner : ITestRunner, IErrorCallbacks
    {
        static TestFrameworkRunner()
        {
            var runner = new TestFrameworkRunner();
            TestRuns.Runner = runner;
            // Registered on every script reload, or the results of play mode tests would be lost.
            TestRunnerApi.RegisterTestCallback(runner);
        }

        public string Run(bool playMode, string[] names)
        {
            var filter = new Filter { testMode = playMode ? TestMode.PlayMode : TestMode.EditMode };
            // Group names are regular expressions on the full name. "(" starts the arguments of a test case.
            if (names.Length > 0) filter.groupNames = names.Select(n => $"^{Regex.Escape(n)}($|[.(+])").ToArray();
            return ScriptableObject.CreateInstance<TestRunnerApi>().Execute(new ExecutionSettings(filter));
        }

        public void Cancel(string run) => TestRunnerApi.CancelTestRun(run);

        // Not public, but nothing else tells when the framework is done. Without it, results count as the end.
        public bool Busy => IsRunActive?.Invoke(null, null) is true;

        private static readonly MethodInfo IsRunActive = typeof(TestRunnerApi).GetMethod(
            "IsRunActive", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, null, new System.Type[0], null);

        public void RunStarted(ITestAdaptor tests) { }
        public void TestStarted(ITestAdaptor test) { }
        public void TestFinished(ITestResultAdaptor result) { }
        public void OnError(string message) => TestRuns.Failed(message);

        public void RunFinished(ITestResultAdaptor result)
        {
            var outcomes = new List<TestOutcome>();
            Collect(result, outcomes);
            TestRuns.Finished(outcomes);
        }

        private static void Collect(ITestResultAdaptor result, List<TestOutcome> outcomes)
        {
            if (result.HasChildren)
            {
                foreach (var child in result.Children) Collect(child, outcomes);
                return;
            }
            if (result.Test.IsSuite) return;
            outcomes.Add(new TestOutcome
            {
                Name = result.FullName,
                Status = result.TestStatus.ToString(),
                Message = result.Message,
                Stack = result.StackTrace,
            });
        }
    }
}
