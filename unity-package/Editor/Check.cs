using System;
using System.Globalization;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace UnityMcp
{
    /// <summary>Evaluates a playtest condition such as "Player / Health / current &lt; 100" against the running game.</summary>
    internal static class Check
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public |
                                         BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        /// <summary>Returns whether the condition holds; seen describes what was found instead.</summary>
        public static bool Holds(JObject check, out string seen)
        {
            var path = (string)check["object"];
            var test = (string)check["is"];
            var o = Scenes.FindAnywhere(path);
            var typeName = (string)check["component"];
            var component = o == null || typeName == null ? null : Scenes.FindComponent(o, typeName);
            var exists = o != null && (typeName == null || component != null);
            seen = exists ? "it exists" : o == null ? $"{path} does not exist" : $"{path} has no {typeName}";
            switch (test)
            {
                case "exists": return exists;
                case "missing": return !exists;
                case "active":
                case "inactive":
                    if (o == null) return false;
                    seen = o.activeInHierarchy ? "it is active" : "it is inactive";
                    return o.activeInHierarchy == (test == "active");
            }
            if (!exists) return false;

            var member = (string)check["member"] ?? throw new CommandException($"\"{test}\" needs a member to compare.");
            var expected = check["value"] ?? throw new CommandException($"\"{test}\" needs a value.");
            var actual = Read(component != null ? component : (object)o, member);
            seen = $"{member} is {Text(actual)}";
            return Compare(actual, test, expected, (double?)check["tolerance"] ?? 0.0001);
        }

        public static string Describe(JObject c) =>
            string.Join(" ", new[] { c["object"], c["component"], c["member"], c["is"], c["value"] }.NotNull());

        private static System.Collections.Generic.IEnumerable<string> NotNull(this JToken[] tokens)
        {
            foreach (var t in tokens)
                if (t != null) yield return Text(t);
        }

        private static object Read(object target, string path)
        {
            foreach (var name in path.Split('.'))
            {
                if (target == null) throw new CommandException($"\"{path}\" is null before \"{name}\".");
                target = ReadMember(target, name);
            }
            return target;
        }

        private static object ReadMember(object target, string name)
        {
            for (var type = target.GetType(); type != null; type = type.BaseType)
            {
                var field = type.GetField(name, Any);
                if (field != null) return field.GetValue(target);
                var property = type.GetProperty(name, Any);
                if (property == null || !property.CanRead || property.GetIndexParameters().Length > 0) continue;
                try
                {
                    return property.GetValue(target);
                }
                catch (TargetInvocationException e)
                {
                    throw new CommandException($"Reading {name} failed: {e.InnerException?.Message}");
                }
            }
            throw new CommandException($"{target.GetType().Name} has no field or property \"{name}\".");
        }

        private static bool Compare(object actual, string test, JToken expected, double tolerance)
        {
            if (test == "contains") return Text(actual).IndexOf((string)expected, StringComparison.OrdinalIgnoreCase) >= 0;

            var expectsNumber = expected.Type == JTokenType.Integer || expected.Type == JTokenType.Float;
            if (expectsNumber && actual is IConvertible && !(actual is string) && !(actual is bool))
            {
                var a = Convert.ToDouble(actual, CultureInfo.InvariantCulture);
                var b = (double)expected;
                switch (test)
                {
                    case "==": return Math.Abs(a - b) <= tolerance;
                    case "!=": return Math.Abs(a - b) > tolerance;
                    case ">": return a > b;
                    case ">=": return a >= b;
                    case "<": return a < b;
                    case "<=": return a <= b;
                }
            }
            var equal = string.Equals(Text(actual), Text(expected),
                actual is bool ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            if (test == "==") return equal;
            if (test == "!=") return !equal;
            throw new CommandException($"\"{test}\" compares numbers, but the member is {Text(actual)} and the value {Text(expected)}.");
        }

        private static string Text(object value)
        {
            if (value is JValue json) value = json.Value; // Prints numbers in the system's language otherwise.
            if (value == null || (value is UnityEngine.Object o && o == null)) return "null";
            return value is IFormattable f ? f.ToString(null, CultureInfo.InvariantCulture) : value.ToString();
        }
    }
}
