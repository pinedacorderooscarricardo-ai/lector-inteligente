using System.Text;
using System.Text.RegularExpressions;

namespace Lector.Core.CodeAnalysis;

/// <summary>
/// Detecta el lenguaje probable a partir de evidencias acumuladas: extensión, shebang,
/// palabras reservadas, estructuras sintácticas y patrones característicos. Devuelve
/// siempre una confianza y un segundo candidato cuando la decisión es ambigua; ante
/// la ausencia de evidencias devuelve <c>text</c> (lectura como prosa).
/// </summary>
/// <remarks>
/// El análisis se limita a una muestra acotada del contenido, usa expresiones
/// precompiladas y no realiza E/S ni llamadas de red, por lo que puede ejecutarse
/// sin bloquear la interfaz incluso con documentos extensos.
/// </remarks>
public static partial class LanguageDetector
{
    private const int SampleLimit = 32_768;
    private const double MinimumScore = 0.12;
    private const double AmbiguityWindow = 0.12;
    private const double AmbiguousCap = 0.78;

    private static readonly Dictionary<string, (string Id, double Weight)> ExtensionMap = new(StringComparer.OrdinalIgnoreCase)
    {
        [".py"] = ("python", 0.90), [".pyw"] = ("python", 0.90),
        [".cs"] = ("csharp", 0.90),
        [".js"] = ("javascript", 0.85), [".mjs"] = ("javascript", 0.85),
        [".cjs"] = ("javascript", 0.85), [".jsx"] = ("javascript", 0.70),
        [".ts"] = ("typescript", 0.85), [".tsx"] = ("typescript", 0.75),
        [".java"] = ("java", 0.90),
        [".c"] = ("c", 0.60), [".h"] = ("c", 0.40),
        [".cpp"] = ("cpp", 0.85), [".cc"] = ("cpp", 0.85), [".cxx"] = ("cpp", 0.85), [".hpp"] = ("cpp", 0.60),
        [".html"] = ("html", 0.90), [".htm"] = ("html", 0.90),
        [".css"] = ("css", 0.90),
        [".sql"] = ("sql", 0.90),
        [".php"] = ("php", 0.90),
        [".json"] = ("json", 0.90),
        [".xml"] = ("xml", 0.90),
        [".sh"] = ("bash", 0.90), [".bash"] = ("bash", 0.90), [".zsh"] = ("bash", 0.80)
    };

    private static readonly HashSet<string> PythonWords = Words("def", "class", "import", "from", "elif", "lambda",
        "pass", "yield", "self", "None", "True", "False", "async", "await", "with", "raise", "except");
    private static readonly HashSet<string> CSharpWords = Words("using", "namespace", "interface", "struct",
        "public", "private", "protected", "static", "void", "var", "string", "int", "bool", "new", "override",
        "readonly", "async", "await", "catch", "finally");
    private static readonly HashSet<string> JavaWords = Words("public", "private", "protected", "interface",
        "static", "void", "final", "package", "import", "extends", "implements", "new", "catch", "finally");
    private static readonly HashSet<string> JsWords = Words("const", "let", "var", "function", "export", "default",
        "import", "class", "async", "await", "new", "typeof", "undefined");
    private static readonly HashSet<string> TsWords = Words("interface", "type", "enum", "readonly", "implements",
        "extends", "private", "protected", "namespace", "declare", "abstract");
    private static readonly HashSet<string> CLikeWords = Words("include", "int", "char", "void", "struct", "const",
        "typedef", "sizeof", "return", "unsigned", "double", "float", "long");
    private static readonly HashSet<string> CppWords = Words("std", "cout", "cin", "vector", "template", "class",
        "namespace", "string", "iostream", "nullptr", "bool");
    private static readonly HashSet<string> SqlWords = Words("select", "from", "where", "insert", "into", "values",
        "update", "set", "delete", "create", "table", "join", "group", "order", "having", "distinct", "drop", "alter");
    private static readonly HashSet<string> CssWords = Words("color", "margin", "padding", "font", "background",
        "border", "display", "width", "height", "position", "opacity", "flex", "grid", "media");
    private static readonly HashSet<string> PhpWords = Words("echo", "function", "class", "public", "private",
        "protected", "namespace", "include", "require", "array");
    private static readonly HashSet<string> BashWords = Words("echo", "export", "grep", "chmod", "cd", "fi",
        "then", "done", "local", "source", "printf", "set");

