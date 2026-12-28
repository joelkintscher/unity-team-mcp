using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcp
{
    internal static class SceneReader
    {
        private const int MaxObjects = 400;

        public static JToken Hierarchy(JObject p)
        {
            var path = (string)p["path"];
            var depth = (int?)p["depth"] ?? 3;
            var filter = (string)p["name"];
            var budget = MaxObjects;

            JToken result;
            if (!string.IsNullOrEmpty(path))
            {
                var start = Scenes.FindAnywhere(path) ?? Scenes.Require(Scenes.Get(null), path);
                result = filter == null
                    ? Describe(start.transform, depth, ref budget)
                    : Search(new[] { start.transform }, filter, ref budget);
            }
            else
            {
                var scenes = new JArray();
                foreach (var scene in Scenes.Open())
                {
                    var roots = scene.GetRootGameObjects().Select(o => o.transform).ToArray();
                    var objects = new JArray();
                    if (filter != null) objects = Search(roots, filter, ref budget);
                    else
                        foreach (var root in roots)
                            if (budget > 0) objects.Add(Describe(root, depth, ref budget));
                    scenes.Add(new JObject { ["scene"] = scene.path, ["objects"] = objects });
                }
                result = scenes;
            }
            return new JObject { ["result"] = result, ["truncated"] = budget <= 0 };
        }

        private static JArray Search(Transform[] roots, string filter, ref int budget)
        {
            var found = new JArray();
            foreach (var t in roots.SelectMany(r => r.GetComponentsInChildren<Transform>(true)))
            {
                if (t.name.IndexOf(filter, System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (budget-- <= 0) break;
                found.Add(new JObject { ["path"] = Scenes.PathOf(t), ["components"] = Components(t) });
            }
            return found;
        }

        private static JObject Describe(Transform t, int depth, ref int budget)
        {
            budget--;
            var json = new JObject { ["name"] = t.name };
            if (!t.gameObject.activeSelf) json["active"] = false;
            var components = Components(t);
            if (components.Count > 0) json["components"] = components;
            if (t.childCount == 0) return json;
            if (depth <= 1)
            {
                json["childCount"] = t.childCount;
                return json;
            }
            var children = new JArray();
            foreach (Transform child in t)
            {
                if (budget <= 0) break;
                children.Add(Describe(child, depth - 1, ref budget));
            }
            json["children"] = children;
            return json;
        }

        private static JArray Components(Transform t) => new JArray(t.GetComponents<Component>()
            .Where(c => !(c is Transform) || c is RectTransform)
            .Select(c => c == null ? "(missing script)" : c.GetType().Name));

        public static JToken Inspect(JObject p)
        {
            var path = (string)p["path"];
            var only = (string)p["component"];
            var o = Scenes.FindAnywhere(path) ?? Scenes.Require(Scenes.Get(null), path);
            var components = only != null ? new[] { Scenes.RequireComponent(o, only) } : o.GetComponents<Component>();
            var prefab = PrefabUtility.GetCorrespondingObjectFromSource(o);
            return new JObject
            {
                ["path"] = Scenes.PathOf(o.transform),
                ["scene"] = o.scene.path,
                ["active"] = o.activeInHierarchy,
                ["tag"] = o.tag,
                ["layer"] = LayerMask.LayerToName(o.layer),
                ["prefab"] = prefab == null ? null : AssetDatabase.GetAssetPath(prefab),
                ["components"] = new JArray(components.Select(Describe)),
            };
        }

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
            var properties = new JObject();
            using (var serialized = new SerializedObject(component))
            {
                var property = serialized.GetIterator();
                for (var enter = true; property.NextVisible(enter); enter = false)
                    if (property.name != "m_Script") properties[property.name] = Values.Read(property, 3);
            }
            json["properties"] = properties;
            return json;
        }
    }
}
