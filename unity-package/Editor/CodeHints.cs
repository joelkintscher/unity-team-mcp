using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace UnityMcp
{
    /// <summary>Tells what a compile error probably meant, because Unity's API changes from version to version.</summary>
    internal static class CodeHints
    {
        private static readonly Regex MissingMember = new Regex(@"CS(?:1061|0117): '([\w.]+)' does not contain a definition for '(\w+)'");
        private static readonly Regex MissingType = new Regex(@"CS(?:0246|0103): The (?:type or namespace name|name) '(\w+)'");

        /// <summary>Returns "" if there is nothing to say.</summary>
        public static string For(string error)
        {
            var match = MissingMember.Match(error);
            if (match.Success) return Members(match.Groups[1].Value.Split('.').Last(), match.Groups[2].Value);
            match = MissingType.Match(error);
            return match.Success ? Namespaces(match.Groups[1].Value) : "";
        }

        private static string Members(string typeName, string wanted)
        {
            const BindingFlags Public = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;
            var similar = Types(typeName).SelectMany(t => t.GetMembers(Public))
                .Where(m => !(m is MethodInfo method && method.IsSpecialName) && m.GetCustomAttribute<ObsoleteAttribute>() == null)
                .Select(m => (Text: Describe(m), Score: Distance(m.Name, wanted))).Where(m => m.Score < 1)
                .OrderBy(m => m.Score).Select(m => m.Text).Distinct().Take(5).ToArray();
            return similar.Length == 0 ? "" : $" - Hint: {typeName} has {string.Join("; ", similar)}";
        }

        private static string Namespaces(string typeName)
        {
            var found = Types(typeName).Select(t => t.Namespace).Where(n => !string.IsNullOrEmpty(n)).Distinct().Take(3).ToArray();
            return found.Length == 0 ? "" : $" - Hint: it is in {string.Join(" or ", found)}";
        }

        private static IEnumerable<Type> Types(string name) => MethodCaller.LoadedAssemblies().SelectMany(a =>
        {
            try
            {
                return a.GetTypes();
            }
            catch (ReflectionTypeLoadException)
            {
                return Type.EmptyTypes; // Built against something that is not installed.
            }
        }).Where(t => t.IsVisible && t.Name == name);

        private static string Describe(MemberInfo member) => member is MethodInfo method
            ? $"{method.Name}({MethodCaller.Signature(method)})"
            : member.Name;

        /// <summary>0 for equal names, 1 and more for names that have nothing in common.</summary>
        private static float Distance(string a, string b)
        {
            a = a.ToLowerInvariant();
            b = b.ToLowerInvariant();
            if (a.Contains(b) || b.Contains(a)) return a == b ? 0 : 0.3f;
            var row = Enumerable.Range(0, b.Length + 1).ToArray();
            for (var i = 1; i <= a.Length; i++)
            {
                var diagonal = row[0];
                row[0] = i;
                for (var j = 1; j <= b.Length; j++)
                {
                    var above = row[j];
                    row[j] = Math.Min(Math.Min(above, row[j - 1]) + 1, diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                    diagonal = above;
                }
            }
            return row[b.Length] / (0.4f * Math.Max(a.Length, b.Length));
        }
    }
}
