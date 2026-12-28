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

        private class Findings
        {
            public readonly List<string> Problems = new List<string>();
            public readonly List<string> Unassigned = new List<string>();
        }

        public static object Run(JObject p)
        {
            var limit = (int?)p["limit"] ?? 100;
            var findings = new Findings();
            foreach (var scene in Scenes.Open())
            {
                var where = scene.path == "" ? "(unsaved scene)" : scene.path;
                foreach (var root in scene.GetRootGameObjects()) Inspect(root, where, findings);
            }
            InspectSetup(findings);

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
                        if (prefab == null) findings.Problems.Add($"{path}: the prefab cannot be loaded");
                        else Inspect(prefab, path, findings);
                    }
                    if (next < prefabs.Length) return null;
                    return new JObject
                    {
                        ["ok"] = findings.Problems.Count == 0,
                        ["problems"] = new JArray(findings.Problems.Take(limit)),
                        ["unassignedFields"] = new JArray(findings.Unassigned.Take(limit)),
                        ["omitted"] = Math.Max(0, findings.Problems.Count - limit) + Math.Max(0, findings.Unassigned.Count - limit),
                        ["prefabsChecked"] = prefabs.Length,
                    };
                },
            };
        }

        private static void Inspect(GameObject root, string container, Findings findings)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                var o = t.gameObject;
                string where = null;
                string Where() => where ??= $"{container}#{Scenes.PathOf(t)}";

                // Applies to everything inside of the instance; its root is enough.
                if (PrefabUtility.IsPrefabAssetMissing(o) && (t.parent == null || !PrefabUtility.IsPrefabAssetMissing(t.parent.gameObject)))
                    findings.Problems.Add($"{Where()}: its prefab no longer exists");
                foreach (var component in o.GetComponents<Component>())
                {
                    if (component == null)
                    {
                        findings.Problems.Add($"{Where()}: missing script");
                        continue;
                    }
                    if (component is Renderer renderer) InspectMaterials(renderer, Where, findings);
                    InspectReferences(component, Where, findings);
                }
            }
        }

        private static void InspectMaterials(Renderer renderer, Func<string> where, Findings findings)
        {
            if (renderer is ParticleSystemRenderer) return; // Often has an unused trail slot.
            var materials = renderer.sharedMaterials;
            if (materials.Any(m => m == null)) findings.Problems.Add($"{where()}: {renderer.GetType().Name} has an empty material slot");
            foreach (var m in materials)
                if (m != null && (m.shader == null || m.shader.name == "Hidden/InternalErrorShader"))
                    findings.Problems.Add($"{where()}: material {m.name} has a broken shader and shows up pink");
        }

        private static void InspectReferences(Component component, Func<string> where, Findings findings)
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
                    var field = $"{where()}: {component.GetType().Name}.{property.propertyPath}";
                    if (IsBroken(property)) findings.Problems.Add($"{field} refers to something that no longer exists");
                    else if (own) findings.Unassigned.Add(field);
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

        private static void InspectSetup(Findings findings)
        {
            var roots = Scenes.Open().SelectMany(s => s.GetRootGameObjects()).ToArray();
            T[] All<T>() where T : Component => roots.SelectMany(r => r.GetComponentsInChildren<T>()).ToArray();

            if (All<Camera>().All(c => !c.enabled)) findings.Problems.Add("Setup: no active camera in the open scenes");
            var listeners = All<AudioListener>().Count(l => l.enabled);
            if (listeners > 1) findings.Problems.Add($"Setup: {listeners} active audio listeners; there should be one");
            // By name, because uGUI is an optional package.
            var types = All<MonoBehaviour>().Where(b => b != null).Select(b => b.GetType().Name).ToArray();
            if (types.Contains("GraphicRaycaster") && !types.Contains("EventSystem"))
                findings.Problems.Add("Setup: there is a UI canvas but no EventSystem, so UI cannot be clicked");
        }
    }
}
