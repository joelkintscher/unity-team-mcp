using System.Collections.Generic;
using System.Linq;
using UnityEditor;

namespace UnityMcp
{
    /// <summary>Which assets use which. Built in small steps, because a large project takes a while.</summary>
    internal static class UsageIndex
    {
        private const double StepSeconds = 0.05;

        private static readonly Dictionary<string, List<string>> Users = new Dictionary<string, List<string>>();
        private static string[] queue;
        private static int position;
        private static uint version;

        /// <summary>Continues building. Returns true once the index matches the project.</summary>
        public static bool Ready()
        {
            // Changes whenever any asset is imported, moved or deleted.
            if (queue == null || version != AssetDatabase.GlobalArtifactDependencyVersion)
            {
                version = AssetDatabase.GlobalArtifactDependencyVersion;
                queue = AssetDatabase.GetAllAssetPaths()
                    .Where(p => p.StartsWith("Assets/") && !AssetDatabase.IsValidFolder(p)).ToArray();
                position = 0;
                Users.Clear();
            }
            var end = EditorApplication.timeSinceStartup + StepSeconds;
            while (position < queue.Length && EditorApplication.timeSinceStartup < end)
            {
                var user = queue[position++];
                foreach (var used in AssetDatabase.GetDependencies(user, false))
                {
                    if (used == user) continue;
                    if (!Users.TryGetValue(used, out var list)) Users[used] = list = new List<string>();
                    list.Add(user);
                }
            }
            return position >= queue.Length;
        }

        /// <summary>Only complete after Ready() returned true.</summary>
        public static IReadOnlyList<string> UsersOf(string asset) =>
            Users.TryGetValue(asset, out var list) ? list : new List<string>();
    }
}
