using System;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace UnityMcp
{
    /// <summary>A call by reflection. It lasts several editor updates if the method returns a Task.</summary>
    internal class Invocation
    {
        private readonly string name;
        private readonly int consoleStart = ConsoleLog.LastSeq;
        private readonly object result;
        private readonly Exception error;

        public Invocation(string name, MethodInfo method, object[] args = null)
        {
            this.name = name;
            try
            {
                result = method.Invoke(null, args);
            }
            catch (TargetInvocationException e)
            {
                error = e.InnerException ?? e;
            }
        }

        public bool IsDone => !(result is Task task) || task.IsCompleted;

        /// <summary>The returned value. Throws what the method threw.</summary>
        public JToken Returned
        {
            get
            {
                var thrown = error ?? (result as Task)?.Exception?.InnerException;
                if (thrown != null)
                {
                    throw new CommandException($"{name} threw {thrown.GetType().Name}: {thrown.Message}\n{OwnPart(thrown.StackTrace)}");
                }
                if (!(result is Task task)) return Json(result);
                if (task.IsCanceled) throw new CommandException($"{name} was cancelled.");
                var value = task.GetType().GetProperty("Result")?.GetValue(task);
                return Json(value?.GetType().Name == "VoidTaskResult" ? null : value);
            }
        }

        public JObject Report => new JObject
        {
            ["returned"] = Returned,
            ["log"] = Log(),
        };

        private JArray Log()
        {
            var log = ConsoleLog.ToJson(ConsoleLog.Since(consoleStart, 0).Take(50));
            foreach (var entry in log.Where(e => e["stack"] != null)) entry["stack"] = OwnPart((string)entry["stack"]);
            return log;
        }

        /// <summary>The stack without what called the method, and without the folder in which code was compiled.</summary>
        private static string OwnPart(string stack)
        {
            var own = (stack ?? "").Split('\n').TakeWhile(l => !l.Contains("System.Reflection.") && !l.Contains("UnityMcp.Invocation"));
            return Regex.Replace(string.Join("\n", own).Trim(), @"\b(in|at) [^\n(]*?UnityMcpCode_\w+[\\/]", "$1 ");
        }

        /// <summary>The report, now or later.</summary>
        public object Answer() => IsDone ? (object)Report : new Pending { Running = true, Poll = () => IsDone ? Report : null };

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
