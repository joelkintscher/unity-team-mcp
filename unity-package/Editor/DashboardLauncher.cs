using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace UnityMcp
{
    /// <summary>Finds and starts the browser dashboard, which is part of the Node.js server.</summary>
    internal static class DashboardLauncher
    {
        private const string NodeFlags = "--disable-warning=ExperimentalWarning";
        private const int FirstPort = 7420; // Same range as in server/src/dashboard.ts.
        private const int PortCount = 10;

        private static readonly bool Windows = Path.DirectorySeparatorChar == '\\';
        private static readonly HttpClient Http =
            new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(1.5) };

        /// <summary>Address of the dashboard that already runs for this project, or null.</summary>
        public static async Task<string> Find(string project)
        {
            var urls = await Task.WhenAll(Enumerable.Range(FirstPort, PortCount).Select(async port =>
            {
                var url = $"http://127.0.0.1:{port}/";
                try
                {
                    var answer = JObject.Parse(await Http.GetStringAsync(url + "api/project"));
                    return SamePath((string)answer["project"], project) ? url : null;
                }
                catch (Exception)
                {
                    return null; // Nothing there, or another program.
                }
            }));
            return urls.FirstOrDefault(u => u != null);
        }

        public static Process Start(string script, string project)
        {
            var info = new ProcessStartInfo { UseShellExecute = false, CreateNoWindow = true };
            info.Environment["UNITY_PROJECT_PATH"] = project;
            if (Windows)
            {
                info.FileName = "node";
                info.Arguments = $"{NodeFlags} {Quote(script)} dashboard";
            }
            else
            {
                // Programs started from the Finder or a launcher do not have the user's PATH; a login shell does.
                var shell = Environment.GetEnvironmentVariable("SHELL");
                info.FileName = string.IsNullOrEmpty(shell) ? "/bin/sh" : shell;
                info.Environment["UNITY_MCP_SCRIPT"] = script;
                info.Environment["PATH"] = Environment.GetEnvironmentVariable("PATH") + ":/opt/homebrew/bin:/usr/local/bin";
                info.Arguments = $"-lc \"exec node {NodeFlags} \\\"$UNITY_MCP_SCRIPT\\\" dashboard\"";
            }
            return Process.Start(info);
        }

        /// <summary>Command that registers the server in Claude Code.</summary>
        public static string SetupCommand(string script, string project) =>
            $"claude mcp add unity-team --env {Quote("UNITY_PROJECT_PATH=" + project)} -- node {NodeFlags} {Quote(script)}";

        private static string Quote(string value)
        {
            if (Windows) return $"\"{value}\"";
            return value.All(c => char.IsLetterOrDigit(c) || "/._-=".IndexOf(c) >= 0)
                ? value
                : "'" + value.Replace("'", "'\\''") + "'";
        }

        private static bool SamePath(string a, string b) =>
            a != null && string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

        private static string Normalize(string path) => path.Replace('\\', '/').TrimEnd('/');
    }
}
