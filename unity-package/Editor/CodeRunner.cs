using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace UnityMcp
{
    /// <summary>
    /// Runs C# statements in the editor without a file in the project and without a script reload. They are compiled by the
    /// compiler that comes with Unity, in a process of its own, so the editor stays usable meanwhile.
    /// </summary>
    internal static class CodeRunner
    {
        private const string ClassName = "UnityMcpCode";

        private static readonly string[] Usings =
        {
            "using System;", "using System.Collections.Generic;", "using System.IO;", "using System.Linq;",
            "using UnityEditor;", "using UnityEditor.SceneManagement;", "using UnityEngine;", "using UnityEngine.SceneManagement;",
            "using Object = UnityEngine.Object;", "using Random = UnityEngine.Random;",
        };

        // Matches "using A.B;", "using static A.B;" and "using X = A.B;", also after comments, but not "using var x = ...;".
        private static readonly Regex Using = new Regex(@"\G(?:\s+|//[^\n]*|/\*[\s\S]*?\*/)*(using\s+(?:static\s+)?[\w.]+(?:\s*=\s*[\w.<>, ]+)?\s*;)");

        private static readonly Regex Await = new Regex(@"\bawait\b");

        /// <summary>Snippets that are being compiled into a library, each into a method of its own.</summary>
        public class Compilation
        {
            private readonly string library;
            private readonly Process compiler;
            private readonly System.Threading.Tasks.Task<string> output;

            /// <summary>Errors and exceptions name the snippets like the given labels.</summary>
            public Compilation(params (string Label, string Code)[] snippets)
            {
                var name = "UnityMcpCode_" + Guid.NewGuid().ToString("N");
                var dir = Path.GetFullPath(Path.Combine("Temp", name));
                Directory.CreateDirectory(dir);
                library = Path.Combine(dir, name + ".dll");
                var files = snippets.Select((_, i) => $"{i}.cs").ToArray();
                for (var i = 0; i < files.Length; i++)
                    File.WriteAllText(Path.Combine(dir, files[i]), Wrap(i, snippets[i].Label, snippets[i].Code));
                File.WriteAllLines(Path.Combine(dir, "code.rsp"), Options(library).Concat(files));
                compiler = StartCompiler(dir);
                output = compiler.StandardOutput.ReadToEndAsync();
            }

            /// <summary>Returns the path of the library, or null while the compiler is at work.</summary>
            public string Poll()
            {
                if (!output.IsCompleted || !compiler.HasExited) return null;
                var failed = compiler.ExitCode != 0;
                compiler.Dispose();
                if (!failed) return library;
                Delete(library);
                throw new CommandException("The code does not compile, so nothing was run:\n" + Errors(output.Result));
            }
        }

        public static object Run(JObject p)
        {
            EditorCommands.RequireEditMode();
            var compilation = new Compilation(("code", (string)p["code"]));
            Invocation running = null;
            var pending = new Pending();
            pending.Poll = () =>
            {
                if (running != null) return running.IsDone ? running.Report : null;
                var library = compilation.Poll();
                if (library == null) return null;
                var method = Load(library)[0];
                Delete(library);
                EditorCommands.RequireEditMode(); // The user may have pressed Play meanwhile.

                pending.Running = true;
                var group = SceneEditor.StartUndoGroup();
                running = new Invocation("The code", method);
                // Later, the user may have changed something as well, which must not be undone.
                if (!running.IsDone) return null;
                try
                {
                    var report = running.Report;
                    Undo.CollapseUndoOperations(group);
                    return report;
                }
                catch (CommandException)
                {
                    SceneEditor.Revert(group);
                    throw;
                }
            };
            return pending;
        }

        /// <summary>The methods of the snippets, in their order.</summary>
        public static System.Reflection.MethodInfo[] Load(string library)
        {
            var symbols = Path.ChangeExtension(library, ".pdb");
#if UNITY_6000_5_OR_NEWER
            var assembly = UnityEngine.Assemblies.CurrentAssemblies.LoadFromBytes(File.ReadAllBytes(library), File.ReadAllBytes(symbols));
#else
            var assembly = System.Reflection.Assembly.Load(File.ReadAllBytes(library), File.ReadAllBytes(symbols));
#endif
            return assembly.GetTypes().Where(t => t.Name.StartsWith(ClassName) && !t.IsNested)
                .OrderBy(t => int.Parse(t.Name.Substring(ClassName.Length))).Select(t => t.GetMethod("Run")).ToArray();
        }

        public static void Delete(string library) => Directory.Delete(Path.GetDirectoryName(library), true);

        private static string Wrap(int index, string label, string code)
        {
            code = (code ?? "").Replace("\r\n", "\n");
            if (code.Trim() == "") throw new CommandException("Pass the C# statements to run as code.");
            var usings = new List<string>();
            var end = 0;
            for (var match = Using.Match(code); match.Success; match = Using.Match(code, end))
            {
                usings.Add(Regex.Replace(match.Groups[1].Value, @"\s+", " "));
                end = match.Index + match.Length;
            }
            // The agent's own alias replaces ours.
            string Alias(string line) => line.Contains("=") ? line.Substring(0, line.IndexOf('=')).Trim() : line;
            var own = usings.Select(Alias).ToArray();
            usings.AddRange(Usings.Where(u => !own.Contains(Alias(u))));
            // Lines keep their numbers.
            var body = Regex.Replace(code.Substring(0, end), @"[^\n]", "") + code.Substring(end);
            // Asynchronous methods do not allow everything, so only where needed.
            var result = Await.IsMatch(body) ? "async System.Threading.Tasks.Task<object>" : "object";
            return string.Join("\n", usings.Distinct()) +
                   $"\npublic static class {ClassName}{index}\n{{\npublic static {result} Run()\n{{\n#line 1 \"{label}\"\n" + body +
                   "\n#line hidden\nreturn null;\n}\n}\n";
        }

        private static IEnumerable<string> Options(string library)
        {
            yield return "-target:library";
            yield return "-nologo";
            yield return "-noconfig";
            yield return "-nostdlib+";
            yield return "-utf8output";
            yield return "-preferreduilang:en-US";
            yield return "-unsafe+";
            yield return "-langversion:9.0"; // As in the project's scripts.
            yield return "-warn:0";
            yield return "-debug:portable"; // Exceptions name the line.
            yield return $"-out:\"{library}\"";
            yield return "-define:" + string.Join(";", EditorUserBuildSettings.activeScriptCompilationDefines);
            // What this tool has loaded before has no path.
            foreach (var file in MethodCaller.LoadedAssemblies().Where(a => !a.IsDynamic).Select(PathOf)
                         .Where(l => !string.IsNullOrEmpty(l) && File.Exists(l)).GroupBy(Path.GetFileName).Select(g => g.First()))
                yield return $"-r:\"{file}\"";
        }

        private static string PathOf(System.Reflection.Assembly assembly) =>
#if UNITY_6000_5_OR_NEWER
            UnityEngine.AssemblyExtension.GetLoadedAssemblyPath(assembly);
#else
            assembly.Location;
#endif

        private static Process StartCompiler(string dir)
        {
            var data = EditorApplication.applicationContentsPath;
            var sdk = Path.Combine(data, "DotNetSdk", "sdk");
            var exe = Application.platform == RuntimePlatform.WindowsEditor ? "dotnet.exe" : "dotnet";
            // The first is where Unity 6.6 has it, the second is for older versions.
            var csc = Directory.Exists(sdk)
                ? Directory.GetDirectories(sdk).Select(d => Path.Combine(d, "Roslyn", "bincore", "csc.dll")).FirstOrDefault(File.Exists)
                : null;
            var dotnet = Path.Combine(data, "DotNetSdk", exe);
            if (csc == null)
            {
                csc = Path.Combine(data, "DotNetSdkRoslyn", "csc.dll");
                dotnet = Path.Combine(data, "NetCoreRuntime", exe);
            }
            if (!File.Exists(csc) || !File.Exists(dotnet))
                throw new CommandException(
                    "The compiler of this Unity version was not found. Write a static method in an Editor folder and use unity_call.");
            return Process.Start(new ProcessStartInfo(dotnet, $"\"{csc}\" @code.rsp")
            {
                WorkingDirectory = dir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8,
            });
        }

        private static string Errors(string output)
        {
            var errors = output.Split('\n').Select(l => l.Trim()).Where(l => l.Contains("error ")).Distinct()
                .Select(l => Regex.Replace(l, @"^(?:.*[\\/])?([^\\/(]+)\((\d+),\d+\): error ", "$1, line $2: ")).Take(20).ToArray();
            // Looking up types takes a moment.
            return errors.Length == 0 ? output.Trim() : string.Join("\n", errors.Select((e, i) => i < 5 ? e + CodeHints.For(e) : e));
        }
    }
}
