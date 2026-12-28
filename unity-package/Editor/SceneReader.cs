using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace UnityMcp
{
    internal static class SceneReader
    {
        private const int MaxObjects = 500;

        public static JToken Hierarchy(JObject p)
        {
            var prefab = (string)p["prefab"];
            if (prefab != null) return SceneEditor.InPrefab(prefab, scene => Hierarchy(p, new[] { scene }));
            return Hierarchy(p, Scenes.Open().ToArray());
        }

        private static JToken Hierarchy(JObject p, Scene[] scenes)
        {
            var path = (string)p["path"];
            var name = (string)p["name"];
            var component = (string)p["component"];
            var depth = (int?)p["depth"] ?? 3;
            var inPrefab = p["prefab"] != null;
            var output = new StringBuilder();
            var budget = MaxObjects;

            void Print(IEnumerable<Transform> roots, int indent, string above)
            {
                if (name == null && component == null) Tree(roots, indent, depth, output, ref budget);
                else Search(roots, above, name, component, output, ref budget);
            }

            if (!string.IsNullOrEmpty(path))
            {
                var start = Locate(path, inPrefab ? scenes[0] : (Scene?)null).transform;
                output.Append(Line(start, Scenes.PathOf(start))).Append('\n');
                Print(start.Cast<Transform>(), 1, Scenes.PathOf(start) + "/");
            }
            else
            {
                foreach (var scene in scenes)
                {
                    if (!inPrefab)
                        output.Append("# ").Append(scene.path == "" ? "(unsaved scene)" : scene.path)
                            .Append(scene.isDirty ? " (unsaved changes)" : "").Append('\n');
                    Print(scene.GetRootGameObjects().Select(o => o.transform), 0, "");
                }
            }
            if (budget <= 0) output.Append($"... stopped after {MaxObjects} objects. Pass path, name or component to narrow it down.\n");
            return output.ToString();
        }

        private static void Tree(IEnumerable<Transform> siblings, int indent, int depth, StringBuilder output, ref int budget)
        {
            foreach (var (t, label) in Scenes.Labels(siblings))
            {
                if (budget-- <= 0) return;
                output.Append(' ', indent * 2).Append(Line(t, label));
                if (depth <= 1 && t.childCount > 0) output.Append($" (+{t.childCount} children)");
                output.Append('\n');
                if (depth > 1) Tree(t.Cast<Transform>(), indent + 1, depth - 1, output, ref budget);
            }
        }

        private static void Search(IEnumerable<Transform> siblings, string above, string name, string component,
            StringBuilder output, ref int budget)
        {
            foreach (var (t, label) in Scenes.Labels(siblings))
            {
                if ((name == null || t.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) &&
                    (component == null || Scenes.FindComponent(t.gameObject, component) != null))
                {
                    if (budget-- <= 0) return;
                    output.Append(Line(t, above + label)).Append('\n');
                }
                Search(t.Cast<Transform>(), above + label + "/", name, component, output, ref budget);
            }
        }

        private static string Line(Transform t, string label)
        {
            var components = t.GetComponents<Component>().Where(c => !(c is Transform) || c is RectTransform)
                .Select(c => c == null ? "(missing script)" : c.GetType().Name).ToArray();
            return label + (t.gameObject.activeSelf ? "" : " (inactive)") +
                   (components.Length == 0 ? "" : ": " + string.Join(", ", components));
        }

        public static JToken Inspect(JObject p)
        {
            if (p["asset"] != null) return AssetCommands.Inspect((string)p["asset"], (bool?)p["importer"] ?? false);
            var prefab = (string)p["prefab"];
            if (prefab != null) return SceneEditor.InPrefab(prefab, scene => InspectObject(p, scene));
            return InspectObject(p, null);
        }

        private static JToken InspectObject(JObject p, Scene? scene)
        {
            var only = (string)p["component"];
            var o = Locate((string)p["path"], scene);
            var components = only != null ? new[] { Scenes.RequireComponent(o, only) } : o.GetComponents<Component>();
            var source = PrefabUtility.GetCorrespondingObjectFromSource(o);
            return new JObject
            {
                ["path"] = Scenes.PathOf(o.transform),
                ["scene"] = scene == null ? o.scene.path : (string)p["prefab"],
                ["active"] = o.activeInHierarchy,
                ["tag"] = o.tag,
                ["layer"] = LayerMask.LayerToName(o.layer),
                ["prefab"] = source == null ? null : AssetDatabase.GetAssetPath(source),
                ["components"] = new JArray(components.Select(Describe)),
            };
        }

        /// <summary>Without a scene, searches all that are open.</summary>
        private static GameObject Locate(string path, Scene? scene) => scene == null
            ? Scenes.FindAnywhere(path) ?? Scenes.Require(Scenes.Get(null), path)
            : Scenes.Require(scene.Value, path);

        private static JObject Describe(Component component)
        {
            if (component == null) return new JObject { ["type"] = "(missing script)" };
            var json = new JObject { ["type"] = component.GetType().FullName };
            if (component is Transform t && !(component is RectTransform))
            {
                json["position"] = Values.Json(t.localPosition);
                json["rotation"] = Values.Json(t.localEulerAngles);
                json["scale"] = Values.Json(t.localScale);
                json["worldPosition"] = Values.Json(t.position);
                return json;
            }
            json["properties"] = Properties(component);
            return json;
        }

        public static JObject Properties(Object target)
        {
            var json = new JObject();
            using (var serialized = new SerializedObject(target))
            {
                var property = serialized.GetIterator();
                for (var enter = true; property.NextVisible(enter); enter = false)
                    if (property.name != "m_Script") json[property.name] = Values.Read(property, 3);
            }
            return json;
        }
    }
}
