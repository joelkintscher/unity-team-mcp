using System;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor.Compilation;

namespace UnityMcp
{
    /// <summary>Runs static methods of the project's own scripts, so that agents can write the editor tools they lack.</summary>
    internal static class MethodCaller
    {
        public static JToken Call(JObject p)
        {
            EditorCommands.RequireEditMode();
            var name = (string)p["method"] ?? "";
            var args = (JArray)p["args"] ?? new JArray();
            var dot = name.LastIndexOf('.');
            if (dot <= 0) throw new CommandException("Pass the method as Namespace.Type.Method.");
            var typeName = name.Substring(0, dot);
            var methodName = name.Substring(dot + 1);

            // Only what is compiled from this project, not Unity or .NET.
            var own = CompilationPipeline.GetAssemblies()
                .Where(a => a.sourceFiles.Any(f => f.StartsWith("Assets/"))).Select(a => a.name).ToArray();
            var types = LoadedAssemblies().Where(a => own.Contains(a.GetName().Name))
                .Select(a => a.GetType(typeName)).Where(t => t != null).ToArray();
            if (types.Length == 0)
                throw new CommandException($"There is no type \"{typeName}\" in the project's scripts. Is it compiled? See unity_compile.");
            var methods = types[0].GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(m => m.Name == methodName && !m.IsGenericMethod).ToArray();
            if (methods.Length == 0) throw new CommandException($"{typeName} has no static method \"{methodName}\".");
            var method = methods.FirstOrDefault(m => Accepts(m, args.Count)) ??
                         throw new CommandException($"{methodName} takes ({Signature(methods[0])}), not {args.Count} argument(s).");

            var parameters = method.GetParameters();
            var values = parameters.Select((parameter, i) =>
            {
                if (i >= args.Count) return parameter.DefaultValue;
                try
                {
                    return Values.Convert(args[i], parameter.ParameterType);
                }
                catch (Exception e) when (Values.IsMismatch(e))
                {
                    throw new CommandException($"{args[i]} does not fit {parameter.ParameterType.Name} {parameter.Name}.");
                }
            }).ToArray();

            return Invoke(name, () => method.Invoke(null, values));
        }

        /// <summary>Runs something by reflection and reports its result and what it logged.</summary>
        public static JObject Invoke(string name, Func<object> run)
        {
            var start = ConsoleLog.LastSeq;
            object result;
            try
            {
                result = run();
            }
            catch (TargetInvocationException e)
            {
                var inner = e.InnerException ?? e;
                // Without the lines of this very call.
                var stack = (inner.StackTrace ?? "").Split('\n').Where(l => !l.Contains("System.Reflection.RuntimeMethodInfo"));
                throw new CommandException($"{name} threw {inner.GetType().Name}: {inner.Message}\n{string.Join("\n", stack).Trim()}");
            }
            return new JObject
            {
                ["returned"] = Json(result),
                ["log"] = ConsoleLog.ToJson(ConsoleLog.Since(start, 0).Take(50)),
            };
        }

        public static System.Collections.Generic.IEnumerable<System.Reflection.Assembly> LoadedAssemblies() =>
#if UNITY_6000_5_OR_NEWER
            UnityEngine.Assemblies.CurrentAssemblies.GetLoadedAssemblies();
#else
            AppDomain.CurrentDomain.GetAssemblies();
#endif

        private static bool Accepts(MethodInfo method, int count)
        {
            var parameters = method.GetParameters();
            return count <= parameters.Length && parameters.Skip(count).All(p => p.IsOptional);
        }

        private static string Signature(MethodInfo method) =>
            string.Join(", ", method.GetParameters().Select(p => $"{p.ParameterType.Name} {p.Name}"));

        private static JToken Json(object value)
        {
            if (value == null) return JValue.CreateNull();
            // Unity objects cannot be serialized as a whole.
            if (value is UnityEngine.Object o) return o == null ? "null" : $"{o.name} ({o.GetType().Name})";
            if (value.GetType().Namespace?.StartsWith("Unity") ?? false) return value.ToString();
            try
            {
                return JToken.FromObject(value);
            }
            catch (JsonException)
            {
                return value.ToString();
            }
        }
    }
}
