using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcp
{
    /// <summary>An error whose message is meant for the agent.</summary>
    public class CommandException : Exception
    {
        public CommandException(string message) : base(message) { }
    }

    /// <summary>Returned by commands that need several editor updates. Poll returns null until the result is ready.</summary>
    internal class Pending
    {
        public Func<JToken> Poll;

        /// <summary>Whether it is changing the project already, so that it must not be repeated after a script reload.</summary>
        public bool Running;
    }

    /// <summary>
    /// Local HTTP endpoint for the MCP server. Requests arrive on background threads and run on the main thread.
    /// Port and token survive script reloads, so the MCP server only has to retry while Unity reloads.
    /// </summary>
    [InitializeOnLoad]
    internal static class Bridge
    {
        private class Job
        {
            public string Command;
            public JObject Params;
            public Pending Pending;
            public JObject Response;
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim();
            private int claimed;

            /// <summary>Whoever claims the job first decides whether it runs or is given up.</summary>
            public bool Claim() => Interlocked.Exchange(ref claimed, 1) == 0;

            public void Finish(JObject response)
            {
                Response = response;
                Done.Set();
            }
        }

        private const string Interrupted =
            "Unity reloaded its scripts while the code was running, which ended it there. Check what it did before repeating it.";

        private const string PortKey = "UnityMcp.Port";
        private const string TokenKey = "UnityMcp.Token";
        private const string LastCallKey = "UnityMcp.LastCall";

        private static readonly ConcurrentQueue<Job> Queue = new ConcurrentQueue<Job>();
        private static readonly List<Job> Waiting = new List<Job>();
        private static readonly List<Action> AfterAnswers = new List<Action>();
        private static readonly Dictionary<string, Func<JObject, object>> Commands =
            new Dictionary<string, Func<JObject, object>>
            {
                ["status"] = EditorCommands.Status,
                ["refresh"] = EditorCommands.Refresh,
                ["console"] = ConsoleLog.Read,
                ["open_scene"] = EditorCommands.OpenScene,
                ["reload_scenes"] = EditorCommands.ReloadScenes,
                ["hierarchy"] = SceneReader.Hierarchy,
                ["inspect"] = SceneReader.Inspect,
                ["edit"] = SceneEditor.Edit,
                ["find_assets"] = AssetCommands.Find,
                ["asset_usages"] = AssetCommands.Usages,
                ["edit_assets"] = AssetCommands.Edit,
                ["check"] = HealthCheck.Run,
                ["call"] = MethodCaller.Call,
                ["code"] = CodeRunner.Run,
                ["screenshot"] = Screenshots.Take,
                ["playtest_start"] = Playtest.Start,
                ["playtest_status"] = Playtest.Status,
                ["playtest_stop"] = Playtest.Stop,
                ["tests_start"] = TestRuns.Start,
                ["tests_status"] = TestRuns.Status,
                ["tests_stop"] = TestRuns.Stop,
            };

        private static HttpListener listener;
        private static string token;
        private static volatile bool stopping;
        private static int openRequests;
        private static readonly Stopwatch SinceUpdate = Stopwatch.StartNew();

        /// <summary>Folder shared with the MCP server.</summary>
        public static readonly string StateDir =
            Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".unity-mcp"));

        private static readonly string RegistryFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".unity-mcp", "editors",
            Hash128.Compute(StateDir) + ".json");

        /// <summary>0 while agents cannot reach this editor.</summary>
        public static int Port => listener == null ? 0 : SessionState.GetInt(PortKey, 0);

        /// <summary>EditorApplication.timeSinceStartup of the last call from an agent, or -1.</summary>
        public static float LastAgentCall => SessionState.GetFloat(LastCallKey, -1);

        static Bridge()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            EditorApplication.update += Update;
            AssemblyReloadEvents.beforeAssemblyReload += StopListening;
            EditorApplication.quitting += () =>
            {
                StopListening();
                File.Delete(Path.Combine(StateDir, "bridge.json"));
                File.Delete(RegistryFile);
            };
            Listen();
        }

        /// <summary>
        /// Runs something that may reload scripts once the current command has been answered. EditorApplication.delayCall is
        /// no alternative: Unity does not run it while the user works in another window.
        /// </summary>
        public static void AfterAnswer(Action action) => AfterAnswers.Add(action);

        private static void Listen()
        {
            token = SessionState.GetString(TokenKey, "");
            if (token == "")
            {
                var bytes = new byte[32];
                using (var random = System.Security.Cryptography.RandomNumberGenerator.Create()) random.GetBytes(bytes);
                token = BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
                SessionState.SetString(TokenKey, token);
            }

            var port = SessionState.GetInt(PortKey, 0);
            if (port == 0 || !TryListen(port))
            {
                port = FreePort();
                if (!TryListen(port))
                {
                    UnityEngine.Debug.LogError("[Unity MCP] Could not open a local port. Agents cannot reach this editor.");
                    return;
                }
                SessionState.SetInt(PortKey, port);
            }

            Directory.CreateDirectory(StateDir);
            var ignore = Path.Combine(StateDir, ".gitignore");
            if (!File.Exists(ignore)) File.WriteAllText(ignore, "*\n");
            var endpoint = new JObject
            {
                ["port"] = port,
                ["token"] = token,
                ["pid"] = Process.GetCurrentProcess().Id,
            }.ToString(Formatting.None);
            var file = Path.Combine(StateDir, "bridge.json");
            if (!File.Exists(file) || File.ReadAllText(file) != endpoint) File.WriteAllText(file, endpoint);

            // Lets a server that was not started in a project find the editors that are open.
            Directory.CreateDirectory(Path.GetDirectoryName(RegistryFile));
            File.WriteAllText(RegistryFile, new JObject { ["project"] = Path.GetDirectoryName(StateDir) }.ToString(Formatting.None));

            var active = listener;
            new Thread(() => Accept(active)) { IsBackground = true, Name = "Unity MCP" }.Start();
        }

        private static bool TryListen(int port)
        {
            var candidate = new HttpListener();
            candidate.Prefixes.Add($"http://127.0.0.1:{port}/");
            try
            {
                candidate.Start();
                listener = candidate;
                return true;
            }
            catch (Exception e) when (e is HttpListenerException || e is SocketException)
            {
                return false;
            }
        }

        private static int FreePort()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        private static void StopListening()
        {
            stopping = true;
            // What has not changed the project yet may simply be sent again.
            while (Queue.TryDequeue(out var job)) job.Finish(Retry());
            foreach (var job in Waiting) job.Finish(job.Pending.Running ? Error(Interrupted) : Retry());
            Waiting.Clear();
            // Let answers that are already on their way out.
            SpinWait.SpinUntil(() => Volatile.Read(ref openRequests) == 0, 1000);
            listener?.Close();
            listener = null;
        }

        private static void Accept(HttpListener active)
        {
            while (true)
            {
                HttpListenerContext context;
                try
                {
                    context = active.GetContext();
                }
                catch (Exception)
                {
                    return; // Closed.
                }
                Interlocked.Increment(ref openRequests);
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        Handle(context);
                    }
                    catch (Exception)
                    {
                        context.Response.Abort(); // The client went away.
                    }
                    finally
                    {
                        Interlocked.Decrement(ref openRequests);
                    }
                });
            }
        }

        private static void Handle(HttpListenerContext context)
        {
            var request = context.Request;
            // Web pages can reach local ports too; they cannot know the token and always send an Origin.
            if (request.HttpMethod != "POST" || request.Headers["Origin"] != null ||
                request.Headers["Authorization"] != "Bearer " + token)
            {
                Respond(context, 401, Error("Unauthorized."));
                return;
            }

            JObject body;
            try
            {
                using (var reader = new StreamReader(request.InputStream, Encoding.UTF8))
                    body = JObject.Parse(reader.ReadToEnd());
            }
            catch (JsonException e)
            {
                Respond(context, 400, Error("Invalid JSON: " + e.Message));
                return;
            }

            var job = new Job { Command = (string)body["command"], Params = body["params"] as JObject ?? new JObject() };
            Queue.Enqueue(job);
            if (stopping)
            {
                Respond(context, 200, Retry());
                return;
            }
            while (!job.Done.Wait(500))
            {
                // Reading the time from another thread is only a rough check, which is all that is needed.
                var dialog = SinceUpdate.ElapsedMilliseconds > 2000 ? Dialogs.Describe() : null;
                if (dialog == null || job.Done.IsSet) continue;
                var effect = job.Claim() ? "Nothing was done." : "The call had already started, so check what it did.";
                Respond(context, 200, Error($"Unity waits for the user to answer a dialog: {dialog}. {effect} Ask the user to answer it."));
                return;
            }
            Respond(context, 200, job.Response);
        }

        private static void Respond(HttpListenerContext context, int status, JObject body)
        {
            var bytes = Encoding.UTF8.GetBytes(body.ToString(Formatting.None));
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = bytes.Length;
            context.Response.OutputStream.Write(bytes, 0, bytes.Length);
            context.Response.Close();
        }

        private static JObject Error(string message) => new JObject { ["ok"] = false, ["error"] = message };

        private static JObject Retry() =>
            new JObject { ["ok"] = false, ["retry"] = true, ["error"] = "Unity is reloading scripts." };

        private static void Update()
        {
            SinceUpdate.Restart();
            foreach (var action in AfterAnswers.ToArray())
            {
                AfterAnswers.Remove(action);
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    UnityEngine.Debug.LogException(e);
                }
            }
            for (var i = Waiting.Count - 1; i >= 0; i--)
            {
                var job = Waiting[i];
                if (Run(job, () => job.Pending.Poll())) Waiting.RemoveAt(i);
            }
            while (Queue.TryDequeue(out var job))
            {
                if (!job.Claim()) continue; // Given up because of a dialog.
                var next = job;
                // The dashboard asks for the status all the time; that is not an agent at work.
                if (next.Params["observer"] == null) SessionState.SetFloat(LastCallKey, (float)EditorApplication.timeSinceStartup);
                var done = Run(next, () =>
                {
                    if (next.Command == null || !Commands.TryGetValue(next.Command, out var command))
                        throw new CommandException($"Unknown command \"{next.Command}\". Update the Unity package and the MCP server together.");
                    var result = command(next.Params);
                    if (!(result is Pending pending)) return (JToken)result;
                    next.Pending = pending;
                    return null;
                });
                if (!done) Waiting.Add(next);
            }
        }

        /// <summary>Returns false if the job has no result yet.</summary>
        private static bool Run(Job job, Func<JToken> work)
        {
            try
            {
                var result = work();
                if (result == null) return false;
                job.Finish(new JObject { ["ok"] = true, ["result"] = result });
            }
            catch (CommandException e)
            {
                job.Finish(Error(e.Message));
            }
            catch (Exception e)
            {
                job.Finish(Error($"{e.GetType().Name}: {e.Message}"));
            }
            return true;
        }
    }
}
