using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using UnityEngine.SceneManagement;

namespace UnityEngine
{
    [Flags] public enum HideFlags { None = 0, HideInHierarchy = 1, HideAndDontSave = 61 }
    public enum LogType { Error, Assert, Warning, Log, Exception }
    public enum PrimitiveType { Sphere, Capsule, Cylinder, Cube, Plane, Quad }
    public class SerializeField : Attribute { }
    public class HideInInspector : Attribute { }
    public class DisallowMultipleComponent : Attribute { }
    public class RequireComponent : Attribute { public Type Type; public RequireComponent(Type type) { Type = type; } }

    public class Object
    {
        private static int lastId;
        internal bool Destroyed;
        internal int Id = ++lastId;
        internal string AssetPath;
        private string ownName = "";
        public HideFlags hideFlags;

        public virtual string name { get => ownName; set => ownName = value; }
        public int GetInstanceID() => Id;
        public static bool operator ==(Object a, Object b) => ReferenceEquals(a, b) || (Gone(a) && Gone(b));
        public static bool operator !=(Object a, Object b) => !(a == b);
        internal static bool Gone(Object o) => o is null || o.Destroyed;
        public static void DestroyImmediate(Object o)
        {
            if (o is GameObject g) g.Remove();
            else if (o is Component c) { c.gameObject.All.Remove(c); c.Destroyed = true; }
            else o.Destroyed = true;
        }
        public static void Destroy(Object o) => DestroyImmediate(o);
        public static void DontDestroyOnLoad(Object o) => ((GameObject)o).PutInto(SceneData.Persistent);
        public override string ToString() => $"{name} ({GetType().Name})";
    }

    public class Component : Object
    {
        public GameObject gameObject { get; internal set; }
        public Transform transform => gameObject.transform;
        public override string name { get => gameObject.name; set => gameObject.name = value; }
        public T GetComponent<T>() where T : class => gameObject.GetComponents<T>().FirstOrDefault();
        public T[] GetComponents<T>() where T : class => gameObject.GetComponents<T>();
    }
    /// <summary>A component whose script no longer exists. Unity shows it as null.</summary>
    internal class MissingScript : Component { public string Type; public Newtonsoft.Json.Linq.JToken Fields; }

    public class Behaviour : Component { public bool enabled { get; set; } = true; }
    public class MonoBehaviour : Behaviour { }
    public class ScriptableObject : Object
    {
        public static ScriptableObject CreateInstance(Type type) => (ScriptableObject)Activator.CreateInstance(type);
    }

    public class Transform : Component, IEnumerable
    {
        internal readonly List<Transform> Children = new List<Transform>();
        internal Transform Above;
        public Vector3 localPosition, localEulerAngles;
        public Vector3 localScale = Vector3.one;
        public Vector3 position => Above is null ? localPosition : Above.position + localPosition;
        public Transform parent => Above;
        public int childCount => Children.Count;
        public IEnumerator GetEnumerator() => Children.ToArray().GetEnumerator();
        public bool IsChildOf(Transform t) => ReferenceEquals(this, t) || (!(Above is null) && Above.IsChildOf(t));
        public void SetParent(Transform parent, bool worldPositionStays) => Attach(parent, -1);

        internal int Index => Siblings.IndexOf(this);
        internal IList<Transform> Siblings => Above is null ? gameObject.Home?.Roots : Above.Children;
        internal void Detach()
        {
            Siblings?.Remove(this);
            Above = null;
            gameObject.Home = null;
        }
        internal void Attach(Transform parent, int index, SceneData home = null)
        {
            home ??= gameObject.SceneData;
            Detach();
            Above = parent;
            if (parent is null) gameObject.Home = home;
            var list = Siblings;
            list?.Insert(index < 0 ? list.Count : index, this);
        }
    }
    public class RectTransform : Transform { [SerializeField] private Vector2 m_SizeDelta = new Vector2(100, 100); }

    public class GameObject : Object
    {
        internal readonly List<Component> All = new List<Component>();
        internal SceneData Home; // Only set on root objects.
        internal string PrefabGuid;
        public Transform transform { get; private set; }
        public int layer;
        public string tag = "Untagged";
        public bool activeSelf { get; internal set; } = true;
        public bool activeInHierarchy => activeSelf && (transform.Above is null || transform.Above.gameObject.activeInHierarchy);
        public void SetActive(bool value) => activeSelf = value;

        public GameObject() : this("New Game Object") { }
        public GameObject(string name, params Type[] components) : this(name, SceneData.Active, components) { }
        internal GameObject(string name, SceneData home, params Type[] components)
        {
            this.name = name;
            transform = (Transform)Add(components.Contains(typeof(RectTransform)) ? typeof(RectTransform) : typeof(Transform));
            foreach (var c in components) if (c != typeof(RectTransform)) Add(c);
            Home = home;
            home?.Roots.Add(transform);
        }
        internal SceneData SceneData => transform.Above is null ? Home : transform.Above.gameObject.SceneData;
        public Scene scene => new Scene(SceneData);
        internal void PutInto(SceneData home) => transform.Attach(null, -1, home);

