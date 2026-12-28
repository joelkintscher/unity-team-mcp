using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace UnityMcp
{
    /// <summary>Finds scenes, objects and components by the names agents use.</summary>
    public static class Scenes
    {
        private static readonly Regex Indexed = new Regex(@"^(.*)\[(\d+)\]$", RegexOptions.Singleline);

        public static IEnumerable<Scene> Open()
        {
            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (scene.isLoaded) yield return scene;
            }
        }

        public static Scene Get(string path)
        {
            if (path == null) return SceneManager.GetActiveScene();
            foreach (var scene in Open())
                if (string.Equals(scene.path, path, StringComparison.OrdinalIgnoreCase)) return scene;
            throw new CommandException($"Scene \"{path}\" is not open. Open it with unity_open_scene.");
        }

        /// <summary>"Level/Enemies/Orc[2]" is the third child named Orc.</summary>
        public static GameObject Find(Scene scene, string path)
        {
            IEnumerable<Transform> level = scene.GetRootGameObjects().Select(o => o.transform);
            Transform current = null;
            foreach (var part in path.Split('/'))
            {
                var match = Indexed.Match(part);
                var name = match.Success ? match.Groups[1].Value : part;
                var index = match.Success ? int.Parse(match.Groups[2].Value) : 0;
                current = level.Where(t => t.name == name).Skip(index).FirstOrDefault();
                if (current == null) return null;
                level = current.Cast<Transform>();
            }
            return current == null ? null : current.gameObject;
        }

        public static GameObject Require(Scene scene, string path)
        {
            var found = Find(scene, path);
            if (found != null) return found;
            var slash = path.LastIndexOf('/');
            var parent = slash < 0 ? null : Find(scene, path.Substring(0, slash));
            var hint = slash < 0
                ? $" Root objects: {Names(scene.GetRootGameObjects().Select(o => o.transform))}."
                : parent == null
                    ? " Its parent does not exist either."
                    : $" Children of its parent: {Names(parent.transform.Cast<Transform>())}.";
            throw new CommandException($"There is no object \"{path}\".{hint}");
        }

        /// <summary>Searches all open scenes and, while playing, objects kept with DontDestroyOnLoad.</summary>
        public static GameObject FindAnywhere(string path)
        {
            // The active scene wins if several scenes contain the path.
            var found = Find(SceneManager.GetActiveScene(), path);
            if (found != null) return found;
            foreach (var scene in Open())
            {
                found = Find(scene, path);
                if (found != null) return found;
            }
            if (!Application.isPlaying) return null;
            // The DontDestroyOnLoad scene is only reachable through an object in it.
            var probe = new GameObject("UnityMcpProbe") { hideFlags = HideFlags.HideInHierarchy };
            Object.DontDestroyOnLoad(probe);
            var persistent = probe.scene;
            Object.DestroyImmediate(probe);
            return Find(persistent, path);
        }

        public static string PathOf(Transform t)
        {
            var siblings = t.parent != null
                ? t.parent.Cast<Transform>()
                : t.gameObject.scene.GetRootGameObjects().Select(o => o.transform);
            var index = siblings.TakeWhile(s => s != t).Count(s => s.name == t.name);
            var name = index == 0 ? t.name : $"{t.name}[{index}]";
            return t.parent == null ? name : PathOf(t.parent) + "/" + name;
        }

        public static Type ComponentType(string name)
        {
            var found = TypeCache.GetTypesDerivedFrom<Component>()
                .Where(t => !t.IsAbstract && (t.FullName == name || t.Name == name)).ToArray();
            if (found.Length == 1) return found[0];
            if (found.Length == 0)
                throw new CommandException($"There is no component type \"{name}\". Is the script compiled? See unity_compile.");
            var exact = found.Where(t => t.FullName == name).ToArray();
            if (exact.Length == 1) return exact[0];
            throw new CommandException($"\"{name}\" is ambiguous: {string.Join(", ", found.Select(t => t.FullName))}.");
        }

        /// <summary>Finds a component by the name of its type or of a base type, e.g. "Collider".</summary>
        public static Component FindComponent(GameObject o, string name)
        {
            foreach (var component in o.GetComponents<Component>())
            {
                if (component == null) continue; // Missing script.
                for (var type = component.GetType(); type != null; type = type.BaseType)
                    if (type.Name == name || type.FullName == name) return component;
            }
            return null;
        }

        public static Component RequireComponent(GameObject o, string name)
        {
            var found = FindComponent(o, name);
            if (found != null) return found;
            var present = o.GetComponents<Component>().Where(c => c != null).Select(c => c.GetType().Name);
            throw new CommandException($"{o.name} has no component \"{name}\". It has: {string.Join(", ", present)}.");
        }

        private static string Names(IEnumerable<Transform> objects)
        {
            var names = objects.Select(t => t.name).Distinct().Take(20).ToArray();
            return names.Length == 0 ? "none" : string.Join(", ", names);
        }
    }
}
