using System.Text.RegularExpressions;

namespace UnityMcp
{
    /// <summary>Tells from a script's source which of Unity's two input systems it reads.</summary>
    internal static class InputUsage
    {
        // Strings are matched too, so that "http://..." does not start a comment.
        private static readonly Regex CommentsAndStrings =
            new Regex(@"//[^\n]*|/\*.*?\*/|@""(?:[^""]|"""")*""|""(?:\\.|[^""\\\n])*""", RegexOptions.Singleline);
        private static readonly Regex OldApi = new Regex(
            @"(?<![\w.])(?:UnityEngine\s*\.\s*)?Input\s*\.\s*(?:Get[A-Z]\w*|mousePosition|mouseScrollDelta|anyKey(?:Down)?|inputString|touch\w*|acceleration|gyro)\b");
        private static readonly Regex NewApi = new Regex(@"\bUnityEngine\s*\.\s*InputSystem\b");

        public static void Scan(string source, out bool usesOld, out bool usesNew)
        {
            var code = CommentsAndStrings.Replace(source, " ");
            usesOld = OldApi.IsMatch(code);
            usesNew = NewApi.IsMatch(code);
        }
    }
}