        internal Component Add(Type type, int index = -1)
        {
            foreach (var needed in type.GetCustomAttributes<RequireComponent>(true))
                if (!All.Any(needed.Type.IsInstanceOfType)) Add(needed.Type);
            var c = (Component)Activator.CreateInstance(type);
            c.gameObject = this;
            All.Insert(index < 0 ? All.Count : index, c);
            return c;
        }
        public Component AddComponent(Type type) => Add(type);
        public T AddComponent<T>() where T : Component => (T)Add(typeof(T));
        // A missing script comes back as an element that equals null.
        public T[] GetComponents<T>() where T : class => All.OfType<T>().Where(c => !(c is MissingScript) || typeof(T) == typeof(Component)).ToArray();
        public T[] GetComponentsInChildren<T>(bool includeInactive = false) where T : class
        {
            if (!includeInactive && !activeInHierarchy) return new T[0];
            return GetComponents<T>().Concat(transform.Children.SelectMany(t => t.gameObject.GetComponentsInChildren<T>(includeInactive))).ToArray();
        }
        internal void Remove()
        {
            transform.Detach();
            Mark(true);
        }
        internal void Mark(bool destroyed)
        {
            Destroyed = destroyed;
            foreach (var c in All) if (!(c is MissingScript)) c.Destroyed = destroyed;
            foreach (var t in transform.Children) t.gameObject.Mark(destroyed);
        }
        public static GameObject CreatePrimitive(PrimitiveType type)
        {
            var o = new GameObject(type.ToString(), typeof(MeshRenderer), typeof(BoxCollider));
            o.GetComponents<MeshRenderer>()[0].sharedMaterials = new[] { Material.Default };
            return o;
        }
    }

    public class Collider : Component { }
    public class BoxCollider : Collider { [SerializeField] private bool m_IsTrigger; [SerializeField] private Vector3 m_Size = Vector3.one; }
    public class Rigidbody : Component { [SerializeField] private float m_Mass = 1; [SerializeField] private bool m_UseGravity = true; }
    public class AudioListener : Behaviour { }
    [DisallowMultipleComponent] public class Camera : Behaviour { [SerializeField] private float m_FieldOfView = 60; }
    [DisallowMultipleComponent] public class Light : Behaviour { [SerializeField] private float m_Intensity = 1; }
    public class Renderer : Component
    {
        [SerializeField] private Material[] m_Materials = new Material[0];
        public Material[] sharedMaterials { get => m_Materials; set => m_Materials = value; }
    }
    public class MeshRenderer : Renderer { }
    public class ParticleSystemRenderer : Renderer { }

    public class Texture : Object { }
    public class Texture2D : Texture { }
    public class Sprite : Object { }

    public class Shader : Object
    {
        internal static readonly Shader Standard = new Shader { name = "Standard" };
        internal static readonly Shader Error = new Shader { name = "Hidden/InternalErrorShader" };
        internal static readonly (string Name, Rendering.ShaderPropertyType Type, object Default)[] Properties =
        {
            ("_Color", Rendering.ShaderPropertyType.Color, new Color(1, 1, 1)),
            ("_MainTex", Rendering.ShaderPropertyType.Texture, null),
            ("_Metallic", Rendering.ShaderPropertyType.Range, 0f),
            ("_Tiling", Rendering.ShaderPropertyType.Vector, new Vector4(1, 1, 0, 0)),
            ("_Mode", Rendering.ShaderPropertyType.Int, 0),
        };
        public static Shader Find(string name) => name == "Standard" ? Standard : null;
        public int GetPropertyCount() => Properties.Length;
        public string GetPropertyName(int i) => Properties[i].Name;
        public Rendering.ShaderPropertyType GetPropertyType(int i) => Properties[i].Type;
        public Rendering.ShaderPropertyFlags GetPropertyFlags(int i) => 0;
        public int FindPropertyIndex(string name) => Array.FindIndex(Properties, p => p.Name == name);
    }
    public enum MaterialGlobalIlluminationFlags { EmissiveIsBlack = 4 }
    public class Material : Object
    {
        internal static readonly Material Default = new Material(Shader.Standard) { name = "Default-Material", AssetPath = "Resources/unity_builtin_extra" };
        internal readonly Dictionary<string, object> Values = new Dictionary<string, object>();
        internal readonly HashSet<string> Keywords = new HashSet<string>();
        public Shader shader;
        public int renderQueue = 2000;
        public MaterialGlobalIlluminationFlags globalIlluminationFlags;
        public Material(Shader shader) { this.shader = shader; foreach (var p in Shader.Properties) Values[p.Name] = p.Default; }
        public string[] shaderKeywords => Keywords.ToArray();
        public void EnableKeyword(string k) => Keywords.Add(k);
        public void DisableKeyword(string k) => Keywords.Remove(k);
        public Color color { get => GetColor("_Color"); set => SetColor("_Color", value); }
        public Texture mainTexture { get => GetTexture("_MainTex"); set => SetTexture("_MainTex", value); }
        public Color GetColor(string n) => (Color)Values[n];
        public Vector4 GetVector(string n) => (Vector4)Values[n];
        public int GetInteger(string n) => (int)Values[n];
        public float GetFloat(string n) => (float)Values[n];
        public Texture GetTexture(string n) => (Texture)Values[n];
        public void SetColor(string n, Color v) => Values[n] = v;
        public void SetVector(string n, Vector4 v) => Values[n] = v;
        public void SetInteger(string n, int v) => Values[n] = v;
        public void SetFloat(string n, float v) => Values[n] = v;
        public void SetTexture(string n, Texture v) => Values[n] = v;
    }

