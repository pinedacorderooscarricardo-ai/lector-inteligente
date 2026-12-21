using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Lector.Core.Abstractions;
using Lector.Core.Configuration;
using Lector.Shared.Enums;

namespace Lector.Core.NumberProcessing;

/// <summary>
/// Convierte números a lenguaje hablado según su contexto. preserva identificadores,
/// números de versión, hexadecimales y secuencias técnicas.
/// </summary>
public sealed partial class NumberProcessor : INumberProcessor
{
    private static readonly Regex WhitespaceRun = new(@"\s{2,}", RegexOptions.None, RegexSafety.Timeout);

    private static readonly string[] SpanishDigits =
        { "cero", "uno", "dos", "tres", "cuatro", "cinco", "seis", "siete", "ocho", "nueve" };

    private static readonly string[] EnglishDigits =
        { "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine" };

    public string Process(string text, NumberProcessingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        options ??= new NumberProcessingOptions();
        if (string.IsNullOrEmpty(text)) return string.Empty;

        // Sin ningún dígito (char.IsDigit es exactamente la categoría Nd que usa
        // \d), el patrón de tokens no puede transformar nada: solo queda el
        // colapso final de espacios. Evita el escaneo completo con la alternación
        // y la reconstrucción del documento en un StringBuilder.
        if (!ContainsDigit(text))
        {
            try { return WhitespaceRun.Replace(text, " ").Trim(); }
            catch (RegexMatchTimeoutException ex)
            {
                RegexSafety.Report(ex, nameof(NumberProcessor));
                return text.Trim();
            }
        }

        var sb = new StringBuilder(text.Length + 64);
        var copied = 0;
        try
        {
            foreach (Match match in TokenPattern().Matches(text))
            {
                // Los tramos entre coincidencias no se transforman: se copian
                // tal cual en vez de tokenizar cada carácter del documento.
                if (match.Index > copied)
                    sb.Append(text, copied, match.Index - copied);
                sb.Append(Transform(match, options));
                copied = match.Index + match.Length;
            }
        }
        catch (RegexMatchTimeoutException ex)
        {
            // Entrada adversaria: se devuelve el texto original sin interpretar.
            RegexSafety.Report(ex, nameof(NumberProcessor));
            return text;
        }
        if (copied < text.Length)
            sb.Append(text, copied, text.Length - copied);

        try
        {
            return WhitespaceRun.Replace(sb.ToString(), " ").Trim();
        }
        catch (RegexMatchTimeoutException ex)
        {
            RegexSafety.Report(ex, nameof(NumberProcessor));
            return sb.ToString().Trim();
        }
    }

    private static bool ContainsDigit(string text)
    {
        foreach (var c in text)
        {
            if (char.IsDigit(c))
                return true;
        }
        return false;
    }

    private static string Transform(Match match, NumberProcessingOptions options)
    {
        var raw = match.Value;

        if (match.Groups["hex"].Success || match.Groups["ident"].Success)
            return raw;

        if (match.Groups["version"].Success)
        {
            var versionCore = raw.TrimStart('v', 'V');
            // "1.234.567" es un número con agrupación de miles en español, no una
            // versión. Solo se reinterpreta si no lleva el prefijo "v" explícito.
            if (raw[0] is not ('v' or 'V') &&
                options.Culture == ProcessingCulture.Spanish &&
                IsGroupedNumber(versionCore, '.'))
            {
                return ReadInteger(versionCore.Replace(".", string.Empty, StringComparison.Ordinal),
                    options.Culture);
            }

            return ReadDigits(versionCore, options.Culture);
        }

        if (match.Groups["sci"].Success)
            return ReadDigits(raw, options.Culture);

        if (match.Groups["date"].Success)
            return ReadDate(raw, options.Culture);

        if (match.Groups["time"].Success)
            return ReadTime(raw, options.Culture);

        if (!match.Groups["num"].Success)
            return raw;

        if (options.Mode == NumberMode.Verbatim)
            return raw;

        var percent = raw.EndsWith('%');
        var core = percent ? raw[..^1] : raw;

        if (options.Mode == NumberMode.Digits)
            return ReadDigits(core, options.Culture) + (percent ? PercentWord(options.Culture) : "");

        var spoken = core.Contains('.') || core.Contains(',')
            ? ReadDecimal(core, options.Culture)
            : ReadInteger(core, options.Culture);

        return percent ? spoken + PercentWord(options.Culture) : spoken;
    }

