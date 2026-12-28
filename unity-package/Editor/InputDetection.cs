using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace UnityMcp
{
    /// <summary>Finds out whether the simulated input of playtests reaches this game.</summary>
    internal static class InputDetection
    {
        // Set by Unity from Project Settings > Player > Active Input Handling.
#if ENABLE_INPUT_SYSTEM && ENABLE_LEGACY_INPUT_MANAGER
        private const string Handling = "both";
#elif ENABLE_INPUT_SYSTEM
        private const string Handling = "new";
#else
        private const string Handling = "old";
#endif

        private static JObject report;

        /// <summary>
        /// playtestInput is "ready", "limited" (some or all scripts do not notice simulated input) or "unavailable".
        /// Computed once per script reload, which is also when the answer can change.
        /// </summary>
        public static JObject Report() => report ??= Detect();

        public static string State => (string)Report()["playtestInput"];
        public static string Hint => (string)Report()["hint"];

        private static JObject Detect()
        {
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath("Packages/com.unity.inputsystem");
            var oldScripts = new List<string>();
            var newScripts = 0;
            foreach (var file in Directory.EnumerateFiles(Application.dataPath, "*.cs", SearchOption.AllDirectories))
            {
                var path = "Assets" + file.Substring(Application.dataPath.Length).Replace('\\', '/');
                if (path.Contains("/Editor/")) continue; // Not part of the game.
                InputUsage.Scan(File.ReadAllText(file), out var usesOld, out var usesNew);
                if (usesOld) oldScripts.Add(path);
                if (usesNew) newScripts++;
            }

            string state = "ready", hint = null;
            if (Playtest.Input == null)
            {
                state = "unavailable";
                hint = package == null
                    ? "Install the Input System package and set Project Settings > Player > Active Input Handling to Both."
                    : Handling == "old"
                        ? "Set Project Settings > Player > Active Input Handling to Both."
                        : "The Input System package is older than 1.4. Update it.";
                if (oldScripts.Count > 0) hint += " The scripts in oldInputScripts must then read input through the Input System.";
            }
            else if (oldScripts.Count > 0)
            {
                state = "limited";
                hint = Handling == "new"
                    ? "The scripts in oldInputScripts use UnityEngine.Input, which throws with the current Active Input Handling. Port them to the Input System."
                    : (newScripts == 0 ? "All" : "Some") +
                      " input is read through UnityEngine.Input, which does not see simulated keys. Port the scripts in oldInputScripts to the Input System.";
            }

            var result = new JObject
            {
                ["activeHandling"] = Handling,
                ["package"] = package?.version,
                ["newInputScripts"] = newScripts,
                ["oldInputScriptCount"] = oldScripts.Count,
                ["oldInputScripts"] = new JArray(oldScripts.Take(10)),
                ["playtestInput"] = state,
            };
            if (hint != null) result["hint"] = hint;
            return result;
        }
    }
}
