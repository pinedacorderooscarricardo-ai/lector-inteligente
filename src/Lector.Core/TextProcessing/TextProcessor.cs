using System.Text;
using System.Text.RegularExpressions;
using Lector.Core.Abstractions;
using Lector.Core.Configuration;
using Lector.Core.EmojiProcessing;
using Lector.Core.NumberProcessing;
using Lector.Core.SymbolProcessing;
using Lector.Shared.Models;

namespace Lector.Core.TextProcessing;

/// <summary>
/// Pipeline de procesamiento lingüístico. Compone emojis, números y símbolos y
/// normaliza el texto para una lectura fluida sin pausas artificiales.
/// </summary>
public sealed class TextProcessor : ITextProcessor
{
    // Regex con timeout: el texto puede venir de documentos no confiables.
    private static readonly Regex LineBreakRun = new(@"\n+", RegexOptions.None, RegexSafety.Timeout);
    private static readonly Regex WhitespaceRun = new(@"[^\S\n]+", RegexOptions.None, RegexSafety.Timeout);

    private readonly IEmojiProcessor _emojiProcessor;
    private readonly INumberProcessor _numberProcessor;
    private readonly ISymbolProcessor _symbolProcessor;

    public TextProcessor(
        IEmojiProcessor? emojiProcessor = null,
        INumberProcessor? numberProcessor = null,
        ISymbolProcessor? symbolProcessor = null)
    {
        _emojiProcessor = emojiProcessor ?? new EmojiProcessor();
        _numberProcessor = numberProcessor ?? new NumberProcessor();
        _symbolProcessor = symbolProcessor ?? new SymbolProcessor();
    }

    public ProcessedText Process(string text, TextProcessingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        options ??= TextProcessingOptions.Default;
        var notes = new List<ProcessingNote>();

        if (string.IsNullOrWhiteSpace(text))
            return new ProcessedText(string.Empty, notes);

        var working = NormalizeLineBreaks(text, options);

        if (options.CustomPronunciations.Count > 0)
            working = ApplyCustomPronunciations(working, options, notes);

        working = _emojiProcessor.Process(working, new EmojiProcessingOptions
        {
            Mode = options.EmojiMode,
            Culture = options.Culture
        });
        notes.Add(new ProcessingNote("EMOJI", "Emojis procesados."));

        working = _numberProcessor.Process(working, new NumberProcessingOptions
        {
            Mode = options.NumberMode,
            Culture = options.Culture
        });
        notes.Add(new ProcessingNote("NUMBER", "Números procesados."));

        working = _symbolProcessor.Process(working, new SymbolProcessingOptions
        {
            Mode = options.SymbolMode,
            Exceptions = options.SymbolExceptions,
            Culture = options.Culture
        });
        notes.Add(new ProcessingNote("SYMBOL", "Símbolos procesados."));

        working = CollapseWhitespace(working);
        return new ProcessedText(working, notes);
    }

    /// <summary>
    /// Convierte saltos de línea en espacios. Solo un párrafo completo (línea en
    /// blanco) genera una pausa, y nunca si ya hay puntuación de cierre.
    /// </summary>
    private static string NormalizeLineBreaks(string text, TextProcessingOptions options)
    {
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');

        if (!options.PreserveParagraphPauses)
        {
            try { return LineBreakRun.Replace(normalized, " "); }
            catch (RegexMatchTimeoutException ex)
            {
                // Fallback seguro: se conserva el texto con sus saltos originales.
                RegexSafety.Report(ex, nameof(TextProcessor));
                return normalized;
            }
        }

        var sb = new StringBuilder(normalized.Length);
        for (var i = 0; i < normalized.Length; i++)
        {
            if (normalized[i] != '\n')
            {
                sb.Append(normalized[i]);
                continue;
            }

            var run = 1;
            while (i + run < normalized.Length && normalized[i + run] == '\n')
                run++;

            i += run - 1;

            if (run >= 2)
            {
                var last = LastNonWhitespace(sb);
                if (last is not null && last is not '.' and not ',' and not ';' and not ':' and not '!' and not '?')
                    sb.Append('.');
                sb.Append(' ');
            }
            else
            {
                sb.Append(' ');
            }
        }
        return sb.ToString();
    }

    private static char? LastNonWhitespace(StringBuilder sb)
    {
        for (var i = sb.Length - 1; i >= 0; i--)
        {
            if (!char.IsWhiteSpace(sb[i]))
                return sb[i];
        }
        return null;
    }

    private static string ApplyCustomPronunciations(string text, TextProcessingOptions options,
        ICollection<ProcessingNote> notes)
    {
        var working = text;
        foreach (var (key, value) in options.CustomPronunciations)
        {
            if (string.IsNullOrWhiteSpace(key)) continue;
            var pattern = BuildWordPattern(key);
            // El valor es texto literal: como replacement string, '$' tendría
            // significado especial ($&, $1, $$) y podría incluso lanzar excepción.
            try
            {
                working = Regex.Replace(working, pattern, _ => value,
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexSafety.Timeout);
            }
            catch (RegexMatchTimeoutException ex)
            {
                // Regla descartada: se conserva el texto tal como estaba.
                RegexSafety.Report(ex, $"{nameof(TextProcessor)}:{key}");
                continue;
            }
            notes.Add(new ProcessingNote("CUSTOM", $"Pronunciación personalizada aplicada: {key}."));
        }
        return working;
    }

    private static string BuildWordPattern(string key)
    {
        var escaped = Regex.Escape(key);
        var prefix = IsWordChar(key[0]) ? @"\b" : "";
        var suffix = IsWordChar(key[^1]) ? @"\b" : "";
        return prefix + escaped + suffix;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static string CollapseWhitespace(string text)
    {
        try { return WhitespaceRun.Replace(text, " ").Trim(); }
        catch (RegexMatchTimeoutException ex)
        {
            RegexSafety.Report(ex, nameof(TextProcessor));
            return text.Trim();
        }
    }
}