    /// <summary>
    /// API histórica. Se mantiene por compatibilidad: los llamadores que solo necesitan
    /// un identificador siguen recibiendo <c>text</c> cuando no hay evidencias.
    /// </summary>
    /// <summary>
    /// Normaliza un identificador de lenguaje escrito por el usuario o un
    /// analizador registrado: minúsculas y alias habituales ('C#' → 'csharp',
    /// 'py' → 'python', 'js' → 'javascript', 'C++' → 'cpp'). Devuelve null
    /// para entradas vacías. Es el ÚNICO punto de normalización: motor, lexer
    /// y parser comparan siempre contra ids canónicos.
    /// </summary>
    public static string? NormalizeLanguageId(string? languageId)
    {
        if (string.IsNullOrWhiteSpace(languageId)) return null;
        var id = languageId.Trim().ToLowerInvariant();
        return id switch
        {
            "c#" or "cs" or "csharp" => "csharp",
            "py" or "python" or "python3" => "python",
            "js" or "javascript" => "javascript",
            "ts" or "typescript" => "typescript",
            "c++" or "cpp" or "cxx" or "cc" => "cpp",
            "c" => "c",
            "java" => "java",
            "html" or "htm" => "html",
            "css" => "css",
            "sql" => "sql",
            "php" => "php",
            "json" => "json",
            "xml" => "xml",
            "sh" or "bash" or "zsh" => "bash",
            "rb" or "ruby" => "ruby",
            "go" or "golang" => "go",
            "rs" or "rust" => "rust",
            "text" or "plain" or "plaintext" => "text",
            _ => id
        };
    }

    public static string Detect(string source) => DetectDetailed(source).LanguageId;

    /// <summary>Detección con nombre de archivo opcional (extensión como evidencia adicional).</summary>
    public static string Detect(string source, string? fileName) => DetectDetailed(source, fileName).LanguageId;

