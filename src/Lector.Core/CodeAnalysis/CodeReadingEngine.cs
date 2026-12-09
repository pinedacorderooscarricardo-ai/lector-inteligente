using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Lector.Core.Abstractions;
using Lector.Core.Configuration;
using Lector.Shared.Enums;
using Lector.Shared.Models;

namespace Lector.Core.CodeAnalysis;

/// <summary>
/// Orquesta detección, análisis léxico/sintáctico y narración. Nunca ejecuta el código
/// y no depende de plataformas ni de servicios remotos. El resultado se entrega como
/// un único texto continuo al sistema de lectura.
/// </summary>
public sealed class CodeReadingEngine : ICodeReadingEngine
{
    /// <summary>Número máximo de resultados memorizados (demostrablemente útiles al repetir lectura).</summary>
    public const int CacheCapacity = 8;

    private readonly Dictionary<string, ICodeAnalyzer> _analyzers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ICodeAnalyzer _fallbackAnalyzer;
    private readonly object _cacheGate = new();
    private readonly Dictionary<string, (CodeReadingResult Result, LinkedListNode<string> Node)> _cache = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _recency = new();
    private int _hits;
    private int _misses;

    public CodeReadingEngine(ICodeAnalyzer? fallbackAnalyzer = null)
        : this(fallbackAnalyzer, null)
    {
    }

    /// <summary>Registra analizadores especializados de una vez (composición).</summary>
    public CodeReadingEngine(ICodeAnalyzer? fallbackAnalyzer, IEnumerable<ICodeAnalyzer>? analyzers)
    {
        _fallbackAnalyzer = fallbackAnalyzer ?? new GenericCodeAnalyzer();
        if (analyzers is not null)
        {
            foreach (var analyzer in analyzers)
            {
                ArgumentNullException.ThrowIfNull(analyzer);
                _analyzers[LanguageDetector.NormalizeLanguageId(analyzer.LanguageId) ?? analyzer.LanguageId] = analyzer;
            }
        }
    }

    /// <summary>Estadísticas de la caché, para medir su utilidad real.</summary>
    public (int Hits, int Misses, int Entries) CacheStatistics
    {
        get
        {
            lock (_cacheGate)
                return (_hits, _misses, _cache.Count);
        }
    }

    /// <summary>Registra un analizador especializado para un lenguaje.</summary>
    public void RegisterAnalyzer(ICodeAnalyzer analyzer)
    {
        ArgumentNullException.ThrowIfNull(analyzer);
        lock (_cacheGate)
        {
            _analyzers[LanguageDetector.NormalizeLanguageId(analyzer.LanguageId) ?? analyzer.LanguageId] = analyzer;
            // Un analizador nuevo cambia el resultado: se invalida la caché.
            _cache.Clear();
            _recency.Clear();
        }
    }

    public string DetectLanguage(string source) => LanguageDetector.Detect(source);

    public LanguageDetection DetectLanguageDetailed(string source, string? fileName = null) =>
        LanguageDetector.DetectDetailed(source, fileName);

    public CodeReadingResult Read(string source, CodeReadingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        options ??= new CodeReadingOptions();

        var key = CacheKey(source, options);
        lock (_cacheGate)
        {
            if (_cache.TryGetValue(key, out var hit))
            {
                _hits++;
                _recency.Remove(hit.Node);
                _recency.AddLast(hit.Node);
                return hit.Result;
            }
        }

        var result = ReadUncached(source, options);

        lock (_cacheGate)
        {
            _misses++;
            if (_cache.TryGetValue(key, out var existing))
            {
                _cache[key] = (result, existing.Node);
                _recency.Remove(existing.Node);
                _recency.AddLast(existing.Node);
            }
            else
            {
                var node = _recency.AddLast(key);
                _cache[key] = (result, node);
            }
            while (_cache.Count > CacheCapacity)
            {
                var oldest = _recency.First!;
                _cache.Remove(oldest.Value);
                _recency.RemoveFirst();
            }
        }
        return result;
    }

