using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace UnityMcp
{
    /// <summary>Converts serialized properties from and to JSON.</summary>
    internal static class Values
    {
        private const int MaxElements = 20;

        public static JArray Json(Vector3 v) => new JArray(v.x, v.y, v.z);

        public static Vector3 Vector3(JToken value)
        {
            var n = Numbers(value, 3);
            return new Vector3(n[0], n[1], n[2]);
        }

        /// <summary>From [r, g, b], [r, g, b, a] or "#rrggbb".</summary>
        public static Color Color(JToken value)
        {
            if (value.Type == JTokenType.String)
                return ColorUtility.TryParseHtmlString((string)value, out var parsed) ? parsed : throw new FormatException();
            var n = Numbers(value, value.Count() == 3 ? 3 : 4);
            return new Color(n[0], n[1], n[2], n.Length == 4 ? n[3] : 1);
        }

        /// <summary>Whether an exception means that a JSON value has the wrong type.</summary>
        public static bool IsMismatch(Exception e) =>
            e is FormatException || e is ArgumentException || e is InvalidCastException || e is OverflowException || e is JsonException;

        /// <summary>For parameters and properties in C#, where serialization is not involved.</summary>
        public static object Convert(JToken value, Type type)
        {
            if (type.IsEnum && value.Type == JTokenType.String) return Enum.Parse(type, (string)value, true);
            if (type == typeof(Vector2)) return new Vector2(Numbers(value, 2)[0], Numbers(value, 2)[1]);
            if (type == typeof(Vector3)) return Vector3(value);
            if (type == typeof(Color)) return Color(value);
            return value.ToObject(type);
        }

        public static JToken Read(SerializedProperty p, int depth)
        {
            switch (p.propertyType)
            {
                case SerializedPropertyType.Integer: return p.longValue;
                case SerializedPropertyType.ArraySize:
                case SerializedPropertyType.LayerMask:
                case SerializedPropertyType.Character:
                    return p.intValue;
                case SerializedPropertyType.Boolean: return p.boolValue;
                case SerializedPropertyType.Float: return p.type == "float" ? p.floatValue : p.doubleValue;
                case SerializedPropertyType.String: return p.stringValue;
                case SerializedPropertyType.Enum:
                    var index = p.enumValueIndex;
                    return index >= 0 && index < p.enumNames.Length ? (JToken)p.enumNames[index] : p.intValue;
                case SerializedPropertyType.Color:
                    var c = p.colorValue;
                    return new JArray(c.r, c.g, c.b, c.a);
                case SerializedPropertyType.Vector2: return new JArray(p.vector2Value.x, p.vector2Value.y);
                case SerializedPropertyType.Vector3: return Json(p.vector3Value);
                case SerializedPropertyType.Vector4:
                    var v = p.vector4Value;
                    return new JArray(v.x, v.y, v.z, v.w);
                case SerializedPropertyType.Vector2Int: return new JArray(p.vector2IntValue.x, p.vector2IntValue.y);
                case SerializedPropertyType.Vector3Int:
                    return new JArray(p.vector3IntValue.x, p.vector3IntValue.y, p.vector3IntValue.z);
                case SerializedPropertyType.Quaternion: return Json(p.quaternionValue.eulerAngles);
                case SerializedPropertyType.Rect:
                    var r = p.rectValue;
                    return new JArray(r.x, r.y, r.width, r.height);
                case SerializedPropertyType.Bounds:
                    return new JObject { ["center"] = Json(p.boundsValue.center), ["size"] = Json(p.boundsValue.size) };
                case SerializedPropertyType.ObjectReference: return Reference(p.objectReferenceValue);
                case SerializedPropertyType.Generic: break;
                default: return $"({p.propertyType})";
            }

            if (p.isArray)
            {
                if (depth <= 0) return $"({p.arraySize} elements)";
                var items = new JArray();
                for (var i = 0; i < Mathf.Min(p.arraySize, MaxElements); i++)
                    items.Add(Read(p.GetArrayElementAtIndex(i), depth - 1));
                if (p.arraySize > MaxElements) items.Add($"... {p.arraySize - MaxElements} more");
                return items;
            }

            if (depth <= 0) return "(...)";
            var json = new JObject();
            foreach (var child in Children(p)) json[child.name] = Read(child, depth - 1);
            return json;
        }

        public static SerializedProperty Find(SerializedObject o, string name)
        {
            // Accept "mass" for "m_Mass", which is how built-in components name their properties.
            var found = o.FindProperty(name) ?? o.FindProperty("m_" + char.ToUpperInvariant(name[0]) + name.Substring(1));
            if (found != null) return found;
            var names = new List<string>();
            var property = o.GetIterator();
            for (var enter = true; property.NextVisible(enter); enter = false) names.Add(property.name);
            throw new CommandException($"No serialized property \"{name}\". Available: {string.Join(", ", names)}.");
        }

        public static void Write(SerializedProperty p, JToken value)
        {
            try
            {
                Assign(p, value);
            }
            catch (Exception e) when (IsMismatch(e))
            {
                throw new CommandException($"{value} does not fit {p.propertyPath} ({p.type}).");
            }
        }

        private static void Assign(SerializedProperty p, JToken value)
        {
            float[] n;
            switch (p.propertyType)
            {
                case SerializedPropertyType.Integer:
                    p.longValue = (long)value;
                    return;
                case SerializedPropertyType.Character:
                case SerializedPropertyType.ArraySize:
                    p.intValue = (int)value;
                    return;
                case SerializedPropertyType.Boolean:
                    p.boolValue = (bool)value;
                    return;
                case SerializedPropertyType.Float:
                    if (p.type == "float") p.floatValue = (float)value;
                    else p.doubleValue = (double)value;
                    return;
                case SerializedPropertyType.String:
                    p.stringValue = (string)value;
                    return;
                case SerializedPropertyType.LayerMask:
                    p.intValue = value is JArray layers ? layers.Aggregate(0, (m, l) => m | 1 << Layer((string)l)) : (int)value;
                    return;
                case SerializedPropertyType.Enum:
                    if (value.Type != JTokenType.String)
                    {
                        p.intValue = (int)value;
                        return;
                    }
                    var index = Array.FindIndex(p.enumNames, e => string.Equals(e, (string)value, StringComparison.OrdinalIgnoreCase));
                    if (index < 0)
                        throw new CommandException($"{p.propertyPath} must be one of: {string.Join(", ", p.enumNames)}.");
                    p.enumValueIndex = index;
                    return;
                case SerializedPropertyType.Color:
                    p.colorValue = Color(value);
                    return;
                case SerializedPropertyType.Vector2:
                    n = Numbers(value, 2);
                    p.vector2Value = new Vector2(n[0], n[1]);
                    return;
                case SerializedPropertyType.Vector3:
                    p.vector3Value = Vector3(value);
                    return;
                case SerializedPropertyType.Vector4:
                    n = Numbers(value, 4);
                    p.vector4Value = new Vector4(n[0], n[1], n[2], n[3]);
                    return;
                case SerializedPropertyType.Vector2Int:
                    n = Numbers(value, 2);
                    p.vector2IntValue = new Vector2Int((int)n[0], (int)n[1]);
                    return;
                case SerializedPropertyType.Vector3Int:
                    n = Numbers(value, 3);
                    p.vector3IntValue = new Vector3Int((int)n[0], (int)n[1], (int)n[2]);
                    return;
                case SerializedPropertyType.Quaternion:
                    p.quaternionValue = Quaternion.Euler(Vector3(value));
                    return;
                case SerializedPropertyType.Rect:
                    n = Numbers(value, 4);
                    p.rectValue = new Rect(n[0], n[1], n[2], n[3]);
                    return;
                case SerializedPropertyType.Bounds:
                    p.boundsValue = new Bounds(Vector3(value["center"]), Vector3(value["size"]));
                    return;
                case SerializedPropertyType.ObjectReference:
                    AssignReference(p, value);
                    return;
                case SerializedPropertyType.Generic when p.isArray && value is JArray items:
                    p.arraySize = items.Count;
                    for (var i = 0; i < items.Count; i++) Write(p.GetArrayElementAtIndex(i), items[i]);
                    return;
                case SerializedPropertyType.Generic when !p.isArray && value is JObject fields:
                    foreach (var field in fields)
                    {
                        var child = p.FindPropertyRelative(field.Key) ??
                                    throw new CommandException($"{p.propertyPath} has no field \"{field.Key}\".");
                        Write(child, field.Value);
                    }
                    return;
                default:
                    throw new CommandException($"{p.propertyPath} ({p.type}) cannot be set to {value}.");
            }
        }

        private static JToken Reference(Object o)
        {
            if (o == null) return JValue.CreateNull();
            var asset = AssetDatabase.GetAssetPath(o);
            if (!string.IsNullOrEmpty(asset)) return new JObject { ["asset"] = asset, ["name"] = o.name };
            var owner = o is Component component ? component.gameObject : o as GameObject;
            if (owner == null) return o.name;
            return new JObject { ["object"] = Scenes.PathOf(owner.transform), ["type"] = o.GetType().Name };
        }

        private static void AssignReference(SerializedProperty p, JToken value)
        {
            if (value.Type == JTokenType.Null)
            {
                p.objectReferenceValue = null;
                return;
            }
            if (!(value is JObject))
                throw new CommandException($"{p.propertyPath} needs {{\"asset\": ...}}, {{\"object\": ...}} or null.");

            var candidates = new List<Object>();
            GameObject owner = null;
            if (value["asset"] != null)
            {
                var path = (string)value["asset"];
                var main = AssetDatabase.LoadMainAssetAtPath(path);
                if (main == null) throw new CommandException($"There is no asset at \"{path}\".");
                candidates.Add(main);
                owner = main as GameObject;
                // Sprites and meshes are stored inside the asset of the imported file.
                if (!(main is SceneAsset)) candidates.AddRange(AssetDatabase.LoadAllAssetsAtPath(path).Where(a => a != null));
            }
            else if (value["object"] != null)
            {
                var edited = p.serializedObject.targetObject as Component;
                var scene = edited != null ? edited.gameObject.scene : SceneManager.GetActiveScene();
                owner = Scenes.Require(scene, (string)value["object"]);
                candidates.Add(owner);
            }
            if (owner != null) candidates.InsertRange(1, owner.GetComponents<Component>().Where(c => c != null));

            // p.type is "PPtr<$Transform>" for scripts and "PPtr<Transform>" for built-in components.
            var wanted = p.type.Replace("PPtr<", "").Replace("$", "").Replace(">", "");
            var match = candidates.FirstOrDefault(o => IsA(o.GetType(), wanted));
            if (match != null) p.objectReferenceValue = match;
            if (match == null || p.objectReferenceValue != match)
                throw new CommandException($"{p.propertyPath} needs a {wanted}, which {value} is not or does not have.");
        }

        private static bool IsA(Type type, string name)
        {
            for (var t = type; t != null; t = t.BaseType)
                if (t.Name == name) return true;
            return type.GetInterfaces().Any(i => i.Name == name);
        }

        public static int Layer(string name)
        {
            var layer = LayerMask.NameToLayer(name);
            if (layer < 0) throw new CommandException($"There is no layer \"{name}\".");
            return layer;
        }

        private static IEnumerable<SerializedProperty> Children(SerializedProperty parent)
        {
            var child = parent.Copy();
            var end = parent.GetEndProperty();
            for (var enter = true; child.NextVisible(enter) && !SerializedProperty.EqualContents(child, end); enter = false)
                yield return child;
        }

        public static float[] Numbers(JToken value, int count)
        {
            var numbers = (value as JArray)?.Select(x => (float)x).ToArray();
            if (numbers == null || numbers.Length != count) throw new FormatException();
            return numbers;
        }
    }
}
