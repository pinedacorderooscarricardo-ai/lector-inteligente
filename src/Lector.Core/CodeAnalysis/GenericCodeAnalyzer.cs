using Lector.Core.Abstractions;
using Lector.Core.Configuration;

namespace Lector.Core.CodeAnalysis;

/// <summary>
/// Analizador léxico/estructural independiente del lenguaje. Todo el análisis es local,
/// no ejecuta el código y degrada con elegancia ante código incompleto o con errores
/// sintácticos: lo que no puede interpretar se conserva como instrucción de reserva.
/// </summary>
public sealed class GenericCodeAnalyzer : ICodeAnalyzer
{
    public string LanguageId => "generic";

    public bool CanAnalyze(string source) => true;

    public IReadOnlyList<CodeStatement> Analyze(string source, CodeReadingOptions options)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        var language = LanguageDetector.NormalizeLanguageId(options.Language)
            ?? LanguageDetector.Detect(source, options.FileName);
        var tokens = SourceLexer.Tokenize(source, language);
        var spans = SourceLexer.SplitStatements(source, tokens, language);
        var parsed = CodeStructureParser.Parse(source, spans, language, options);
        return parsed.Select(p => StatementNarrator.Narrate(p, options)).ToArray();
    }
}
