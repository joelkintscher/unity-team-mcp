using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEditor.Compilation;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace UnityEditor
{
    public class InitializeOnLoadAttribute : Attribute { }
    public class SceneAsset : Object { }
    public class DefaultAsset : Object { }
    public class MonoScript : Object
    {
        public static MonoScript FromMonoBehaviour(MonoBehaviour b) => new MonoScript { AssetPath = AssetDatabase.ScriptOf(b.GetType()) ?? "Packages/x.cs" };
    }

    public static class SessionState
    {
        private static readonly Dictionary<string, object> Values = new Dictionary<string, object>();
        private static T Get<T>(string k, T d) => Values.TryGetValue(k, out var v) ? (T)v : d;
        public static string GetString(string k, string d) => Get(k, d);
        public static int GetInt(string k, int d) => Get(k, d);
        public static float GetFloat(string k, float d) => Get(k, d);
        public static void SetString(string k, string v) => Values[k] = v;
        public static void SetInt(string k, int v) => Values[k] = v;
        public static void SetFloat(string k, float v) => Values[k] = v;
    }

    public static class AssemblyReloadEvents
    {
        public static event Action beforeAssemblyReload;
        internal static void Fire() { beforeAssemblyReload?.Invoke(); beforeAssemblyReload = null; }
    }

    public static class EditorApplication
    {
        public delegate void CallbackFunction();
        public static CallbackFunction update, delayCall;
        public static event Action quitting;
        private static readonly Stopwatch Watch = Stopwatch.StartNew();
        public static double timeSinceStartup => Watch.Elapsed.TotalSeconds;
        public static bool isPlaying { get; private set; }
        public static bool isPlayingOrWillChangePlaymode { get; private set; }
        public static bool isCompiling { get; private set; }
        public static bool isUpdating => false;
        public static bool isPaused { get; set; }
        public static bool ExecuteMenuItem(string item) => true;

        /// <summary>Loads the plugin again. Set by the host.</summary>
        public static Action ReloadScripts;
        private static List<(string Path, JObject Content, bool Dirty)> backup;
        private static bool exit;
        private static int compileTicks;

        public static void EnterPlaymode() => isPlayingOrWillChangePlaymode = true;
        public static void ExitPlaymode() => exit = isPlayingOrWillChangePlaymode;
        internal static void StartCompiling() { isCompiling = true; compileTicks = 20; }

        public static void ClearEvents()
        {
            update = delayCall = null;
            quitting = null;
            Application.ClearEvents();
            CompilationPipeline.ClearEvents();
        }
        public static void Quit() => quitting?.Invoke();

        /// <summary>One round of the editor's main loop.</summary>
        public static void Tick()
        {
            if (isCompiling && --compileTicks == 0)
            {
                isCompiling = false;
                if (CompilationPipeline.Finish()) ReloadScripts();
            }
            if (exit) LeavePlayMode();
            else if (isPlayingOrWillChangePlaymode && !isPlaying) StartPlaying();
            if (isPlaying) Frame();
            var calls = delayCall;
            delayCall = null;
            Protect(() => calls?.Invoke());
            Protect(() => update?.Invoke());
        }

        private static void StartPlaying()
        {
            backup = SceneData.Open.Select(s => (s.Path, SceneFiles.Write(s.Roots), s.Dirty)).ToList();
            ReloadScripts();
            if (EditorSceneManager.playModeStartScene != null) EditorSceneManager.OpenScene(EditorSceneManager.playModeStartScene.AssetPath, OpenSceneMode.Single);
            isPlaying = true;
            Time.frameCount = 0;
            Time.unscaledTime = Time.LastFrame = 0;
            Time.Watch.Restart();
            Send("Awake");
            Send("Start");
        }

        private static void LeavePlayMode()
        {
            exit = false;
            isPlaying = isPlayingOrWillChangePlaymode = false;
            FakeInput.Keys.Clear();
            if (backup == null) return;
            var active = SceneData.Active.Path;
            SceneData.Open.Clear();
            SceneData.Persistent.Roots.Clear();
            foreach (var (path, content, dirty) in backup) EditorSceneManager.Add(path, content).Dirty = dirty;
            SceneData.Active = SceneData.Open.FirstOrDefault(s => s.Path == active) ?? SceneData.Open[0];
            backup = null;
        }

        private static void Frame()
        {
            if (isPaused) return;
            Time.frameCount++;
            Time.unscaledTime = (float)Time.Watch.Elapsed.TotalSeconds;
            Time.unscaledDeltaTime = Time.unscaledTime - Time.LastFrame;
            Time.LastFrame = Time.unscaledTime;
            Send("Update");
        }

        private static void Send(string message)
        {
            foreach (var o in SceneData.Open.Append(SceneData.Persistent).SelectMany(s => s.Roots.ToArray()))
                foreach (var b in o.gameObject.GetComponentsInChildren<MonoBehaviour>())
                    Protect(() => b.GetType().GetMethod(message, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.Invoke(b, null));
        }
        private static void Protect(Action a)
        {
            try { a(); }
            catch (TargetInvocationException e) { UnityEngine.Debug.LogException(e.InnerException); }
            catch (Exception e) { UnityEngine.Debug.LogException(e); }
        }
    }

    public static class EditorUtility
    {
        public static bool scriptCompilationFailed { get; internal set; }
        public static void SetDirty(Object o) { }
    }
    public static class Handles { public static Vector2 GetMainGameViewSize() => new Vector2(1920, 1080); }
    public static class TypeCache
    {
        /// <summary>The game's scripts. Set by the host.</summary>
        public static System.Reflection.Assembly Game;
        public static IEnumerable<Type> GetTypesDerivedFrom<T>() =>
            typeof(TypeCache).Assembly.GetTypes().Concat(Game.GetTypes()).Where(t => t.IsPublic && t != typeof(T) && typeof(T).IsAssignableFrom(t));
        internal static Type Find(string name) => typeof(TypeCache).Assembly.GetType(name) ?? Game.GetType(name);
    }

    public static class Undo
    {
        private static readonly List<(int Group, Action Revert)> Steps = new List<(int, Action)>();
        private static int group;
        public static int Count => Steps.Count;
        internal static void Add(Action revert) => Steps.Add((group, revert));
        public static void IncrementCurrentGroup() => group++;
        public static int GetCurrentGroup() => group;
        public static void SetCurrentGroupName(string name) { }
        public static void FlushUndoRecordObjects() { }
        public static void CollapseUndoOperations(int to)
        {
            for (var i = 0; i < Steps.Count; i++) if (Steps[i].Group > to) Steps[i] = (to, Steps[i].Revert);
        }
        public static void RevertAllDownToGroup(int to)
        {
            while (Steps.Count > 0 && Steps[Steps.Count - 1].Group >= to)
            {
                var step = Steps[Steps.Count - 1];
                Steps.RemoveAt(Steps.Count - 1);
                step.Revert();
            }
        }
        public static void PerformUndo() { if (Steps.Count > 0) RevertAllDownToGroup(Steps[Steps.Count - 1].Group); }
        public static void RegisterCreatedObjectUndo(Object o, string name) => Add(() => Object.DestroyImmediate(o));
        public static void RecordObject(Object o, string name)
        {
            if (o is Transform t) { var (p, r, s) = (t.localPosition, t.localEulerAngles, t.localScale); Add(() => { t.localPosition = p; t.localEulerAngles = r; t.localScale = s; }); }
            if (o is GameObject g) { var (n, a, l, tag) = (g.name, g.activeSelf, g.layer, g.tag); Add(() => { g.name = n; g.SetActive(a); g.layer = l; g.tag = tag; }); }
        }
        public static void SetTransformParent(Transform t, Transform parent, string name)
        {
            var (above, index, home) = (t.Above, t.Index, t.gameObject.SceneData);
            Add(() => t.Attach(above, index, home));
            t.SetParent(parent, true);
        }
        public static Component AddComponent(GameObject o, Type type)
        {
            if (type.GetCustomAttribute<DisallowMultipleComponent>() != null && o.All.Any(type.IsInstanceOfType)) return null;
            var before = o.All.ToArray();
            Add(() => { foreach (var c in o.All.Except(before).ToArray()) Object.DestroyImmediate(c); });
            return o.Add(type);
        }
        public static void DestroyObjectImmediate(Object o)
        {
            if (o is Component c)
            {
                if (c.gameObject.All.Any(other => other != c && other.GetType().GetCustomAttributes<RequireComponent>().Any(r => r.Type.IsInstanceOfType(c))))
                {
                    UnityEngine.Debug.LogError($"Can't remove {c.GetType().Name} because another component depends on it");
                    return;
                }
                var index = c.gameObject.All.IndexOf(c);
                Add(() => { c.gameObject.All.Insert(index, c); c.Destroyed = false; });
            }
            else if (o is GameObject g)
            {
                var (above, index, home) = (g.transform.Above, g.transform.Index, g.SceneData);
                Add(() => { g.Mark(false); g.transform.Attach(above, index, home); });
            }
            Object.DestroyImmediate(o);
        }
    }

    // ---- Files ----

    /// <summary>Scenes and prefabs as JSON.</summary>
    internal static class SceneFiles
    {
        public static JObject Write(IEnumerable<Transform> roots)
        {
            var all = roots.SelectMany(r => r.gameObject.GetComponentsInChildren<Transform>(true)).ToList();
            JToken Reference(Object o)
            {
                if (o == null) return JValue.CreateNull();
                if (o.AssetPath != null) return new JObject { ["guid"] = AssetDatabase.AssetPathToGUID(o.AssetPath), ["type"] = o.GetType().FullName };
                var owner = o is Component c ? c.gameObject : o as GameObject;
                return new JObject { ["local"] = all.IndexOf(owner.transform), ["type"] = o.GetType().FullName };
            }
            return new JObject
            {
                ["objects"] = new JArray(all.Select(t => new JObject
                {
                    ["name"] = t.name, ["parent"] = t.Above is null ? -1 : all.IndexOf(t.Above), ["active"] = t.gameObject.activeSelf,
                    ["tag"] = t.gameObject.tag, ["layer"] = t.gameObject.layer, ["prefab"] = t.gameObject.PrefabGuid,
                    ["position"] = JToken.FromObject(t.localPosition), ["rotation"] = JToken.FromObject(t.localEulerAngles), ["scale"] = JToken.FromObject(t.localScale),
                    ["components"] = new JArray(t.gameObject.All.Select(c => c is MissingScript m
                        ? new JObject { ["type"] = m.Type, ["fields"] = m.Fields }
                        : new JObject { ["type"] = c.GetType().FullName, ["fields"] = new JObject(Fields.Of(c.GetType()).Select(f => new JProperty(f.Name, Fields.Write(f.GetValue(c), f.FieldType, Reference)))) })),
                })),
            };
        }

        public static List<GameObject> Read(JObject json, SceneData home)
        {
            var made = new List<GameObject>();
            foreach (var j in json["objects"])
            {
                var rect = j["components"].Any(c => (string)c["type"] == typeof(RectTransform).FullName);
                var o = new GameObject((string)j["name"], home, rect ? new[] { typeof(RectTransform) } : new Type[0])
                {
                    tag = (string)j["tag"], layer = (int)j["layer"], PrefabGuid = (string)j["prefab"],
                };
                o.SetActive((bool)j["active"]);
                if ((int)j["parent"] >= 0) o.transform.SetParent(made[(int)j["parent"]].transform, false);
                o.transform.localPosition = j["position"].ToObject<Vector3>();
                o.transform.localEulerAngles = j["rotation"].ToObject<Vector3>();
                o.transform.localScale = j["scale"].ToObject<Vector3>();
                foreach (var c in j["components"])
                {
                    var type = TypeCache.Find((string)c["type"]);
                    if (type == null) o.All.Add(new MissingScript { Type = (string)c["type"], Fields = c["fields"], Destroyed = true });
                    else if (!typeof(Transform).IsAssignableFrom(type) && !o.All.Any(x => x.GetType() == type)) o.All.Add(New(type, o));
                }
                made.Add(o);
            }
            Object Reference(JToken r, Type type)
            {
                if (r["guid"] != null) return AssetDatabase.LoadReference(r, type);
                var target = made[(int)r["local"]];
                return type == typeof(GameObject) ? target : target.All.First(type.IsInstanceOfType);
            }
            var index = 0;
            foreach (var j in json["objects"])
            {
                var o = made[index++];
                foreach (var c in j["components"])
                {
                    var component = o.All.FirstOrDefault(x => x.GetType().FullName == (string)c["type"]);
                    if (component is null) continue;
                    foreach (var f in Fields.Of(component.GetType())) if (c["fields"][f.Name] != null) f.SetValue(component, Fields.Read(c["fields"][f.Name], f.FieldType, Reference));
                }
            }
            return made;
        }

        private static Component New(Type type, GameObject o)
        {
            var c = (Component)Activator.CreateInstance(type);
            c.gameObject = o;
            return c;
        }
    }

    public enum AssetPathToGUIDOptions { IncludeRecentlyDeletedAssets, OnlyExistingAssets }
    public class AssetImporter : Object
    {
        public static AssetImporter GetAtPath(string path) => AssetDatabase.Importer(path);
        public void SaveAndReimport() => AssetDatabase.SaveImporter(this);
    }
    public enum TextureImporterType { Default, NormalMap, GUI, Sprite = 8 }
    public class TextureImporter : AssetImporter
    {
        [SerializeField] private int m_MaxTextureSize = 2048;
        [SerializeField] internal int m_TextureType;
        public TextureImporterType textureType { get => (TextureImporterType)m_TextureType; set => m_TextureType = (int)value; }
    }

    public static class AssetDatabase
    {
        private static readonly Dictionary<string, Object> Loaded = new Dictionary<string, Object>();
        private static string scripts;
        /// <summary>Questions Unity would have asked the user, which block the editor.</summary>
        public static readonly List<string> Dialogs = new List<string>();
        public static uint GlobalArtifactDependencyVersion { get; private set; }
        public static string Root => Path.GetDirectoryName(Application.dataPath);
        public static bool IsAssetImportWorkerProcess() => false;
        public static bool IsOpenForEdit(Object o) => true;
        public static bool IsValidFolder(string path) => Directory.Exists(path) && File.Exists(path + ".meta") || path == "Assets";
        private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
        private static JObject Meta(string path) => JObject.Parse(File.ReadAllText(path + ".meta"));

        public static string AssetPathToGUID(string path, AssetPathToGUIDOptions options = 0) =>
            path != "Assets" && Exists(path) && File.Exists(path + ".meta") ? (string)Meta(path)["guid"] : path.StartsWith("Resources/") ? "0000" : "";
        public static string GUIDToAssetPath(string guid) =>
            Directory.EnumerateFiles("Assets", "*.meta", SearchOption.AllDirectories).Select(m => m.Replace('\\', '/').Substring(0, m.Length - 5))
                .FirstOrDefault(p => Exists(p) && AssetPathToGUID(p) == guid) ?? "";
        public static string[] GetAllAssetPaths() => Directory.EnumerateFiles("Assets", "*.meta", SearchOption.AllDirectories)
            .Select(m => m.Substring(0, m.Length - 5)).Where(Exists).Append("Packages/some/file.asset").ToArray();
        public static string GetAssetPath(Object o) => o?.AssetPath ?? "";
        public static Type GetMainAssetTypeAtPath(string path) => LoadMainAssetAtPath(path)?.GetType();

        public static string[] FindAssets(string filter, string[] folders)
        {
            var words = filter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return GetAllAssetPaths().Where(p => folders.Any(f => p.StartsWith(f + "/"))).Where(p => words.All(w => w.StartsWith("t:")
                ? TypeMatches(GetMainAssetTypeAtPath(p), w.Substring(2), p)
                : Path.GetFileNameWithoutExtension(p).Contains(w, StringComparison.OrdinalIgnoreCase))).Select(p => AssetPathToGUID(p)).ToArray();
        }
        private static bool TypeMatches(Type type, string name, string path)
        {
            if (name == "Prefab") return path.EndsWith(".prefab");
            for (; type != null; type = type.BaseType) if (type.Name == name) return true;
            return false;
        }

        public static string[] GetDependencies(string path, bool recursive) => !File.Exists(path) || path.EndsWith(".png")
            ? new[] { path }
            : Regex.Matches(File.ReadAllText(path), "\"guid\": ?\"(\\w+)\"").Select(m => GUIDToAssetPath(m.Groups[1].Value)).Where(p => p != "").Append(path).Distinct().ToArray();

        internal static string ScriptOf(Type type) => GetAllAssetPaths().FirstOrDefault(p => Path.GetFileName(p) == type.Name + ".cs");

        public static Object[] LoadAllAssetsAtPath(string path)
        {
            var main = LoadMainAssetAtPath(path);
            if (main is Texture2D && ((TextureImporter)Importer(path)).textureType == TextureImporterType.Sprite)
                return new[] { main, new Sprite { name = main.name, AssetPath = path } };
            return main == null ? new Object[0] : new[] { main };
        }
        public static T LoadAssetAtPath<T>(string path) where T : Object => LoadAllAssetsAtPath(path).OfType<T>().FirstOrDefault();
        public static Object LoadMainAssetAtPath(string path)
        {
            if (string.IsNullOrEmpty(path) || !Exists(path) || !File.Exists(path + ".meta")) return null;
            if (Loaded.TryGetValue(path, out var known) && known != null) return known;
            var made = Load(path);
            made.AssetPath = path;
            if (!(made is GameObject)) made.name = Path.GetFileNameWithoutExtension(path);
            return Loaded[path] = made;
        }
        private static Object Load(string path)
        {
            if (Directory.Exists(path)) return new DefaultAsset();
            switch (Path.GetExtension(path))
            {
                case ".unity": return new SceneAsset();
                case ".cs": return new MonoScript();
                case ".png": return new Texture2D();
                case ".prefab":
                    var root = SceneFiles.Read(JObject.Parse(File.ReadAllText(path)), null)[0];
                    return root;
                case ".mat":
                    var j = JObject.Parse(File.ReadAllText(path));
                    var material = new Material((string)j["shader"] == "Standard" ? Shader.Standard : Shader.Error);
                    foreach (var p in Shader.Properties)
                        material.Values[p.Name] = p.Type == UnityEngine.Rendering.ShaderPropertyType.Texture
                            ? j["values"][p.Name].Type == JTokenType.Null ? null : LoadReference(j["values"][p.Name], typeof(Texture))
                            : j["values"][p.Name].ToObject(p.Default.GetType());
                    foreach (var k in j["keywords"]) material.EnableKeyword((string)k);
                    return material;
                case ".asset":
                    var data = JObject.Parse(File.ReadAllText(path));
                    var o = ScriptableObject.CreateInstance(TypeCache.Find((string)data["type"]));
                    foreach (var f in Fields.Of(o.GetType())) f.SetValue(o, Fields.Read(data["fields"][f.Name], f.FieldType, LoadReference));
                    return o;
                default: return new DefaultAsset();
            }
        }
        internal static Object LoadReference(JToken r, Type type)
        {
            if ((string)r["guid"] == "0000") return Material.Default;
            var path = GUIDToAssetPath((string)r["guid"]);
            var found = LoadAllAssetsAtPath(path).FirstOrDefault(type.IsInstanceOfType);
            if (found == null && LoadMainAssetAtPath(path) is GameObject g) found = g.All.FirstOrDefault(type.IsInstanceOfType);
            return found ?? Fields.Dangling(type);
        }

        private static JToken Reference(Object o) => o == null ? JValue.CreateNull() : new JObject { ["guid"] = AssetPathToGUID(o.AssetPath), ["type"] = o.GetType().FullName };
        public static void CreateAsset(Object o, string path)
        {
            if (!IsValidFolder(Path.GetDirectoryName(path))) throw new Exception($"Couldn't create asset file! {path}");
            o.AssetPath = path;
            o.name = Path.GetFileNameWithoutExtension(path);
            SaveAssetIfDirty(o);
            Import(path);
            Loaded[path] = o;
        }
        public static void SaveAssetIfDirty(Object o)
        {
            var json = o is Material m
                ? new JObject
                {
                    ["shader"] = m.shader.name, ["keywords"] = new JArray(m.shaderKeywords),
                    ["values"] = new JObject(m.Values.Select(v => new JProperty(v.Key, v.Value == null ? JValue.CreateNull() : v.Value is Object x ? Reference(x) : JToken.FromObject(v.Value)))),
                }
                : new JObject { ["type"] = o.GetType().FullName, ["fields"] = new JObject(Fields.Of(o.GetType()).Select(f => new JProperty(f.Name, Fields.Write(f.GetValue(o), f.FieldType, Reference)))) };
            File.WriteAllText(o.AssetPath, json.ToString());
            GlobalArtifactDependencyVersion++;
        }
        internal static void Import(string path)
        {
            if (!File.Exists(path + ".meta")) File.WriteAllText(path + ".meta", new JObject { ["guid"] = Guid.NewGuid().ToString("N") }.ToString());
            Loaded.Remove(path);
            GlobalArtifactDependencyVersion++;
        }
        public static string CreateFolder(string parent, string name)
        {
            Directory.CreateDirectory($"{parent}/{name}");
            Import($"{parent}/{name}");
            return AssetPathToGUID($"{parent}/{name}");
        }
        public static bool CopyAsset(string from, string to) { File.Copy(from, to); Import(to); return true; }
        public static string MoveAsset(string from, string to)
        {
            if (Exists(to)) return "Destination already exists";
            if (Directory.Exists(from)) Directory.Move(from, to); else File.Move(from, to);
            File.Move(from + ".meta", to + ".meta");
            Loaded.Clear();
            GlobalArtifactDependencyVersion++;
            return "";
        }
        public static bool MoveAssetToTrash(string path)
        {
            if (Directory.Exists(path)) Directory.Delete(path, true); else File.Delete(path);
            File.Delete(path + ".meta");
            Loaded.Clear();
            GlobalArtifactDependencyVersion++;
            return true;
        }

        internal static AssetImporter Importer(string path)
        {
            var importer = path.EndsWith(".png") ? new TextureImporter() : new AssetImporter();
            importer.AssetPath = path;
            if (Meta(path)["importer"] is JObject saved) foreach (var f in Fields.Of(importer.GetType())) f.SetValue(importer, saved[f.Name].ToObject(f.FieldType));
            return importer;
        }
        internal static void SaveImporter(AssetImporter i)
        {
            var meta = Meta(i.AssetPath);
            meta["importer"] = new JObject(Fields.Of(i.GetType()).Select(f => new JProperty(f.Name, f.GetValue(i))));
            File.WriteAllText(i.AssetPath + ".meta", meta.ToString());
            Import(i.AssetPath);
        }

        public static void Refresh()
        {
            foreach (var path in Directory.EnumerateFileSystemEntries("Assets", "*", SearchOption.AllDirectories).Where(p => !p.EndsWith(".meta")).ToArray()) Import(path);
            foreach (var meta in Directory.EnumerateFiles("Assets", "*.meta", SearchOption.AllDirectories).Where(m => !Exists(m.Substring(0, m.Length - 5))).ToArray()) File.Delete(meta);
            foreach (var s in SceneData.Open.Where(s => s.Path != "" && (File.Exists(s.Path) ? File.ReadAllText(s.Path) : null) != s.LoadedText)) Dialogs.Add($"{s.Path} was changed externally. Reload?");
            var now = string.Concat(Directory.EnumerateFiles("Assets", "*.cs", SearchOption.AllDirectories).OrderBy(f => f).Select(File.ReadAllText));
            if (scripts != null && scripts != now) CompilationPipeline.Start(now);
            scripts = now;
        }
    }

    public enum InteractionMode { AutomatedAction, UserAction }
    public static class PrefabUtility
    {
        public static GameObject LoadPrefabContents(string path)
        {
            var preview = new SceneData { Name = "preview" };
            return SceneFiles.Read(JObject.Parse(File.ReadAllText(path)), preview)[0];
        }
        public static void UnloadPrefabContents(GameObject root)
        {
            if (root == null) throw new ArgumentException("contentsRoot is null"); // Would also leak the preview scene.
            root.Remove();
        }
        public static GameObject SaveAsPrefabAsset(GameObject root, string path, out bool ok)
        {
            var name = root.name;
            root.name = Path.GetFileNameWithoutExtension(path);
            File.WriteAllText(path, SceneFiles.Write(new[] { root.transform }).ToString());
            root.name = name;
            AssetDatabase.Import(path);
            ok = true;
            return AssetDatabase.LoadAssetAtPath<GameObject>(path);
        }
        public static GameObject SaveAsPrefabAssetAndConnect(GameObject o, string path, InteractionMode mode, out bool ok)
        {
            // Plain folders are fine here: Unity imports them along with the prefab.
            for (var folder = Path.GetDirectoryName(path); folder != "Assets"; folder = Path.GetDirectoryName(folder)) AssetDatabase.Import(folder);
            var saved = SaveAsPrefabAsset(o, path, out ok);
            o.PrefabGuid = AssetDatabase.AssetPathToGUID(path);
            return saved;
        }
        public static Object InstantiatePrefab(Object prefab, Scene scene)
        {
            var path = prefab.AssetPath;
            var o = SceneFiles.Read(JObject.Parse(File.ReadAllText(path)), scene.Data)[0];
            o.PrefabGuid = AssetDatabase.AssetPathToGUID(path);
            return o;
        }
        public static T GetCorrespondingObjectFromSource<T>(T o) where T : Object =>
            o is GameObject g && g.PrefabGuid != null ? (T)AssetDatabase.LoadMainAssetAtPath(AssetDatabase.GUIDToAssetPath(g.PrefabGuid)) : null;
        public static bool IsPrefabAssetMissing(Object o) => o is GameObject g && g.PrefabGuid != null && AssetDatabase.GUIDToAssetPath(g.PrefabGuid) == "";
        public static void RecordPrefabInstancePropertyModifications(Object o) { }
    }
}

namespace UnityEditor.SceneManagement
{
    public enum OpenSceneMode { Single, Additive }
    public enum NewSceneMode { Single, Additive }
    public enum NewSceneSetup { EmptyScene, DefaultGameObjects }
    public class PrefabStage { public string assetPath; public Scene scene; }
    public static class PrefabStageUtility { public static PrefabStage GetCurrentPrefabStage() => null; }
    public static class EditorSceneManager
    {
        public static SceneAsset playModeStartScene;
        internal static SceneData Add(string path, JObject content)
        {
            var data = new SceneData { Path = path, Name = Path.GetFileNameWithoutExtension(path), LoadedText = File.Exists(path) ? File.ReadAllText(path) : null };
            SceneFiles.Read(content, data);
            SceneData.Open.Add(data);
            SceneData.Active ??= data;
            return data;
        }
        private static void CloseAll() { SceneData.Open.Clear(); SceneData.Active = null; }
        public static Scene OpenScene(string path, OpenSceneMode mode = OpenSceneMode.Single)
        {
            var open = SceneData.Open.FirstOrDefault(s => s.Path == path);
            if (mode == OpenSceneMode.Additive && open != null) return new Scene(open); // Unity does not load it again.
            if (mode == OpenSceneMode.Single) CloseAll();
            return new Scene(Add(path, JObject.Parse(File.ReadAllText(path))));
        }
        public static Scene NewScene(NewSceneSetup setup, NewSceneMode mode = NewSceneMode.Single)
        {
            if (mode == NewSceneMode.Additive && SceneData.Open.Any(s => s.Path == "")) throw new InvalidOperationException("Cannot create a new scene additively with an untitled scene unsaved.");
            if (mode == NewSceneMode.Single) CloseAll();
            var data = Add("", new JObject { ["objects"] = new JArray() });
            if (setup == NewSceneSetup.EmptyScene) return new Scene(data);
            new GameObject("Main Camera", data, typeof(Camera), typeof(AudioListener)).tag = "MainCamera";
            new GameObject("Directional Light", data, typeof(Light));
            return new Scene(data);
        }
        public static bool CloseScene(Scene s, bool remove)
        {
            if (SceneData.Open.Count == 1) return false;
            SceneData.Open.Remove(s.Data);
            if (SceneData.Active == s.Data) SceneData.Active = SceneData.Open[0];
            return true;
        }
        public static bool SaveScene(Scene s, string path = "")
        {
            if (path == "") path = s.Data.Path;
            File.WriteAllText(path, s.Data.LoadedText = SceneFiles.Write(s.Data.Roots).ToString());
            for (var folder = Path.GetDirectoryName(path); folder != "Assets"; folder = Path.GetDirectoryName(folder)) AssetDatabase.Import(folder);
            AssetDatabase.Import(path);
            s.Data.Path = path;
            s.Data.Name = Path.GetFileNameWithoutExtension(path);
            s.Data.Dirty = false;
            return true;
        }
        public static bool MarkSceneDirty(Scene s) => s.Data.Dirty = true;
    }
}

namespace UnityEditor.Compilation
{
    public enum CompilerMessageType { Error, Warning }
    public struct CompilerMessage { public string message; public CompilerMessageType type; }
    public class Assembly { public string name; public string[] sourceFiles; }
    public static class CompilationPipeline
    {
        public static event Action<object> compilationStarted;
        public static event Action<string, CompilerMessage[]> assemblyCompilationFinished;
        private static string code;
        internal static void ClearEvents() { compilationStarted = null; assemblyCompilationFinished = null; }
        public static Assembly[] GetAssemblies() => new[]
        {
            new Assembly { name = TypeCache.Game.GetName().Name, sourceFiles = new[] { "Assets/Scripts/Player.cs" } },
            new Assembly { name = "FakeUnity", sourceFiles = new[] { "Packages/unity/x.cs" } },
        };
        internal static void Start(string source) { code = source; compilationStarted?.Invoke(null); EditorApplication.StartCompiling(); }
        /// <summary>"#error" stands for any mistake. Returns whether scripts must be reloaded.</summary>
        internal static bool Finish()
        {
            var errors = Regex.Matches(code, "#error (.*)").Select(m => new CompilerMessage { message = m.Groups[1].Value.Trim() }).ToArray();
            assemblyCompilationFinished?.Invoke("Game.dll", errors);
            return !(EditorUtility.scriptCompilationFailed = errors.Length > 0);
        }
    }
}
namespace UnityEditor.PackageManager
{
    public class PackageInfo { public string version = "1.14.0"; public static PackageInfo FindForAssetPath(string path) => new PackageInfo(); }
}
namespace UnityEditorInternal
{
    public static class InternalEditorUtility { public static string[] tags => new[] { "Untagged", "Player", "MainCamera", "Enemy" }; }
}
