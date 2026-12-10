namespace Lector.Core.CodeAnalysis;

/// <summary>Vocabulario y constantes compartidos por el analizador estructural.</summary>
internal static class CodeVocabulary
{
    /// <summary>Prefijos de cadena reconocidos por el lexer y los narradores.</summary>
    internal const string StringPrefixCharacters = "rRbBuUfF$@";

    internal static readonly HashSet<string> ControlWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "if", "else", "elif", "for", "foreach", "while", "do", "switch", "case", "default", "try",
        "catch", "except", "finally", "return", "yield", "throw", "raise", "with", "break",
        "continue", "pass"
    };

    internal static readonly HashSet<string> ModifierWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "public", "private", "protected", "static", "virtual", "override", "async", "final",
        "const", "extern", "readonly", "abstract", "sealed", "declare", "export", "default",
        "inline", "let", "var", "volatile", "synchronized", "native", "transient", "strictfp",
        "register"
    };

    /// <summary>Palabras que nunca son el nombre de una función declarada.</summary>
    internal static readonly HashSet<string> NonFunctionPrefixWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "await", "new", "throw", "return", "case", "else", "do", "try", "catch", "finally",
        "switch", "using", "import", "include", "sizeof", "typeof", "nameof", "foreach"
    };

    internal static readonly HashSet<string> ImportWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "using", "import", "from", "include", "require", "package"
    };

    internal static readonly HashSet<string> SqlStarters = new(StringComparer.OrdinalIgnoreCase)
    {
        "select", "insert", "update", "delete", "create", "alter", "drop"
    };

    internal static readonly HashSet<string> AssignmentOperators = new(StringComparer.Ordinal)
    {
        "=", "+=", "-=", "*=", "/=", "%=", "??=", "&=", "|=", "^=",
        "<<=", ">>=", ">>>=", "**=", "&&=", "||="
    };

    internal static readonly HashSet<string> BlockKinds = new(StringComparer.Ordinal)
    {
        "if", "elseif", "else", "for", "foreach", "while", "do", "switch", "case", "def",
        "function", "class", "try", "catch", "finally", "with", "property"
    };
}