    private static string PercentWord(ProcessingCulture culture) =>
        culture == ProcessingCulture.Spanish ? " por ciento" : " percent";

    private static string ReadInteger(string core, ProcessingCulture culture)
    {
        // Un entero fuera de Int64 (IDs, tarjetas, códigos largos) se deletrea dígito
        // a dígito, igual que las fechas u horas inválidas, en lugar de entregar la
        // cadena de dígitos cruda al sintetizador.
        if (!long.TryParse(core, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
            return ReadDigits(core, culture);
        return culture == ProcessingCulture.Spanish
            ? SpanishNumberConverter.Convert(value)
            : EnglishNumberConverter.Convert(value);
    }

    private static string ReadDecimal(string core, ProcessingCulture culture)
    {
        // Con ambos separadores presentes, el último es el decimal y el otro agrupa:
        // "1,000.50" y "1.000,50" se leen como mil con cincuenta.
        var comma = core.LastIndexOf(',');
        var dot = core.LastIndexOf('.');
        var decimalIndex = Math.Max(comma, dot);
        if (decimalIndex < 0)
            return ReadInteger(core, culture);

        var sign = core.Length > 0 && core[0] == '-' ? "-" : string.Empty;
        var unsigned = sign.Length == 0 ? core : core[1..];

        // Con un solo separador, la convención de la cultura decide si es agrupación
        // o separador decimal: "1,000" en inglés y "1.000" en español son mil.
        if (comma < 0 || dot < 0)
        {
            var separator = comma >= 0 ? ',' : '.';
            var grouping = culture == ProcessingCulture.Spanish ? '.' : ',';
            if (separator == grouping && IsGroupedNumber(unsigned, separator))
            {
                var digits = sign + unsigned.Replace(separator.ToString(), string.Empty,
                    StringComparison.Ordinal);
                return ReadInteger(digits, culture);
            }

            return FormatDecimal(core[..decimalIndex], core[(decimalIndex + 1)..], culture);
        }

        var groupingSeparator = decimalIndex == comma ? '.' : ',';
        var integerPart = core[..decimalIndex]
            .Replace(groupingSeparator.ToString(), string.Empty, StringComparison.Ordinal);
        return FormatDecimal(integerPart, core[(decimalIndex + 1)..], culture);
    }

    /// <summary>
    /// Comprueba que el texto usa el separador como agrupación de miles: primer
    /// grupo de 1 a 3 dígitos y los siguientes exactamente de 3. Evita confundir
    /// "3.14" (decimal) con una agrupación.
    /// </summary>
    private static bool IsGroupedNumber(string core, char separator)
    {
        var groups = core.Split(separator);
        if (groups.Length < 2 || groups[0].Length is < 1 or > 3)
            return false;

        foreach (var c in groups[0])
        {
            if (!char.IsAsciiDigit(c))
                return false;
        }

        for (var i = 1; i < groups.Length; i++)
        {
            if (groups[i].Length != 3)
                return false;
            foreach (var c in groups[i])
            {
                if (!char.IsAsciiDigit(c))
                    return false;
            }
        }

        return true;
    }

    private static string FormatDecimal(string integerPart, string fraction, ProcessingCulture culture)
    {
        var integer = ReadInteger(integerPart, culture);
        var separatorWord = culture == ProcessingCulture.Spanish ? " coma " : " point ";
        var fractionText = string.Join(" ", fraction
            .Where(char.IsDigit)
            .Select(c => DigitWord(c, culture)));
        return $"{integer}{separatorWord}{fractionText}";
    }

    private static string ReadDigits(string core, ProcessingCulture culture)
    {
        var sb = new StringBuilder();
        foreach (var c in core)
        {
            if (char.IsDigit(c))
                sb.Append(DigitWord(c, culture)).Append(' ');
            else if (c == '.')
                sb.Append(culture == ProcessingCulture.Spanish ? " punto " : " point ");
            else if (c == ',')
                sb.Append(culture == ProcessingCulture.Spanish ? " coma " : " comma ");
            else if (c == '-')
                sb.Append(culture == ProcessingCulture.Spanish ? " menos " : " minus ");
            else
                sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    private static string DigitWord(char c, ProcessingCulture culture)
    {
        // \d y char.IsDigit aceptan también dígitos Unicode ( Nd ), no solo ASCII.
        var digit = c - '0';
        var digits = culture == ProcessingCulture.Spanish ? SpanishDigits : EnglishDigits;
        return digit is >= 0 and <= 9 ? digits[digit] : c.ToString();
    }

    private static string ReadDate(string raw, ProcessingCulture culture)
    {
        var parts = raw.Split('/', '-');
        if (parts.Length != 3) return ReadDigits(raw, culture);
        if (!int.TryParse(parts[0], out var first) ||
            !int.TryParse(parts[1], out var second) ||
            !int.TryParse(parts[2], out var year)) return ReadDigits(raw, culture);

        var day = culture == ProcessingCulture.Spanish ? first : second;
        var month = culture == ProcessingCulture.Spanish ? second : first;
        var dayWord = culture == ProcessingCulture.Spanish
            ? SpanishNumberConverter.Convert(day)
            : EnglishNumberConverter.Convert(day);
        var monthWord = culture == ProcessingCulture.Spanish
            ? SpanishNumberConverter.Convert(month)
            : EnglishNumberConverter.Convert(month);
        var yearWord = ConvertYear(year < 100 ? 2000 + year : year, culture);
        return culture == ProcessingCulture.Spanish
            ? $"{dayWord} de {monthWord} de {yearWord}"
            : $"{monthWord} {dayWord} {yearWord}";
    }

    private static string ConvertYear(int year, ProcessingCulture culture) =>
        culture == ProcessingCulture.Spanish
            ? SpanishNumberConverter.Convert(year)
            : EnglishNumberConverter.Convert(year);

    private static string ReadTime(string raw, ProcessingCulture culture)
    {
        var parts = raw.Split(':');
        if (parts.Length != 2 ||
            !int.TryParse(parts[0], out var hour) ||
            !int.TryParse(parts[1], out var minute))
            return ReadDigits(raw, culture);

        if (culture == ProcessingCulture.Spanish)
        {
            if (hour == 0 && minute == 0) return "medianoche";
            if (hour == 12 && minute == 0) return "mediodía";
            var h = SpanishNumberConverter.Convert(hour);
            return minute == 0 ? $"las {h}" : $"las {h} y {SpanishNumberConverter.Convert(minute)}";
        }

        if (hour == 0 && minute == 0) return "midnight";
        if (hour == 12 && minute == 0) return "noon";
        return minute == 0
            ? $"{EnglishNumberConverter.Convert(hour)} o'clock"
            : $"{EnglishNumberConverter.Convert(hour)} {EnglishNumberConverter.Convert(minute)}";
    }

    [GeneratedRegex(
        // Solo las alternativas que pueden transformar el texto: los espacios,
        // las palabras y los caracteres sueltos se copiaban sin cambios y
        // obligaban a recorrer el documento entero coincidencia a coincidencia.
        @"(?<version>\b[vV]?\d+(?:\.\d+){2,}\b)" +
        @"|(?<sci>\b\d+(?:\.\d+)?[eE][+\-]?\d+\b)" +
        @"|(?<hex>\b0[xX][0-9A-Fa-f]+\b|\b0[bB][01]+\b)" +
        @"|(?<date>\b\d{1,2}[/\-]\d{1,2}[/\-]\d{2,4}\b)" +
        @"|(?<time>\b(?:[01]?\d|2[0-3]):[0-5]\d\b)" +
        @"|(?<ident>\b[A-Za-z_][A-Za-z0-9_]*\d[A-Za-z0-9_]*\b)" +
        // El número puede traer agrupación de miles y un separador decimal:
        // 1,000.50 / 1.000,50 deben ser un único token.
        // El grupo de miles solo cuenta si no le sigue otro dígito: así "3.14159"
        // o "0.0001" se reconocen como decimales y no como "3.141" + "59".
        @"|(?<num>\-?\d+(?:[.,]\d{3}(?!\d))*(?:[.,]\d+)?%?)",
        RegexOptions.Compiled | RegexOptions.Singleline, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex TokenPattern();
}
