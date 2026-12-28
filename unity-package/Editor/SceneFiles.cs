using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

namespace UnityMcp
{
    /// <summary>
    /// Notices open scenes whose files changed outside of Unity, for example through git or an agent's file tools, and loads
    /// them again. Otherwise the next import asks the user what to do and blocks the editor until they answer.
    /// </summary>
    [InitializeOnLoad]
    internal static class SceneFiles
    {
        private const string Key = "UnityMcp.SceneFile.";

        static SceneFiles()
        {
            EditorSceneManager.sceneOpened += (scene, _) => Remember(scene.path);
            EditorSceneManager.sceneSaved += scene => Remember(scene.path);
            // Scenes that were open before this package was loaded. After a script reload the known state still counts.
            EditorApplication.update += RememberNew;
        }

        /// <summary>Call before an import. Fails if a scene also has unsaved changes, because one version would be lost.</summary>
        public static void ReloadChanged()
        {
            var changed = Scenes.Open().Where(s => s.path != "" && Known(s.path) != "" && Known(s.path) != Stamp(s.path)).ToArray();
            var conflict = changed.Where(s => s.isDirty).Select(s => s.path).ToArray();
            if (conflict.Length > 0)
                throw new CommandException(
                    $"{string.Join(", ", conflict)} changed on disk and also has unsaved changes in Unity. Ask the user which version to keep.");
            Reload(changed.Select(s => s.path).ToArray());
        }

        public static void Reload(ICollection<string> paths)
        {
            if (paths.Count == 0) return;
            var active = SceneManager.GetActiveScene().path;
            foreach (var scene in Scenes.Open().Where(s => paths.Contains(s.path)).ToArray())
            {
                var path = scene.path;
                // The file must be imported while the scene is closed. Opening does not do that, so Unity would still ask later.
                var placeholder = SceneManager.sceneCount == 1;
                if (placeholder) EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                else EditorSceneManager.CloseScene(scene, true);
                if (!File.Exists(path)) continue;
                AssetDatabase.ImportAsset(path);
                EditorSceneManager.OpenScene(path, placeholder ? OpenSceneMode.Single : OpenSceneMode.Additive);
            }
            var restored = Scenes.Open().FirstOrDefault(s => s.path == active);
            if (restored.IsValid()) SceneManager.SetActiveScene(restored);
        }

        private static void RememberNew()
        {
            EditorApplication.update -= RememberNew;
            foreach (var scene in Scenes.Open().Where(s => s.path != "" && Known(s.path) == "")) Remember(scene.path);
        }

        private static void Remember(string path)
        {
            if (!string.IsNullOrEmpty(path)) SessionState.SetString(Key + path, Stamp(path));
        }

        private static string Known(string path) => SessionState.GetString(Key + path, "");

        private static string Stamp(string path)
        {
            var file = new FileInfo(path);
            return file.Exists ? $"{file.LastWriteTimeUtc.Ticks}/{file.Length}" : "missing";
        }
    }
}
