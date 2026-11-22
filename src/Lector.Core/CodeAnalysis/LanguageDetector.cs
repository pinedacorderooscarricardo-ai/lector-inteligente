using System.Text.RegularExpressions;

namespace Lector.Core.CodeAnalysis;

/// <summary>Detecta el lenguaje probable de un fragmento mediante heurísticas sintácticas.</summary>
public static partial class LanguageDetector
{
    public static string Detect(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) return "text";
        var s = source.TrimStart();

        if (Regex.IsMatch(s, @"^<\?xml", RegexOptions.IgnoreCase)) return "xml";
        if (Regex.IsMatch(s, @"^<!DOCTYPE\s+html", RegexOptions.IgnoreCase)) return "html";
        if (Regex.IsMatch(s, @"^\s*<\?php", RegexOptions.IgnoreCase)) return "php";
        if (Regex.IsMatch(s, @"^(?:\{|\[)", RegexOptions.None) && Regex.IsMatch(s, @"""\s*:"))
            return "json";

        if (Regex.IsMatch(s, @"\bSELECT\b[\s\S]*\bFROM\b|\bINSERT\s+INTO\b|\bCREATE\s+TABLE\b|\bUPDATE\b[\s\S]*\bSET\b",
                RegexOptions.IgnoreCase))
            return "sql";

        if (Regex.IsMatch(s, @"(?:^|\n)\s*(?:def\s+\w+|from\s+[\w.]+\s+import|import\s+\w+|elif\s|self\.)",
                RegexOptions.Multiline)) return "python";

        if (Regex.IsMatch(s, @"\bpublic\s+class\b|\bSystem\.out\.println\b|\bstatic\s+void\s+main\b"))
            return "java";

        if (Regex.IsMatch(s, @"#include\s*[<""]|\bstd::|\bcout\s*<<"))
            return Regex.IsMatch(s, @"\bclass\b|\bvector<|->") ? "cpp" : "c";

        if (Regex.IsMatch(s, @"\bConsole\.WriteLine\b|\bnamespace\s+\w|\busing\s+System\b"))
            return "csharp";

        if (Regex.IsMatch(s, @"^\s*@media\b|[\w\-]+\s*\{[^}]*[\w\-]+\s*:", RegexOptions.Multiline))
            return "css";

        if (Regex.IsMatch(s, @"<[a-zA-Z][\w\-]*(?:\s|>)|</[a-zA-Z]"))
            return "html";

        if (Regex.IsMatch(s, @"\binterface\s+\w|\b(?:const|let|var)\s+\w|=>|\bfunction\s+\w|\bexport\s+(?:default|class|function)"))
            return Regex.IsMatch(s, @"\binterface\s+\w|\b(?:private|public)\s+\w+\s*:\s*\w") ? "typescript" : "javascript";

        return "text";
    }
}
