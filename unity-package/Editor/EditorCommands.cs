using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityMcp
{
    [InitializeOnLoad]
    internal static class EditorCommands
    {
        private const string ErrorsKey = "UnityMcp.CompileErrors";
        private const string RefreshKey = "UnityMcp.RefreshId";

        static EditorCommands()
        {
            CompilationPipeline.compilationStarted += _ => SessionState.SetString(ErrorsKey, "[]");
            CompilationPipeline.assemblyCompilationFinished += (_, messages) =>
            {
                var errors = CompileErrors();
                foreach (var m in messages.Where(m => m.type == CompilerMessageType.Error)) errors.Add(m.message);
                SessionState.SetString(ErrorsKey, errors.ToString());
            };
        }

        public static JArray CompileErrors() => JArray.Parse(SessionState.GetString(ErrorsKey, "[]"));

        public static JToken Status(JObject p) => new JObject
        {
            ["unity"] = Application.unityVersion,
            ["project"] = Path.GetFileName(Path.GetDirectoryName(Application.dataPath)),
            ["playing"] = EditorApplication.isPlayingOrWillChangePlaymode,
            ["busy"] = EditorApplication.isCompiling || EditorApplication.isUpdating,
            ["refreshId"] = SessionState.GetString(RefreshKey, ""),
            ["compileFailed"] = EditorUtility.scriptCompilationFailed,
            ["compileErrors"] = CompileErrors(),
            ["input"] = InputDetection.Report().DeepClone(),
            ["activeScene"] = SceneManager.GetActiveScene().path,
            ["scenes"] = new JArray(Scenes.Open().Select(s => new JObject { ["path"] = s.path, ["dirty"] = s.isDirty })),
        };

        /// <summary>Answers first and refreshes afterwards, because the refresh may reload this very assembly.</summary>
        public static JToken Refresh(JObject p)
        {
            RequireEditMode();
            var id = (string)p["id"];
            EditorApplication.delayCall += () =>
            {
                SessionState.SetString(RefreshKey, id);
                AssetDatabase.Refresh();
            };
            return true;
        }

        public static JToken OpenScene(JObject p)
        {
            RequireEditMode();
            var path = AssetPath((string)p["scene"], ".unity");
            var replace = (bool?)p["replace"] ?? false;
            var create = (bool?)p["create"] ?? false;
            if (create && File.Exists(path)) throw new CommandException($"{path} already exists.");
            if (!create && !File.Exists(path)) throw new CommandException($"{path} does not exist.");

            var dirty = Scenes.Open().Where(s => s.isDirty).Select(s => s.path == "" ? "(unsaved scene)" : s.path).ToArray();
            if (replace && dirty.Length > 0)
                throw new CommandException($"Unsaved changes in {string.Join(", ", dirty)}. Save them first.");

            if (create)
            {
                var scene = EditorSceneManager.NewScene(
                    NewSceneSetup.DefaultGameObjects, replace ? NewSceneMode.Single : NewSceneMode.Additive);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                if (!EditorSceneManager.SaveScene(scene, path)) throw new CommandException($"Could not save {path}.");
            }
            else
            {
                EditorSceneManager.OpenScene(path, replace ? OpenSceneMode.Single : OpenSceneMode.Additive);
            }

            var active = SceneManager.GetActiveScene().path;
            var result = new JObject { ["opened"] = path, ["activeScene"] = active };
            if (active != path) result["hint"] = $"Pass scene \"{path}\" to unity_edit to change it.";
            return result;
        }

        /// <summary>
        /// Loads open scenes again after their files changed outside of Unity. Must happen before the next import, which
        /// would ask the user what to do and block the editor until they answer.
        /// </summary>
        public static JToken ReloadScenes(JObject p)
        {
            RequireEditMode();
            var changed = p["scenes"].Select(s => (string)s).ToArray();
            var active = SceneManager.GetActiveScene().path;
            foreach (var scene in Scenes.Open().Where(s => changed.Contains(s.path)).ToArray())
            {
                var path = scene.path;
                var exists = File.Exists(path);
                if (SceneManager.sceneCount > 1)
                {
                    EditorSceneManager.CloseScene(scene, true);
                    if (exists) EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                }
                else if (exists) EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
                else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            }
            var restored = Scenes.Open().FirstOrDefault(s => s.path == active);
            if (restored.IsValid()) SceneManager.SetActiveScene(restored);
            return true;
        }

        public static void RequireCompiled()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
                throw new CommandException("Unity is still compiling. Call unity_compile and wait for its result first.");
            if (EditorUtility.scriptCompilationFailed)
                throw new CommandException("Scripts do not compile. Fix the errors that unity_compile reports first.");
        }

        public static void RequireEditMode()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new CommandException("Unity is in play mode. Wait for the playtest to end, or ask the user to stop playing.");
        }

        public static string AssetPath(string path, string extension)
        {
            path = (path ?? "").Replace('\\', '/');
            if (!path.StartsWith("Assets/") || path.Split('/').Contains("..") ||
                !path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                throw new CommandException($"\"{path}\" must be a path like Assets/.../Name{extension}.");
            return path;
        }
    }
}