    public static class Application
    {
        public delegate void LogCallback(string message, string stack, LogType type);
        public static event LogCallback logMessageReceivedThreaded;
        public static string dataPath { get; internal set; }
        public static string unityVersion => "6000.0.0fake";
        public static bool isPlaying => UnityEditor.EditorApplication.isPlaying;
        public static bool runInBackground;
        internal static void Log(string message, string stack, LogType type) => logMessageReceivedThreaded?.Invoke(message, stack, type);
        internal static void ClearEvents() => logMessageReceivedThreaded = null;
    }
    public static class Debug
    {
        public static void Log(object m) => Application.Log(m.ToString(), "", LogType.Log);
        public static void LogWarning(object m) => Application.Log(m.ToString(), "", LogType.Warning);
        public static void LogError(object m) => Application.Log(m.ToString(), new StackTrace(1).ToString(), LogType.Error);
        public static void LogException(Exception e) => Application.Log($"{e.GetType().Name}: {e.Message}", e.StackTrace, LogType.Exception);
    }
    public static class Time
    {
        internal static readonly Stopwatch Watch = new Stopwatch();
        internal static float LastFrame;
        public static int frameCount { get; internal set; }
        public static float unscaledTime { get; internal set; }
        public static float unscaledDeltaTime { get; internal set; }
    }
    /// <summary>What the player presses, as set by the simulated input of the harness.</summary>
    public static class FakeInput { public static readonly HashSet<string> Keys = new HashSet<string>(); }
}

namespace UnityEngine.Rendering
{
    public enum ShaderPropertyType { Color, Vector, Float, Range, Texture, Int }
    [Flags] public enum ShaderPropertyFlags { None = 0, HideInInspector = 1 }
    public class RenderPipelineAsset : ScriptableObject { public Shader defaultShader; }
    public static class GraphicsSettings { public static RenderPipelineAsset currentRenderPipeline; }
}

namespace Unity.Profiling
{
    public struct ProfilerCategory { public static ProfilerCategory Memory, Render; }
    public struct ProfilerRecorder : IDisposable
    {
        private bool disposed;
        public static ProfilerRecorder StartNew(ProfilerCategory category, string name, int capacity = 1) => new ProfilerRecorder();
        public long LastValue => 2048;
        public void Dispose() { }
    }
}

namespace UnityEngine.SceneManagement
{
    internal class SceneData
    {
        internal static readonly SceneData Persistent = new SceneData { Name = "DontDestroyOnLoad" };
        internal static readonly List<SceneData> Open = new List<SceneData>();
        internal static SceneData Active;
        internal string Name = "", Path = "";
        internal bool Dirty;
        internal string LoadedText; // To notice changes on disk.
        internal readonly List<Transform> Roots = new List<Transform>();
    }
    public struct Scene
    {
        internal readonly SceneData Data;
        internal Scene(SceneData data) { Data = data; }
        public bool IsValid() => Data != null;
        public bool isLoaded => Data != null;
        public string path => Data?.Path;
        public string name => Data?.Name;
        public bool isDirty => Data.Dirty;
        public int rootCount => Data.Roots.Count;
        public GameObject[] GetRootGameObjects() =>
            Data == null ? throw new ArgumentException("The scene is invalid.") : Data.Roots.Select(t => t.gameObject).ToArray();
    }
    public static class SceneManager
    {
        public static int sceneCount => SceneData.Open.Count;
        public static Scene GetSceneAt(int i) => new Scene(SceneData.Open[i]);
        public static Scene GetActiveScene() => new Scene(SceneData.Active);
        public static bool SetActiveScene(Scene s) { SceneData.Active = s.Data; return true; }
        public static void MoveGameObjectToScene(GameObject o, Scene s)
        {
            if (!(o.transform.parent is null)) throw new ArgumentException("Gameobject is not a root in a scene");
            o.PutInto(s.Data);
        }
    }
}