    /// <summary>Detección con confianza, candidato alternativo y origen de la evidencia.</summary>
    public static LanguageDetection DetectDetailed(string source, string? fileName = null)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            if (string.IsNullOrEmpty(fileName))
                return LanguageDetection.Unknown;
            var board0 = new ScoreBoard();
            AddExtension(board0, fileName);
            return Finalize(board0);
        }

        var sample = BuildSample(source);
        var board = new ScoreBoard();

        AddExtension(board, fileName);

        var firstLine = SampleFirstLine(sample);
        var shebang = ShebangPattern().MatchSafe(firstLine);
        if (shebang is { Success: true })
        {
            var interpreter = shebang.Groups["cmd"].Value;
            var id = interpreter switch
            {
                var s when s.EndsWith("python", StringComparison.OrdinalIgnoreCase) ||
                          s.EndsWith("python3", StringComparison.OrdinalIgnoreCase) => "python",
                var s when s.EndsWith("bash", StringComparison.OrdinalIgnoreCase) ||
                          s.EndsWith("sh", StringComparison.OrdinalIgnoreCase) ||
                          s.EndsWith("zsh", StringComparison.OrdinalIgnoreCase) => "bash",
                var s when s.EndsWith("node", StringComparison.OrdinalIgnoreCase) ||
                          s.EndsWith("nodejs", StringComparison.OrdinalIgnoreCase) => "javascript",
                var s when s.EndsWith("php", StringComparison.OrdinalIgnoreCase) => "php",
                _ => string.Empty
            };
            if (id.Length > 0)
                board.Add(id, 0.95, DetectionSource.Shebang);
        }

        // Datos y marcadores: evidencias fuertes y casi exclusivas.
        if (XmlDeclarationPattern().IsMatchSafe(sample)) board.Add("xml", 0.95, DetectionSource.Syntax);
        if (PhpOpenPattern().IsMatchSafe(sample)) board.Add("php", 0.95, DetectionSource.Syntax);
        if (HtmlDoctypePattern().IsMatchSafe(sample)) board.Add("html", 0.95, DetectionSource.Syntax);
        if (JsonPairPattern().IsMatchSafe(sample)) board.Add("json", 0.55, DetectionSource.Pattern);
        if (SqlStatementPattern().IsMatchSafe(sample)) board.Add("sql", 0.70, DetectionSource.Syntax);
        AddWords(board, sample, SqlWords, "sql", 0.11, 0.44);

        // Python.
        if (PythonDefPattern().IsMatchSafe(sample)) board.Add("python", 0.75, DetectionSource.Syntax);
        if (PythonImportPattern().IsMatchSafe(sample)) board.Add("python", 0.45, DetectionSource.Syntax);
        if (PythonContextPattern().IsMatchSafe(sample)) board.Add("python", 0.35, DetectionSource.Context);
        AddWords(board, sample, PythonWords, "python", 0.10, 0.40);

        // C# / Java.
        if (CSharpPattern().IsMatchSafe(sample)) board.Add("csharp", 0.75, DetectionSource.Syntax);
        if (JavaPattern().IsMatchSafe(sample)) board.Add("java", 0.75, DetectionSource.Syntax);
        AddWords(board, sample, CSharpWords, "csharp", 0.09, 0.36);
        AddWords(board, sample, JavaWords, "java", 0.09, 0.36);

        // C y C++ comparten directivas; las señales específicas rompen el empate.
        if (CommonCPattern().IsMatchSafe(sample))
        {
            board.Add("c", 0.42, DetectionSource.Syntax);
            board.Add("cpp", 0.42, DetectionSource.Syntax);
        }
        if (CppPattern().IsMatchSafe(sample)) board.Add("cpp", 0.55, DetectionSource.Context);
        if (CPattern().IsMatchSafe(sample)) board.Add("c", 0.50, DetectionSource.Context);
        AddWords(board, sample, CLikeWords, "c", 0.07, 0.28);
        AddWords(board, sample, CppWords, "cpp", 0.08, 0.32);

        // JavaScript / TypeScript.
        if (JavaScriptPattern().IsMatchSafe(sample)) board.Add("javascript", 0.65, DetectionSource.Syntax);
        if (TypeScriptPattern().IsMatchSafe(sample)) board.Add("typescript", 0.70, DetectionSource.Syntax);
        AddWords(board, sample, JsWords, "javascript", 0.09, 0.36);
        AddWords(board, sample, TsWords, "typescript", 0.11, 0.44);

        // JSON como fragmento: un arreglo completo '[1, 2, 3]' sin pares clave.
        var trimmedSample = sample.Trim();
        if (trimmedSample.StartsWith('[') && trimmedSample.EndsWith(']'))
            board.Add("json", 0.45, DetectionSource.Pattern);

        // CSS y marcado.
        if (CssRulePattern().IsMatchSafe(sample) || CssSelectorBracePattern().IsMatchSafe(sample)) board.Add("css", 0.55, DetectionSource.Pattern);
        if (CssAtPattern().IsMatchSafe(sample)) board.Add("css", 0.55, DetectionSource.Syntax);
        AddWords(board, sample, CssWords, "css", 0.07, 0.28);
        if (MarkupTagPattern().IsMatchSafe(sample)) board.Add("html", 0.50, DetectionSource.Pattern);

        // PHP y Bash sin apertura/shebang explícita.
        AddWords(board, sample, PhpWords, "php", 0.05, 0.20);
        if (BashPattern().IsMatchSafe(sample)) board.Add("bash", 0.45, DetectionSource.Pattern);
        AddWords(board, sample, BashWords, "bash", 0.06, 0.24);

        return Finalize(board);
    }

    /// <summary>Indica si un identificador corresponde a un lenguaje compatible.</summary>
    public static bool IsSupportedLanguage(string? languageId)
    {
        var normalized = NormalizeLanguageId(languageId);
        return normalized is not null &&
               (normalized.Equals("text", StringComparison.Ordinal) ||
                ExtensionMap.Values.Any(v => v.Id.Equals(normalized, StringComparison.Ordinal)) ||
                normalized is "ruby" or "go" or "rust");
    }

    /// <summary>
    /// Heurística conservadora para el modo automático: detecta estructura de código
    /// aunque no haya palabras clave suficientes para identificar el lenguaje. Evita
    /// que una frase con un signo igual o la palabra "select" se lea como código.
    /// </summary>
    public static bool LooksLikeCode(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) return false;
        var sample = source.Length <= SampleLimit ? source : source[..SampleLimit];
        var score = 0d;

        if (ShebangPattern().IsMatchSafe(SampleFirstLine(sample))) score += 3;
        if (sample.Contains("<?php", StringComparison.OrdinalIgnoreCase) ||
            sample.Contains("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) ||
            sample.Contains("#include", StringComparison.Ordinal)) score += 3;
        if (sample.Contains("def ", StringComparison.Ordinal) ||
            sample.Contains("function ", StringComparison.Ordinal) ||
            sample.Contains("=>", StringComparison.Ordinal) ||
            sample.Contains("===", StringComparison.Ordinal) ||
            sample.Contains("!==", StringComparison.Ordinal) ||
            sample.Contains("?.", StringComparison.Ordinal) ||
            sample.Contains("??", StringComparison.Ordinal)) score += 1.5;
        if (sample.Contains("&&", StringComparison.Ordinal) ||
            sample.Contains("||", StringComparison.Ordinal) ||
            sample.Contains("**", StringComparison.Ordinal) ||
            sample.Contains("->", StringComparison.Ordinal) ||
            sample.Contains("::", StringComparison.Ordinal)) score += 1;
        if (sample.Contains(';') && (sample.Contains('{') || sample.Contains('}'))) score += 1;
        else if (sample.Contains(';')) score += 0.5;
        if (AssignmentHintPattern().IsMatchSafe(sample)) score += 0.75;
        if (ControlCallPattern().IsMatchSafe(sample)) score += 1;
        if (sample.Contains("</", StringComparison.Ordinal) ||
            sample.Contains("/>", StringComparison.Ordinal)) score += 1.5;

        return score >= 2;
    }

    private static LanguageDetection Finalize(ScoreBoard board)
    {
        var (id, score, source) = board.Top();
        if (score < MinimumScore)
            return LanguageDetection.Unknown;

        // Las palabras clave por sí solas no bastan: muchas son términos corrientes en
        // prosa ("select ... from", "order", "color"). Sin una estructura que las
        // acompañe se prefiere la lectura como texto antes que una detección falsa.
        if (source == DetectionSource.Keywords && score < 0.30)
            return LanguageDetection.Unknown;

        var (runnerId, runnerScore) = board.RunnerUp(id);
        var ambiguous = runnerScore > 0 && runnerScore >= score - AmbiguityWindow;
        var confidence = ambiguous ? Math.Min(score, AmbiguousCap) : score;
        return new LanguageDetection(id, Math.Round(confidence, 3), runnerId,
            Math.Round(runnerScore, 3), source, ambiguous);
    }

    private static void AddExtension(ScoreBoard board, string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return;
        var extension = Path.GetExtension(fileName);
        if (ExtensionMap.TryGetValue(extension, out var entry))
            board.Add(entry.Id, entry.Weight, DetectionSource.Extension);
    }

    private static string BuildSample(string source)
    {
        if (source.Length <= SampleLimit)
            return source;
        // Cabecera más una muestra de la cola: permite detectar cierres y finales de
        // bloque sin recorrer documentos extensos dos veces.
        var tail = source.Length > SampleLimit + 2048 ? source[^2048..] : string.Empty;
        return source[..SampleLimit] + "\n" + tail;
    }

    private static string SampleFirstLine(string sample)
    {
        var end = sample.IndexOf('\n');
        return end < 0 ? sample : sample[..end];
    }

    private static void AddWords(ScoreBoard board, string sample, HashSet<string> words,
        string id, double perWord, double max)
    {
        var count = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < sample.Length;)
        {
            if (!IsWordStart(sample[i]))
            {
                i++;
                continue;
            }
            var start = i++;
            while (i < sample.Length && IsWordPart(sample[i])) i++;
            var word = sample[start..i];
            if (words.Contains(word) && seen.Add(word)) count++;
        }
        if (count > 0)
            board.Add(id, Math.Min(max, count * perWord), DetectionSource.Keywords);
    }

    private static bool IsWordStart(char c) => char.IsLetter(c) || c == '_';
    private static bool IsWordPart(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static HashSet<string> Words(params string[] values) =>
        new(values, StringComparer.OrdinalIgnoreCase);

    private sealed class ScoreBoard
    {
        private readonly Dictionary<string, double> _scores = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DetectionSource> _sources = new(StringComparer.OrdinalIgnoreCase);

        public void Add(string id, double weight, DetectionSource source)
        {
            if (string.IsNullOrEmpty(id) || weight <= 0) return;
            _scores[id] = Math.Min(0.99, Get(id) + weight);
            if (!_sources.ContainsKey(id) || source != DetectionSource.Keywords)
                _sources[id] = source;
        }

        public (string Id, double Score, DetectionSource Source) Top()
        {
            string best = string.Empty;
            var score = 0d;
            foreach (var (id, value) in _scores)
            {
                if (value <= score) continue;
                best = id;
                score = value;
            }
            return (best, score, _sources.TryGetValue(best, out var source) ? source : DetectionSource.None);
        }

        public (string? Id, double Score) RunnerUp(string topId)
        {
            string? best = null;
            var score = 0d;
            foreach (var (id, value) in _scores)
            {
                if (id.Equals(topId, StringComparison.OrdinalIgnoreCase) || value <= score) continue;
                best = id;
                score = value;
            }
            return (best, score);
        }

        private double Get(string id) => _scores.TryGetValue(id, out var value) ? value : 0;
    }

    [GeneratedRegex(@"\b[A-Za-z_]\w*\s*=\s*[^=]", RegexOptions.None, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex AssignmentHintPattern();

    [GeneratedRegex(@"\b(?:if|for|while|switch|catch)\s*\(", RegexOptions.None, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex ControlCallPattern();

    [GeneratedRegex(@"^#!\s*(?:/usr/bin/env\s+)?(?<cmd>[\w/-]+)", RegexOptions.IgnoreCase, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex ShebangPattern();

    [GeneratedRegex(@"<\?xml", RegexOptions.IgnoreCase, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex XmlDeclarationPattern();

    [GeneratedRegex(@"<\?php", RegexOptions.IgnoreCase, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex PhpOpenPattern();

    [GeneratedRegex(@"<!DOCTYPE\s+html", RegexOptions.IgnoreCase, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex HtmlDoctypePattern();

    [GeneratedRegex(@"""(?:[^""\\]|\\.)*""\s*:\s*(?:""(?:[^""\\]|\\.)*""|\d|true|false|null|[{[])",
        RegexOptions.IgnoreCase, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex JsonPairPattern();

    [GeneratedRegex(@"\bSELECT\s+(?:\*|(?:[A-Za-z_][\w.]*\s*,\s*)*[A-Za-z_][\w.]*)\s+FROM\s+[A-Za-z_][\w.]*|\bSELECT\s+(?:\d+|'[^'\n]*'|\*)\b|\bINSERT\s+INTO\b|\bUPDATE\s+[A-Za-z_][\w.]*\s+SET\b|\bCREATE\s+TABLE\b|\bDELETE\s+FROM\b|\bDROP\s+TABLE\b|\bGRANT\s+[\w]+\s+ON\b",
        RegexOptions.IgnoreCase, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex SqlStatementPattern();

    [GeneratedRegex(@"(?:^|\n)[ \t]*def\s+\w+\s*\(", RegexOptions.IgnoreCase, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex PythonDefPattern();

    [GeneratedRegex(@"(?:^|\n)[ \t]*(?:from\s+[\w.]+\s+import\b|import\s+[\w.]+(?:\s*,\s*[\w.]+)*(?:\s+as\s+\w+)?\s*(?:\r?\n|$))", RegexOptions.IgnoreCase, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex PythonImportPattern();

    [GeneratedRegex(@"\bself\.|\belif\b|__name__|(?:^|\n)[ \t]*print\s*\(", RegexOptions.IgnoreCase, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex PythonContextPattern();

    [GeneratedRegex(@"\bConsole\.(?:WriteLine|Write|ReadLine)\b|\busing\s+System\b|\bnamespace\s+[\w.]+\s*[;{]|\bstring\[\]\s+args\b|\b\[[A-Za-z_]\w*(?:\.\w+)*\]", RegexOptions.None, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex CSharpPattern();

    // Sin '\.add/size/equals(': esas llamadas existen en Python/JS/C# y daban
    // Java a casi cualquier fragmento con una lista.
    [GeneratedRegex(@"\bSystem\.out\.println\b|\bpublic\s+static\s+void\s+main\b|\bpackage\s+[\w.]+;|\bextends\s+\w+|\bimplements\s+\w+", RegexOptions.None, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex JavaPattern();

    [GeneratedRegex(@"#include\s*[<""]", RegexOptions.IgnoreCase, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex CommonCPattern();

    [GeneratedRegex(@"\bstd::|\bvector\s*<|\bcout\b|\bcin\b|\biostream\b|\bclass\s+\w+|\bnamespace\s+\w+|->|\bnullptr\b", RegexOptions.None, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex CppPattern();

    [GeneratedRegex(@"\b(?:printf|scanf|malloc|free|sizeof)\s*\(|\bstruct\s+\w+\s*[;{]|\bstdio\.h\b", RegexOptions.IgnoreCase, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex CPattern();

    // Sin '=>' suelto: un miembro de C# con cuerpo de expresión también lo
    // usa y quedaba detectado como JavaScript con confianza alta.
    [GeneratedRegex(@"\b(?:const|let|var)\s+\w+\s*=|\bfunction\s+\w*\s*\(|\bconsole\.(?:log|error|warn)\b|\bexport\s+(?:default|const|function|class)", RegexOptions.None, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex JavaScriptPattern();

    [GeneratedRegex(@"\binterface\s+\w+\s*[{]|\b(?:public|private|protected|readonly)\s+\w+\s*:\s*\w+|\btype\s+\w+\s*=|\bas\s+const\b|:\s*(?:string|number|boolean|void)\b", RegexOptions.None, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex TypeScriptPattern();

    [GeneratedRegex(@"(?:^|\n)[ \t]*@media\b|(?:^|\n)[ \t]*[\w-]+\s*:\s*[^;{}]+;", RegexOptions.IgnoreCase, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex CssRulePattern();

    [GeneratedRegex(@"@(?:media|import|keyframes|charset)\b", RegexOptions.IgnoreCase, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex CssAtPattern();

    /// <summary>Selector con llave sin declaraciones ('.a {}', '#id {'): fragmento CSS mínimo.</summary>
    [GeneratedRegex(@"(?:^|\n)[ \t]*[.#][\w-]+\s*\{", RegexOptions.None, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex CssSelectorBracePattern();

    [GeneratedRegex(@"</?[A-Za-z][\w-]*(?:\s[^<>]*)?/?>", RegexOptions.None, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex MarkupTagPattern();

    // Sin '\$var' suelto: las plantillas JS '${x}' y el PHP '$x' lo disparaban.
    [GeneratedRegex(@"(?:^|\n)[ \t]*(?:echo|set\s+-[eux]|grep|chmod|export)\b|\[\[|\]\]|\bfi\b|\bdone\b", RegexOptions.None, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex BashPattern();
}
