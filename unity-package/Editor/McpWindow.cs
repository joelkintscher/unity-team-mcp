using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcp
{
    /// <summary>Window > Unity MCP: connection, setup, dashboard and what the agents are doing.</summary>
    internal class McpWindow : EditorWindow
    {
        private const string ScriptKey = "UnityMcp.ServerScript";
        private const string DashboardPidKey = "UnityMcp.DashboardPid";
        private const double GoneAfterSeconds = 120; // Without a task. Same as in server/public/dashboard.html.
        private const string ProjectPage = "https://github.com/joelkintscher/unity-team-mcp";

        private static readonly Color Good = new Color(0.42f, 0.78f, 0.58f);
        private static readonly Color Warn = new Color(0.93f, 0.71f, 0.33f);
        private static readonly Color Bad = new Color(1f, 0.55f, 0.48f);
        private static readonly Color Idle = new Color(0.6f, 0.6f, 0.6f);

        private JObject team;
        private DateTime teamRead;
        private double nextRefresh;
        private Vector2 scroll;
        private string script;
        // Unity would keep these across script reloads otherwise, and turn null into "".
        [NonSerialized] private bool openingDashboard;
        [NonSerialized] private string dashboardUrl;
        [NonSerialized] private double nextSearch;
        [NonSerialized] private string dashboardProblem;

        private static string Project => Path.GetDirectoryName(Path.GetFullPath(Application.dataPath)).Replace('\\', '/');

        [MenuItem("Window/Unity MCP")]
        private static void Open() => GetWindow<McpWindow>("Unity MCP").minSize = new Vector2(300, 260);

        [InitializeOnLoadMethod]
        private static void StopDashboardOnQuit() => EditorApplication.quitting += () =>
        {
            var pid = SessionState.GetInt(DashboardPidKey, 0);
            if (pid == 0) return;
            try
            {
                using (var process = Process.GetProcessById(pid))
                    if (process.ProcessName.StartsWith("node", StringComparison.OrdinalIgnoreCase)) process.Kill();
            }
            catch (Exception)
            {
                // It has already ended.
            }
        };

        private void OnEnable()
        {
            script = FindScript();
            nextRefresh = 0;
            // OnInspectorUpdate does not run while Unity is in the background, which is when agents work.
            EditorApplication.update += Refresh;
        }

        private void OnDisable() => EditorApplication.update -= Refresh;

        private void Refresh()
        {
            if (EditorApplication.timeSinceStartup < nextRefresh) return;
            nextRefresh = EditorApplication.timeSinceStartup + 1;
            ReadTeam();
            FindDashboard();
            Repaint();
        }

        /// <summary>An agent may start or end the dashboard at any time.</summary>
        private async void FindDashboard()
        {
            if (openingDashboard || EditorApplication.timeSinceStartup < nextSearch) return;
            nextSearch = EditorApplication.timeSinceStartup + 5;
            dashboardUrl = await DashboardLauncher.Find(Project);
        }

        private void OnGUI()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll);
            Section("Connection");
            DrawConnection();
            Section("Dashboard");
            DrawDashboard();
            Section("Agents");
            DrawAgents();
            Section("Setup");
            DrawSetup();
            GUILayout.Space(8);
            EditorGUILayout.EndScrollView();
        }

        private static void DrawConnection()
        {
            if (Bridge.Port == 0)
            {
                Row(Bad, "Not reachable", "No local port could be opened. See the console.");
                return;
            }
            var last = Bridge.LastAgentCall;
            if (last < 0) Row(Idle, "Waiting for an agent", $"Port {Bridge.Port}");
            else
            {
                var seconds = EditorApplication.timeSinceStartup - last;
                Row(seconds < 60 ? Good : Idle, $"Last agent call {Ago(seconds)}", $"Port {Bridge.Port}");
            }

            var ready = InputDetection.State == "ready";
            Row(ready ? Good : Warn, ready ? "Playtests can simulate input" : "Playtest input is " + InputDetection.State, null);
            if (!ready) EditorGUILayout.HelpBox(InputDetection.Hint, MessageType.Warning);
        }

        private void DrawDashboard()
        {
            using (new EditorGUI.DisabledScope(openingDashboard || script == null))
                if (GUILayout.Button(openingDashboard ? "Starting..." : "Open dashboard in browser", GUILayout.Height(26)))
                    OpenDashboard();
            if (dashboardUrl != null)
            {
                if (EditorGUILayout.LinkButton(dashboardUrl)) Application.OpenURL(dashboardUrl);
            }
            else if (script != null) EditorGUILayout.LabelField("Not running. The button starts it.", EditorStyles.miniLabel);
            if (script == null) EditorGUILayout.LabelField("Needs the server, see Setup.", EditorStyles.miniLabel);
            if (dashboardProblem != null) EditorGUILayout.HelpBox(dashboardProblem, MessageType.Error);
        }

        private void DrawAgents()
        {
            var agents = team?["agents"] as JArray;
            if (team != null && (int)team["total"] > 0)
            {
                var done = (int)team["done"];
                var total = (int)team["total"];
                EditorGUI.ProgressBar(EditorGUILayout.GetControlRect(false, 18), done / (float)total, $"{done} of {total} tasks done");
                GUILayout.Space(4);
            }

            var shown = 0;
            foreach (var agent in agents ?? new JArray())
            {
                var idle = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - (long)agent["lastSeen"]) / 1000.0;
                var task = (string)agent["task"];
                if (idle > (task != null ? (double)team["leaseMs"] / 1000 : GoneAfterSeconds)) continue;
                shown++;
                Row(task != null ? Good : Idle, (string)agent["id"], Ago(idle));
                using (new EditorGUI.IndentLevelScope(2))
                    EditorGUILayout.LabelField(task ?? "No task", EditorStyles.wordWrappedMiniLabel);
            }
            if (shown == 0) EditorGUILayout.LabelField("No agent is active right now.", EditorStyles.wordWrappedMiniLabel);
        }

        private void DrawSetup()
        {
            if (script == null)
            {
                EditorGUILayout.HelpBox(
                    "The server was not found. Run \"npm install\" and \"npm run build\" in the server folder of unity-team-mcp, " +
                    "then search again or choose server/dist/index.js yourself.", MessageType.Info);
            }
            else
            {
                EditorGUILayout.LabelField("Run this once in a terminal to connect Claude Code:", EditorStyles.wordWrappedLabel);
                var command = DashboardLauncher.SetupCommand(script, Project);
                EditorGUILayout.SelectableLabel(command, EditorStyles.textArea,
                    GUILayout.Height(EditorStyles.textArea.CalcHeight(new GUIContent(command), position.width - 24) + 4));
                if (Application.platform == RuntimePlatform.WindowsEditor)
                    EditorGUILayout.LabelField("Use the Command Prompt; PowerShell can drop the \"--\".", EditorStyles.wordWrappedMiniLabel);
                if (GUILayout.Button("Copy command"))
                {
                    EditorGUIUtility.systemCopyBuffer = command;
                    ShowNotification(new GUIContent("Copied"));
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                if (script == null && GUILayout.Button("Search again")) script = FindScript();
                if (GUILayout.Button("Choose server..."))
                {
                    var chosen = EditorUtility.OpenFilePanel("Choose server/dist/index.js", script ?? Project, "js");
                    if (!string.IsNullOrEmpty(chosen))
                    {
                        EditorPrefs.SetString(ScriptKey, chosen);
                        script = FindScript();
                    }
                    GUIUtility.ExitGUI(); // The dialog invalidates the current layout.
                }
            }
            if (EditorGUILayout.LinkButton("Project page and instructions")) Application.OpenURL(ProjectPage);
        }

        private async void OpenDashboard()
        {
            openingDashboard = true;
            dashboardProblem = null;
            try
            {
                var url = await DashboardLauncher.Find(Project);
                if (url == null)
                {
                    using (var process = DashboardLauncher.Start(script, Project))
                    {
                        SessionState.SetInt(DashboardPidKey, process.Id);
                        for (var i = 0; i < 20 && url == null && !process.HasExited; i++)
                        {
                            await Task.Delay(500);
                            url = await DashboardLauncher.Find(Project);
                        }
                    }
                }
                dashboardUrl = url;
                if (url != null) Application.OpenURL(url);
                else dashboardProblem = "The dashboard did not start. Check that Node.js 22.13 or later is installed, or ask Claude for the dashboard.";
            }
            catch (Exception e)
            {
                dashboardProblem = $"The dashboard could not be started. Is Node.js installed? ({e.Message})";
            }
            finally
            {
                openingDashboard = false;
                Repaint();
            }
        }

        /// <summary>The server's snapshot of the team; written on every change.</summary>
        private void ReadTeam()
        {
            var file = Path.Combine(Bridge.StateDir, "team.json");
            try
            {
                var written = File.GetLastWriteTimeUtc(file);
                if (written == teamRead || !File.Exists(file)) return;
                // Shared, so that the server can replace the file meanwhile.
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream))
                    team = JObject.Parse(reader.ReadToEnd());
                teamRead = written;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is JsonException)
            {
                // Being replaced right now; the next refresh gets it.
            }
        }

        private static string FindScript()
        {
            var chosen = EditorPrefs.GetString(ScriptKey, "");
            if (chosen != "" && File.Exists(chosen)) return chosen;
            // Installed from disk, the package lies next to the server.
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(McpWindow).Assembly);
            if (package == null) return null;
            var sibling = Path.GetFullPath(Path.Combine(package.resolvedPath, "..", "server", "dist", "index.js")).Replace('\\', '/');
            return File.Exists(sibling) ? sibling : null;
        }

        private static void Section(string title)
        {
            GUILayout.Space(10);
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
        }

        private static void Row(Color color, string text, string detail)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                var rect = GUILayoutUtility.GetRect(16, EditorGUIUtility.singleLineHeight, GUILayout.Width(16));
                EditorGUI.DrawRect(new Rect(rect.x + 4, rect.center.y - 4, 8, 8), color);
                GUILayout.Label(text);
                GUILayout.FlexibleSpace();
                if (detail != null) GUILayout.Label(detail, EditorStyles.miniLabel);
            }
        }

        private static string Ago(double seconds) =>
            seconds < 5 ? "just now" : seconds < 60 ? $"{(int)seconds}s ago" : seconds < 3600 ? $"{(int)(seconds / 60)}m ago" : $"{(int)(seconds / 3600)}h ago";
    }
}
