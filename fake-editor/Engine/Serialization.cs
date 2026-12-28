using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityEditor
{
    /// <summary>Which fields Unity would store, and how they are written to files.</summary>
    internal static class Fields
    {
        private const BindingFlags Own = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        public static List<FieldInfo> Of(Type type)
        {
            var list = new List<FieldInfo>();
            for (var t = type; t != null && t != typeof(Object) && t != typeof(Component) && t != typeof(Transform) && t != typeof(object); t = t.BaseType)
                list.InsertRange(0, t.GetFields(Own).Where(f =>
                    !f.Name.Contains("<") && (f.IsPublic || f.GetCustomAttribute<SerializeField>() != null) &&
                    f.GetCustomAttribute<NonSerializedAttribute>() == null));
            return list;
        }

        public static bool IsLeaf(Type t) => t.IsPrimitive || t.IsEnum || t == typeof(string) || typeof(Object).IsAssignableFrom(t) ||
                                             (t.Namespace == "UnityEngine" && t.IsValueType);
        public static Type ElementOf(Type t) => t.IsArray ? t.GetElementType() : t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>) ? t.GetGenericArguments()[0] : null;
        public static object Default(Type t) =>
            t == typeof(string) ? "" : t.IsArray ? Array.CreateInstance(t.GetElementType(), 0) : typeof(Object).IsAssignableFrom(t) ? null : Activator.CreateInstance(t);

        public static object Copy(object value, Type type)
        {
            if (value == null) return Default(type);
            if (IsLeaf(type)) return value;
            var element = ElementOf(type);
            if (element != null) return ToList(((IEnumerable)value).Cast<object>().Select(x => Copy(x, element)).ToList(), type);
            var copy = Activator.CreateInstance(type);
            foreach (var f in Of(type)) f.SetValue(copy, Copy(f.GetValue(value), f.FieldType));
            return copy;
        }

        public static object ToList(List<object> items, Type type)
        {
            var element = ElementOf(type);
            var array = Array.CreateInstance(element, items.Count);
            for (var i = 0; i < items.Count; i++) array.SetValue(items[i], i);
            return type.IsArray ? array : Activator.CreateInstance(type, array);
        }

        public static JToken Write(object value, Type type, Func<Object, JToken> reference)
        {
            if (typeof(Object).IsAssignableFrom(type)) return value == null ? JValue.CreateNull() : reference((Object)value);
            if (value == null) return JValue.CreateNull();
            if (type.IsEnum) return (int)value;
            if (IsLeaf(type)) return JToken.FromObject(value);
            var element = ElementOf(type);
            if (element != null) return new JArray(((IEnumerable)value).Cast<object>().Select(x => Write(x, element, reference)));
            return new JObject(Of(type).Select(f => new JProperty(f.Name, Write(f.GetValue(value), f.FieldType, reference))));
        }

        public static object Read(JToken json, Type type, Func<JToken, Type, Object> reference)
        {
            if (json == null || json.Type == JTokenType.Null) return Default(type);
            if (typeof(Object).IsAssignableFrom(type)) return reference(json, type);
            if (IsLeaf(type)) return type.IsEnum ? Enum.ToObject(type, (int)json) : json.ToObject(type);
            var element = ElementOf(type);
            if (element != null) return ToList(json.Select(x => Read(x, element, reference)).ToList(), type);
            var value = Activator.CreateInstance(type);
            foreach (var f in Of(type)) f.SetValue(value, Read(json[f.Name], f.FieldType, reference));
            return value;
        }

        /// <summary>What a field holds whose target is gone: equal to null, but it still has an id.</summary>
        public static Object Dangling(Type type)
        {
            var o = (Object)RuntimeHelpers.GetUninitializedObject(type.IsAbstract ? typeof(Object) : type);
            o.Destroyed = true;
            o.Id = 4242;
            return o;
        }
    }

    public enum SerializedPropertyType { Generic, Integer, Boolean, Float, String, Color, ObjectReference, LayerMask, Enum, Vector2, Vector3, Vector4, Rect, ArraySize, Character, Bounds, Quaternion, Vector2Int, Vector3Int }

    internal class Node
    {
        public string Name, Path;
        public Type Type;
        public bool IsSize, Visible = true;
        public Func<object> Get;
        public Action<object> Set;

        public List<Node> Children()
        {
            var list = new List<Node>();
            if (IsSize || Fields.IsLeaf(Type)) return list;
            var element = Fields.ElementOf(Type);
            if (element == null)
            {
                foreach (var f in Fields.Of(Type))
                    list.Add(new Node
                    {
                        Name = f.Name, Path = $"{Path}.{f.Name}", Type = f.FieldType, Get = () => f.GetValue(Get()),
                        Set = v => { var box = Get(); f.SetValue(box, v); Set(box); },
                    });
                return list;
            }
            var count = ((ICollection)Get()).Count;
            list.Add(new Node { Name = "size", Path = $"{Path}.Array.size", Type = typeof(int), IsSize = true, Get = () => ((ICollection)Get()).Count, Set = v => Resize((int)v, element) });
            for (var i = 0; i < count; i++)
            {
                var n = i;
                list.Add(new Node { Name = "data", Path = $"{Path}.Array.data[{n}]", Type = element, Get = () => ((IList)Get())[n], Set = v => ((IList)Get())[n] = v });
            }
            return list;
        }

        public void Resize(int size, Type element)
        {
            var items = ((IEnumerable)Get()).Cast<object>().Take(size).ToList();
            // New elements repeat the last one, as in Unity.
            while (items.Count < size) items.Add(items.Count > 0 ? Fields.Copy(items[items.Count - 1], element) : Fields.Default(element));
            Set(Fields.ToList(items, Type));
        }
    }

    public class SerializedObject : IDisposable
    {
        internal readonly List<Node> Top = new List<Node>();
        private readonly Dictionary<FieldInfo, object> values = new Dictionary<FieldInfo, object>();
        public Object targetObject { get; }

        public SerializedObject(Object target)
        {
            if (target == null) throw new ArgumentException("Object at index 0 is null");
            targetObject = target;
            if (target is MonoBehaviour || target is ScriptableObject)
                Top.Add(new Node { Name = "m_Script", Path = "m_Script", Type = typeof(MonoScript), Get = () => new MonoScript() });
            foreach (var f in Fields.Of(target.GetType()))
            {
                values[f] = Fields.Copy(f.GetValue(target), f.FieldType);
                Top.Add(new Node { Name = f.Name, Path = f.Name, Type = f.FieldType, Visible = f.GetCustomAttribute<HideInInspector>() == null, Get = () => values[f], Set = v => values[f] = v });
            }
        }

        public SerializedProperty GetIterator() => new SerializedProperty(this, null);
        public SerializedProperty FindProperty(string path)
        {
            var level = Top;
            Node found = null;
            foreach (Match part in Regex.Matches(path, @"Array\.(size|data\[\d+\])|[^.]+"))
            {
                found = level.FirstOrDefault(n => n.Path == (found == null ? "" : found.Path + ".") + part.Value);
                if (found == null) return null;
                level = found.Children();
            }
            return found == null ? null : new SerializedProperty(this, found);
        }
        public bool ApplyModifiedProperties()
        {
            var before = values.Keys.ToDictionary(f => f, f => f.GetValue(targetObject));
            Undo.Add(() => { foreach (var f in before) f.Key.SetValue(targetObject, f.Value); });
            return ApplyModifiedPropertiesWithoutUndo();
        }
        public bool ApplyModifiedPropertiesWithoutUndo()
        {
            foreach (var f in values) f.Key.SetValue(targetObject, Fields.Copy(f.Value, f.Key.FieldType));
            return true;
        }
        public void Dispose() { }
    }

    public class SerializedProperty
    {
        private readonly List<(List<Node> Siblings, int Index)> stack = new List<(List<Node>, int)>();
        private Node node;
        public SerializedObject serializedObject { get; }
        internal SerializedProperty(SerializedObject o, Node node) { serializedObject = o; this.node = node; }

        public SerializedProperty Copy()
        {
            var copy = new SerializedProperty(serializedObject, node);
            copy.stack.AddRange(stack);
            return copy;
        }
        public SerializedProperty GetEndProperty() { var end = Copy(); end.Next(false); return end; }
        public static bool EqualContents(SerializedProperty a, SerializedProperty b) => a.node?.Path == b.node?.Path;
        public bool NextVisible(bool enter)
        {
            while (Next(enter)) { if (node.Visible) return true; enter = false; }
            return false;
        }
        public bool Next(bool enter)
        {
            if (stack.Count == 0) stack.Add(Locate());
            var children = node == null ? null : enter ? node.Children() : null;
            if (children != null && children.Count > 0) stack.Add((children, -1));
            while (stack.Count > 0)
            {
                var (siblings, index) = stack[stack.Count - 1];
                stack.RemoveAt(stack.Count - 1);
                if (index + 1 >= siblings.Count) continue;
                stack.Add((siblings, index + 1));
                node = siblings[index + 1];
                return true;
            }
            node = null;
            return false;
        }
        private (List<Node>, int) Locate()
        {
            if (node == null) return (serializedObject.Top, -1);
            var index = serializedObject.Top.FindIndex(n => n.Path == node.Path);
            if (index >= 0) return (serializedObject.Top, index);
            // A nested property that was found by path: its siblings, then whatever follows, which nobody asks for.
            return (new List<Node> { node }, 0);
        }

        public string name => node.Name;
        public string propertyPath => node.Path;
        public bool isArray => Fields.ElementOf(node.Type) != null;
        public int arraySize { get => ((ICollection)node.Get()).Count; set => node.Resize(value, Fields.ElementOf(node.Type)); }
        public SerializedProperty GetArrayElementAtIndex(int i) => new SerializedProperty(serializedObject, node.Children()[i + 1]);
        public SerializedProperty FindPropertyRelative(string path) => serializedObject.FindProperty(node.Path + "." + path);
        public string type => typeof(Object).IsAssignableFrom(node.Type)
            ? $"PPtr<{(serializedObject.targetObject is MonoBehaviour || serializedObject.targetObject is ScriptableObject ? "$" : "")}{node.Type.Name}>"
            : node.Type == typeof(float) ? "float" : node.Type == typeof(int) ? "int" : node.Type.Name;
        public SerializedPropertyType propertyType
        {
            get
            {
                var t = node.Type;
                if (node.IsSize) return SerializedPropertyType.ArraySize;
                if (typeof(Object).IsAssignableFrom(t)) return SerializedPropertyType.ObjectReference;
                if (t.IsEnum) return SerializedPropertyType.Enum;
                if (t == typeof(bool)) return SerializedPropertyType.Boolean;
                if (t == typeof(char)) return SerializedPropertyType.Character;
                if (t == typeof(float) || t == typeof(double)) return SerializedPropertyType.Float;
                if (t.IsPrimitive) return SerializedPropertyType.Integer;
                return Enum.TryParse<SerializedPropertyType>(t.Name, out var kind) ? kind : SerializedPropertyType.Generic;
            }
        }
        private T Get<T>() => (T)node.Get();
        public long longValue { get => Convert.ToInt64(node.Get()); set => node.Set(Convert.ChangeType(value, node.Type)); }
        public int intValue
        {
            get => node.Get() is LayerMask m ? m.value : Convert.ToInt32(node.Get());
            set => node.Set(node.Type == typeof(LayerMask) ? new LayerMask { value = value } : node.Type.IsEnum ? Enum.ToObject(node.Type, value) : Convert.ChangeType(value, node.Type));
        }
        public bool boolValue { get => Get<bool>(); set => node.Set(value); }
        public float floatValue { get => Convert.ToSingle(node.Get()); set => node.Set(value); }
        public double doubleValue { get => Convert.ToDouble(node.Get()); set => node.Set(Convert.ChangeType(value, node.Type)); }
        public string stringValue { get => Get<string>(); set => node.Set(value); }
        public string[] enumNames => Enum.GetNames(node.Type);
        public int enumValueIndex { get => Array.IndexOf(Enum.GetValues(node.Type).Cast<object>().ToArray(), node.Get()); set => node.Set(Enum.GetValues(node.Type).GetValue(value)); }
        public Color colorValue { get => Get<Color>(); set => node.Set(value); }
        public Vector2 vector2Value { get => Get<Vector2>(); set => node.Set(value); }
        public Vector3 vector3Value { get => Get<Vector3>(); set => node.Set(value); }
        public Vector4 vector4Value { get => Get<Vector4>(); set => node.Set(value); }
        public Vector2Int vector2IntValue { get => Get<Vector2Int>(); set => node.Set(value); }
        public Vector3Int vector3IntValue { get => Get<Vector3Int>(); set => node.Set(value); }
        public Quaternion quaternionValue { get => Get<Quaternion>(); set => node.Set(value); }
        public Rect rectValue { get => Get<Rect>(); set => node.Set(value); }
        public Bounds boundsValue { get => Get<Bounds>(); set => node.Set(value); }
        public int objectReferenceInstanceIDValue => node.Get() is Object o ? o.Id : 0;
        public Object objectReferenceValue
        {
            get => node.Get() is Object o && o != null ? o : null;
            set { if (value is null || node.Type.IsInstanceOfType(value)) node.Set(value); } // Unity ignores the wrong type silently.
        }
    }
}
