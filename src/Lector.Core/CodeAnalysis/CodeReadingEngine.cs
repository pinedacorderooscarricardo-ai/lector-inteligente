using Lector.Core.Abstractions;
using Lector.Core.Configuration;
using Lector.Shared.Enums;
using Lector.Shared.Models;

namespace Lector.Core.CodeAnalysis;

/// <summary>
/// Motor de lectura de código. Detecta el lenguaje, interpreta las instrucciones con
/// el analizador registrado y genera una narración coherente en los modos natural y
/// explicación. Nunca ejecuta el código fuente.
/// </summary>
public sealed class CodeReadingEngine : ICodeReadingEngine
{
    private readonly Dictionary<string, ICodeAnalyzer> _analyzers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ICodeAnalyzer _fallbackAnalyzer;

    public CodeReadingEngine(ICodeAnalyzer? fallbackAnalyzer = null)
    {
        _fallbackAnalyzer = fallbackAnalyzer ?? new GenericCodeAnalyzer();
    }

    /// <summary>Registra un analizador especializado para un lenguaje.</summary>
    public void RegisterAnalyzer(ICodeAnalyzer analyzer)
    {
        ArgumentNullException.ThrowIfNull(analyzer);
        _analyzers[analyzer.LanguageId] = analyzer;
    }

    public string DetectLanguage(string source) => LanguageDetector.Detect(source);

    public CodeReadingResult Read(string source, CodeReadingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        options ??= new CodeReadingOptions();

        var language = options.Language ?? DetectLanguage(source);
        var analyzer = _analyzers.TryGetValue(language, out var specialized) ? specialized : _fallbackAnalyzer;
        var statements = analyzer.Analyze(source, options);

        var notes = new List<ProcessingNote>();
        var fallbackCount = statements.Count(s => s.WasFallback);
        if (fallbackCount > 0)
            notes.Add(new ProcessingNote("CODE_FALLBACK",
                $"{fallbackCount} instrucción(es) se leyeron en modo técnico por no poder interpretarse.", -1));

        var nestedCount = statements.Count(s => s.Depth > 0);
        if (nestedCount > 0)
            notes.Add(new ProcessingNote("CODE_NESTED",
                $"{nestedCount} instrucción(es) pertenecen a bloques anidados.", -1));

        var spoken = statements.Select(s => NarrateStatement(s, options))
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .Select(text => text.EndsWith('.') || text.EndsWith('!') || text.EndsWith('?') ? text : text + ".")
            .ToArray();

        var narration = string.Join(" ", spoken);
        return new CodeReadingResult(narration, language, statements, notes);
    }

    private static string NarrateStatement(CodeStatement statement, CodeReadingOptions options)
    {
        var text = SelectNarration(statement, options.Mode, options.Culture);
        if (options.Mode == CodeReadingMode.Explanation && statement.Depth > 0)
        {
            var prefix = options.Culture == ProcessingCulture.Spanish
                ? $"(Bloque anidado nivel {statement.Depth}) "
                : $"(Nested block level {statement.Depth}) ";
            return prefix + text;
        }
        return text;
    }

    private static string SelectNarration(CodeStatement statement, CodeReadingMode mode, ProcessingCulture culture)
    {
        if (mode == CodeReadingMode.Natural)
            return statement.Natural;
        if (mode == CodeReadingMode.Explanation)
            return statement.Explanation;

        // Modo técnico: se lee el contenido original sin inventar una explicación.
        return ExpressionNarrator.Narrate(statement.Original.TrimEnd(';', '{', '}'), culture);
    }
}
