using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcp
{
    /// <summary>Looks for mistakes that neither the compiler nor the console reports.</summary>
    internal static class HealthCheck
    {
        private const double StepSeconds = 0.05;

        /// <summary>Lists each finding once per scene or prefab, however many objects share it.</summary>
        private class Findings
        {
            private readonly Dictionary<string, int> more = new Dictionary<string, int>();
            private readonly List<(string key, string text)> entries = new List<(string, string)>();

            public int Count => entries.Count;

            public void Add(string text) => entries.Add((text, text));

            public void Add(string container, Transform at, string what)
            {
                var key = $"{container}\n{what}";
                if (more.ContainsKey(key))
                {
                    more[key]++;
                    return;
                }
                more[key] = 0;
                entries.Add((key, $"{container}#{Scenes.PathOf(at)}: {what}"));
            }

            public JArray ToJson(int limit) => new JArray(entries.Take(limit).Select(e =>
                more.TryGetValue(e.key, out var n) && n > 0 ? $"{e.text} (and {n} more here)" : e.text));
        }

        private class Report
        {
            public readonly Findings Problems = new Findings();
            public readonly Findings Unassigned = new Findings();
            public readonly Findings Notes = new Findings();
        }

        public static object Run(JObject p)
        {
            var limit = (int?)p["limit"] ?? 100;
            var report = new Report();
            foreach (var scene in Scenes.Open())
            {
                var where = scene.path == "" ? "(unsaved scene)" : scene.path;
                foreach (var root in scene.GetRootGameObjects()) Inspect(root, where, report);
            }
            InspectSetup(report);

            var prefabs = (bool?)p["prefabs"] ?? false
                ? AssetDatabase.FindAssets("t:Prefab", new[] { "Assets" }).Select(AssetDatabase.GUIDToAssetPath).ToArray()
                : new string[0];
            var next = 0;
            return new Pending
            {
                Poll = () =>
                {
                    var end = EditorApplication.timeSinceStartup + StepSeconds;
                    while (next < prefabs.Length && EditorApplication.timeSinceStartup < end)
                    {
                        var path = prefabs[next++];
                        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                        if (prefab == null) report.Problems.Add($"{path}: the prefab cannot be loaded");
                        else Inspect(prefab, path, report);
                    }
                    if (next < prefabs.Length) return null;
                    return new JObject
                    {
                        ["ok"] = report.Problems.Count == 0,
                        ["problems"] = report.Problems.ToJson(limit),
                        ["unassignedFields"] = report.Unassigned.ToJson(limit),
                        ["notes"] = report.Notes.ToJson(limit),
                        ["omitted"] = Math.Max(0, report.Problems.Count - limit) + Math.Max(0, report.Unassigned.Count - limit),
                        ["prefabsChecked"] = prefabs.Length,
                    };
                },
            };
        }

        private static void Inspect(GameObject root, string container, Report report)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                var o = t.gameObject;
                void Problem(string what) => report.Problems.Add(container, t, what);

                // Applies to everything inside of the instance; its root is enough.
                if (PrefabUtility.IsPrefabAssetMissing(o) && (t.parent == null || !PrefabUtility.IsPrefabAssetMissing(t.parent.gameObject)))
                    Problem("its prefab no longer exists");
                foreach (var component in o.GetComponents<Component>())
                {
                    if (component == null)
                    {
                        Problem("missing script");
                        continue;
                    }
                    if (component is Renderer renderer) InspectMaterials(renderer, Problem);
                    InspectReferences(component, Problem, field => report.Unassigned.Add(container, t, field));
                }
            }
        }

        private static void InspectMaterials(Renderer renderer, Action<string> problem)
        {
            if (renderer is ParticleSystemRenderer) return; // Often has an unused trail slot.
            var materials = renderer.sharedMaterials;
            if (materials.Any(m => m == null)) problem($"{renderer.GetType().Name} has an empty material slot");
            foreach (var m in materials)
                if (m != null && (m.shader == null || m.shader.name == "Hidden/InternalErrorShader"))
                    problem($"material {m.name} has a broken shader and shows up pink");
        }

        private static void InspectReferences(Component component, Action<string> problem, Action<string> unassigned)
        {
            // Fields left empty are only worth mentioning in the project's own scripts.
            var own = component is MonoBehaviour script &&
                      AssetDatabase.GetAssetPath(MonoScript.FromMonoBehaviour(script)).StartsWith("Assets/");
            using (var serialized = new SerializedObject(component))
            {
                var property = serialized.GetIterator();
                // Text counts as a list of characters, which there is no point in visiting.
                for (var enter = true; property.NextVisible(enter); enter = property.propertyType == SerializedPropertyType.Generic)
                {
                    if (property.propertyType != SerializedPropertyType.ObjectReference || property.objectReferenceValue != null) continue;
                    var field = $"{component.GetType().Name}.{property.propertyPath}";
                    if (IsBroken(property)) problem($"{field} refers to something that no longer exists");
                    else if (own) unassigned(field);
                }
            }
        }

        /// <summary>An empty reference has no id; one whose target is gone still remembers it.</summary>
        private static bool IsBroken(SerializedProperty property) =>
#if UNITY_6000_5_OR_NEWER
            property.objectReferenceEntityIdValue != EntityId.None;
#else
            property.objectReferenceInstanceIDValue != 0;
#endif

        private static void InspectSetup(Report report)
        {
            var roots = Scenes.Open().SelectMany(s => s.GetRootGameObjects()).ToArray();
            T[] All<T>() where T : Component => roots.SelectMany(r => r.GetComponentsInChildren<T>()).ToArray();

            if (All<Camera>().All(c => !c.enabled)) report.Notes.Add("No active camera in the open scenes; fine if one is created at the start");
            var listeners = All<AudioListener>().Count(l => l.enabled);
            if (listeners > 1) report.Problems.Add($"Setup: {listeners} active audio listeners; there should be one");
            // By name, because uGUI is an optional package.
            var types = All<MonoBehaviour>().Where(b => b != null).Select(b => b.GetType().Name).ToArray();
            if (types.Contains("GraphicRaycaster") && !types.Contains("EventSystem"))
                report.Problems.Add("Setup: there is a UI canvas but no EventSystem, so UI cannot be clicked");
        }
    }
}