    /// <summary>
    /// Analysis grande fuera del hilo de llamada. Las lecturas cortas siguen siendo
    /// sincrónicas para no añadir una transición de tarea innecesaria.
    /// </summary>
    public async Task<CodeReadingResult> ReadAsync(string source, CodeReadingOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Length < 16_000)
            return Read(source, options);
        return await Task.Run(() => Read(source, options), ct).ConfigureAwait(false);
    }

    private CodeReadingResult ReadUncached(string source, CodeReadingOptions options)
    {
        var spanish = options.Culture == ProcessingCulture.Spanish;
        var forcedLanguage = LanguageDetector.NormalizeLanguageId(options.Language);
        var detection = LanguageDetector.DetectDetailed(source, options.FileName);
        var language = forcedLanguage ?? detection.LanguageId;
        if (forcedLanguage is not null)
        {
            // La detección devuelta describe la decisión real (forzada), no la
            // automática: sin esto, 'DetectedLanguage' y 'Detection' discrepan.
            detection = detection with
            {
                LanguageId = language,
                Confidence = 1.0,
                RunnerUpLanguageId = null,
                RunnerUpConfidence = 0,
                Source = DetectionSource.Forced,
                IsAmbiguous = false
            };
        }

        // RegisterAnalyzer escribe bajo _cacheGate: la lectura debe usar el mismo
        // candado para no leer un Dictionary mientras se está mutando.
        ICodeAnalyzer analyzer;
        lock (_cacheGate)
        {
            // 1) Especialista exacto por idioma; 2) primer registrado que acepta
            // la fuente (CanAnalyze); 3) genérico. Antes CanAnalyze no se
            // consultaba nunca y un especialista solo era alcanzable por id.
            analyzer = _analyzers.TryGetValue(language, out var specialized)
                ? specialized
                : _analyzers.Values.FirstOrDefault(a => SafeCanAnalyze(a, source)) ?? _fallbackAnalyzer;
        }

        // Se evita detectar dos veces el mismo lenguaje dentro del analizador. El
        // registro inmutable garantiza que las opciones del llamador no cambian.
        var analysisOptions = options with { Language = language };
        var notes = new List<ProcessingNote>();
        IReadOnlyList<CodeStatement> statements;
        try
        {
            statements = analyzer.Analyze(source, analysisOptions);
        }
        catch (Exception) when (!ReferenceEquals(analyzer, _fallbackAnalyzer))
        {
            // Un analizador especializado que falla nunca bloquea la lectura:
            // se degrada al genérico y se deja constancia.
            notes.Add(new ProcessingNote("CODE_ANALYZER_FAILED",
                spanish
                    ? "El analizador especializado falló; se usó el análisis genérico."
                    : "The specialized analyzer failed; the generic analysis was used.", -1));
            statements = _fallbackAnalyzer.Analyze(source, analysisOptions);
        }

        // En modo técnico las Statements devueltas deben reflejar lo que se
        // oye: se regenera su texto con la lectura técnica aplicada.
        if (options.Mode == CodeReadingMode.TechnicalFallback)
        {
            statements = statements
                .Select(s => s with { Natural = SelectNarration(s, options, language) })
                .ToArray();
        }

        var fallbackCount = statements.Count(s => s.WasFallback);
        if (fallbackCount > 0)
            notes.Add(new ProcessingNote("CODE_FALLBACK",
                spanish
                    ? $"{fallbackCount} instrucción(es) se leyeron en modo técnico por no poder interpretarse."
                    : $"{fallbackCount} statement(s) were read technically because they could not be interpreted.", -1));

        var nestedCount = statements.Count(s => s.Depth > 0);
        if (nestedCount > 0)
            notes.Add(new ProcessingNote("CODE_NESTED",
                spanish
                    ? $"{nestedCount} instrucción(es) pertenecen a bloques anidados."
                    : $"{nestedCount} statement(s) belong to nested blocks.", -1));

        // Sin notas de detección automática cuando el idioma viene forzado:
        // la detección descrita ya es la forzada (ver arriba).
        if (forcedLanguage is null)
        {
            if (!detection.IsKnown)
                notes.Add(new ProcessingNote("CODE_UNKNOWN",
                    spanish
                        ? "No se reconoció el lenguaje; se conserva el contenido original."
                        : "The language was not recognized; the original content is preserved.", -1));
            else if (detection.IsAmbiguous)
                notes.Add(new ProcessingNote("CODE_AMBIGUOUS",
                    spanish
                        ? $"Detección ambigua entre {detection.LanguageId} y {detection.RunnerUpLanguageId}."
                        : $"Ambiguous detection between {detection.LanguageId} and {detection.RunnerUpLanguageId}.", -1));
        }

        var spoken = new List<string>(statements.Count);
        var lastDepth = 0;
        foreach (var statement in statements)
        {
            var text = NarrateStatement(statement, options, language, statement.Depth > lastDepth);
            if (string.IsNullOrWhiteSpace(text)) continue;
            text = Regex.Replace(text, @"\s+", " ").Trim();
            if (text.Length == 0) continue;
            // La profundidad solo avanza con instrucciones realmente emitidas:
            // una vacía (p. ej. comentario desactivado) no debe comerse el
            // aviso de anidamiento de la siguiente.
            lastDepth = statement.Depth;
            spoken.Add(text.EndsWith('.') || text.EndsWith('!') || text.EndsWith('?') ? text : text + ".");
        }

        return new CodeReadingResult(string.Join(" ", spoken), language, statements, notes, detection);
    }

    private static bool SafeCanAnalyze(ICodeAnalyzer analyzer, string source)
    {
        try { return analyzer.CanAnalyze(source); }
        catch { return false; }
    }

    private static string NarrateStatement(CodeStatement statement, CodeReadingOptions options,
        string language, bool announceNesting)
    {
        var text = SelectNarration(statement, options, language);
        if (announceNesting && options.Mode == CodeReadingMode.Explanation && statement.Depth > 0)
        {
            var prefix = options.Culture == ProcessingCulture.Spanish
                ? $"(Bloque anidado nivel {statement.Depth}) "
                : $"(Nested block level {statement.Depth}) ";
            return prefix + text;
        }
        return text;
    }

    private static string SelectNarration(CodeStatement statement, CodeReadingOptions options, string language)
    {
        if (options.Mode == CodeReadingMode.Natural)
            return statement.Natural;
        if (options.Mode == CodeReadingMode.Explanation)
            return statement.Explanation;

        if (!options.ReadComments && statement.Kind == "comment")
            return string.Empty;

        // Un comentario aislado se lee con su texto: retokenizarlo producía un
        // único token de comentario, que NarrateTokens ignora, y desaparecía.
        if (statement.Kind == "comment")
            return statement.Natural;

        // Modo técnico: contenido original, símbolos precisos y sin explicaciones inventadas.
        var tokens = SourceLexer.Tokenize(statement.Original.TrimEnd(';'), language);
        var text = ExpressionNarrator.NarrateTokens(tokens, options.Culture,
            NarrationPolicy.FromOptions(options) with
            {
                SymbolMode = SymbolMode.Verbatim,
                IdentifierStyle = IdentifierPronunciation.Verbatim
            });
        if (options.ReadComments && !string.IsNullOrWhiteSpace(statement.CommentTail))
            text += $" {statement.CommentTail}";
        return text;
    }

    private static string CacheKey(string source, CodeReadingOptions options)
    {
        var signature = new StringBuilder(source.Length + 128)
            .Append((int)options.Mode).Append('|')
            .Append((int)options.Culture).Append('|')
            .Append(options.Language).Append('|')
            .Append(options.FileName).Append('|')
            .Append(options.ReadComments).Append('|')
            .Append(options.ReadStrings).Append('|')
            .Append((int)options.IdentifierStyle).Append('|')
            .Append((int)options.SymbolMode).Append('|');
        foreach (var symbol in options.SymbolExceptions.OrderBy(s => s, StringComparer.Ordinal))
            signature.Append(symbol).Append(',');
        signature.Append('|').Append(source);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(signature.ToString())));
    }
}
