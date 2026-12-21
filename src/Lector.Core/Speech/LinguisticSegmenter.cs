using System.Text.RegularExpressions;
using Lector.Core.Abstractions;

namespace Lector.Core.Speech;

/// <summary>
/// Segmenta texto respetando (en orden) párrafos, oraciones, cláusulas y palabras.
/// Solo divide una palabra si su longitud supera el límite del motor de TTS.
/// </summary>
/// <remarks>
/// Internamente no se copian subcadenas por nivel: cada tramo (párrafo, oración,
/// cláusula, palabra) es un rango sobre el texto original y los patrones se
/// enumeran sobre <see cref="ReadOnlySpan{T}"/>. Solo los fragmentos finales se
/// materializan como cadenas, una por fragmento entregado al motor.
/// </remarks>
public sealed partial class LinguisticSegmenter : ITextSegmenter
{
    public IReadOnlyList<TextSegment> Segment(string text, int maxLength)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (string.IsNullOrWhiteSpace(text))
            return Array.Empty<TextSegment>();

        maxLength = Math.Clamp(maxLength, 40, int.MaxValue);

        var chunks = SplitByLevel(text, maxLength);
        var pieces = Pack(text, chunks, maxLength);
        return BuildSegments(text, pieces);
    }

    // Abreviaturas tras las que un punto NO cierra la oración. Sin esto, "Dr.
    // García" se trataba como dos oraciones y el empaquetado podía cortar ahí,
    // reiniciando la prosodia del TTS a mitad de frase.
    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        // Español
        "dr", "dra", "sr", "sra", "srta", "ud", "uds", "vd", "vds", "etc", "ej",
        "av", "tel", "art", "cap", "fig", "prof", "lic", "ing", "gral", "dpto",
        "aprox", "núm", "num", "pág", "pags", "págs", "máx", "max", "mín", "min",
        "vs", "p", "s", "n", "a", // "p. ej.", "s. a.", "n.º", "a. C."
        // Inglés
        "mr", "mrs", "ms", "st", "vol", "inc", "ltd", "co", "jr",
        // Unidades habituales
        "kg", "km", "cm", "mm", "ml", "mg"
    };

    // Búsqueda sin asignar la subcadena de la palabra (comparador ordinal ignorando mayúsculas).
    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> AbbreviationLookup =
        Abbreviations.GetAlternateLookup<ReadOnlySpan<char>>();

    private static List<Chunk> SplitByLevel(string text, int maxLength)
    {
        var result = new List<Chunk>();
        foreach (var paragraph in SplitByPattern(text, 0, text.Length, ParagraphPattern(), level: 0))
        {
            foreach (var sentence in SplitByPattern(text, paragraph.Start, paragraph.Length,
                         SentencePattern(), level: 1,
                         acceptBoundary: (source, index) => !IsAbbreviationBefore(source, index)))
            {
                foreach (var clause in SplitByPattern(text, sentence.Start, sentence.Length,
                             ClausePattern(), level: 2))
                {
                    SplitWords(text, clause, maxLength, result);
                }
            }
        }
        return result;
    }

    private static void SplitWords(string text, Chunk chunk, int maxLength, List<Chunk> words)
    {
        var start = 0;
        for (var i = 0; i <= chunk.Length; i++)
        {
            if (i < chunk.Length && !char.IsWhiteSpace(text[chunk.Start + i]))
                continue;

            if (i > start)
            {
                var wordStart = chunk.Start + start;
                var wordLength = i - start;
                var j = 0;
                while (j < wordLength)
                {
                    // El límite duro del motor de TTS es el propio maxLength: una
                    // palabra mayor se parte, pero sus trozos se vuelven a unir sin
                    // espacio (Glue) para no introducir una pausa artificial.
                    var length = Math.Min(maxLength, wordLength - j);
                    // Nunca partir un par surrogado (un carácter fuera del BMP
                    // ocuparía dos unidades y el corte dejaría mitades inválidas).
                    if (j + length < wordLength && length > 1 &&
                        char.IsHighSurrogate(text[wordStart + j + length - 1]) &&
                        char.IsLowSurrogate(text[wordStart + j + length]))
                        length--;
                    var level = j == 0 && j + length == wordLength ? 3 : 4;
                    words.Add(new Chunk(wordStart + j, length, level, j > 0));
                    j += length;
                }
            }
            start = i + 1;
        }
    }

    /// <summary>
    /// Divide el rango [<paramref name="start"/>, <paramref name="start"/>+<paramref name="length"/>)
    /// del texto con <paramref name="pattern"/>. Los límites rechazados (p. ej. tras
    /// una abreviatura) se ignoran: el tramo sigue acumulándose en el mismo chunk sin
    /// perder el espacio.
    /// </summary>
    private static List<Chunk> SplitByPattern(string text, int start, int length, Regex pattern, int level,
        Func<string, int, bool>? acceptBoundary = null)
    {
        var result = new List<Chunk>();
        var chunkStart = start;
        var end = start + length;
        try
        {
            foreach (var match in pattern.EnumerateMatches(text.AsSpan(start, length)))
            {
                var matchIndex = start + match.Index;
                if (acceptBoundary is not null && !acceptBoundary(text, matchIndex))
                    continue;
                if (matchIndex > chunkStart)
                    result.Add(new Chunk(chunkStart, matchIndex - chunkStart, level));
                chunkStart = matchIndex + match.Length;
            }
        }
        catch (RegexMatchTimeoutException ex)
        {
            // Sin límites fiables se conserva el texto entero como un único chunk:
            // nunca se pierde contenido por una entrada adversaria.
            RegexSafety.Report(ex, nameof(LinguisticSegmenter));
            return new List<Chunk> { new(start, length, level) };
        }
        if (chunkStart < end)
            result.Add(new Chunk(chunkStart, end - chunkStart, level));
        return result.Count == 0 ? new List<Chunk> { new(start, length, level) } : result;
    }

    /// <summary>
    /// Indica si el punto que precede al espacio en <paramref name="index"/> pertenece
    /// a una abreviatura ("Dr.", "p. ej.", "EE. UU.") y por tanto no cierra la oración.
    /// </summary>
    private static bool IsAbbreviationBefore(string text, int index)
    {
        var dot = index - 1;
        if (dot < 0 || text[dot] != '.')
            return false;

        var start = dot;
        while (start > 0 && char.IsLetter(text[start - 1]))
            start--;
        if (start == dot)
            return false;

        var word = text.AsSpan(start, dot - start);
        // Iniciales ("J. R. Tolkien", "EE. UU.").
        if (word.Length <= 2)
        {
            var allUpper = true;
            foreach (var c in word)
            {
                if (!char.IsUpper(c)) { allUpper = false; break; }
            }
            if (allUpper) return true;
        }
        return AbbreviationLookup.Contains(word);
    }

    /// <summary>¿El chunk termina en una abreviatura con punto?</summary>
    private static bool EndsWithAbbreviation(string text, Chunk chunk) =>
        chunk.Length > 0 && IsAbbreviationBefore(text, chunk.Start + chunk.Length);

    /// <summary>
    /// Empaqueta palabras en fragmentos sin superar <paramref name="maxLength"/>.
    /// Cada fragmento es un rango [inicio, fin) sobre el texto original, así la
    /// concatenación de fragmentos reproduce el texto sin pérdidas.
    /// Cuando un fragmento no cabe entero se prefiere cortar en el último límite
    /// de oración (o, en su defecto, de cláusula) no anterior al 60 % del límite,
    /// antes que a mitad de una oración: el corte a mitad de frase reinicia la
    /// prosodia del TTS en cada fragmento y se percibe como una pausa artificial.
    /// Un salto de párrafo (separación de &gt;= 2 caracteres) sigue forzando corte.
    /// </summary>
    private static List<Piece> Pack(string text, List<Chunk> chunks, int maxLength)
    {
        var usable = chunks.Where(c => c.Length > 0).ToList();
        var pieces = new List<Piece>();
        if (usable.Count == 0)
            return pieces;

        var preferredMinimum = Math.Max(40, (int)Math.Ceiling(maxLength * 0.6));

        var start = 0;
        while (start < usable.Count)
        {
            var length = 0;
            var end = start;          // último chunk incluido en el fragmento
            var next = usable.Count;  // primer chunk del fragmento siguiente
            var lastSentenceEnd = -1; // chunk que termina una oración
            var lastSentenceLength = 0;
            var lastClauseEnd = -1;   // chunk que termina una cláusula
            var lastClauseLength = 0;

            for (var j = start; j < usable.Count; j++)
            {
                var chunk = usable[j];

                // Salto de párrafo: al menos dos caracteres separan el chunk
                // anterior del actual en el texto original.
                if (j > start)
                {
                    var previous = usable[j - 1];
                    if (chunk.Start > previous.Start + previous.Length + 1)
                    {
                        end = j - 1;
                        next = j;
                        break;
                    }
                }

                // Longitud real del fragmento tal y como se entregará al motor:
                // desde su primer carácter hasta el fin de este chunk, incluidos
                // los espacios (también los múltiples). Contar 1 por separación
                // permitía superar el límite del proveedor con texto muy espaciado.
                var rawLength = chunk.Start + chunk.Length - usable[start].Start;
                if (j > start && rawLength > maxLength)
                {
                    // No cabe: retroceder al último límite útil ya incluido
                    // (oración primero, cláusula después) si deja un fragmento
                    // suficientemente lleno; si no, cortar en la última palabra.
                    if (lastSentenceEnd >= start && lastSentenceLength >= preferredMinimum)
                    {
                        end = lastSentenceEnd;
                        next = lastSentenceEnd + 1;
                    }
                    else if (lastClauseEnd >= start && lastClauseLength >= preferredMinimum)
                    {
                        end = lastClauseEnd;
                        next = lastClauseEnd + 1;
                    }
                    else
                    {
                        end = j - 1;
                        next = j;
                    }
                    break;
                }

                length = rawLength;
                end = j;
                next = j + 1;

                var lastChar = text[chunk.Start + chunk.Length - 1];
                // Un punto de abreviatura no es fin de oración: cortar ahí
                // reiniciaría la prosodia a mitad de frase ("Dr. | García").
                if (lastChar is '!' or '?' or ';' ||
                    (lastChar == '.' && !EndsWithAbbreviation(text, chunk)))
                {
                    lastSentenceEnd = j;
                    lastSentenceLength = length;
                }
                else if (lastChar is ',' or ':')
                {
                    lastClauseEnd = j;
                    lastClauseLength = length;
                }
            }

            var last = usable[end];
            pieces.Add(new Piece(usable[start].Start, last.Start + last.Length));
            start = next;
        }

        return pieces;
    }

    private static TextSegment[] BuildSegments(string text, List<Piece> pieces)
    {
        var trimmed = new List<(int Start, int End)>(pieces.Count);
        foreach (var (start, end) in pieces)
        {
            var s = start;
            var e = end;
            while (s < e && char.IsWhiteSpace(text[s])) s++;
            while (e > s && char.IsWhiteSpace(text[e - 1])) e--;
            if (s < e) trimmed.Add((s, e));
        }

        var count = trimmed.Count;
        if (count == 0)
            return Array.Empty<TextSegment>();

        // Cada separador de párrafo (\n\s*\n) abre un párrafo nuevo. Se cuenta
        // cuántos separadores caen antes del inicio de cada fragmento y se
        // comprimen los ordinales: los párrafos vacíos (sin fragmentos) no
        // generan destino de salto ni inflan ParagraphCount.
        var separators = new List<int>();
        try
        {
            foreach (var match in ParagraphPattern().EnumerateMatches(text))
                separators.Add(match.Index);
        }
        catch (RegexMatchTimeoutException ex)
        {
            // Mismo criterio que SplitByLevel: sin límites fiables, un solo párrafo.
            RegexSafety.Report(ex, nameof(LinguisticSegmenter));
        }

        var paragraphIndices = new int[count];
        var separatorIndex = 0;
        var previousRaw = -1;
        var paragraphIndex = 0;
        for (var i = 0; i < count; i++)
        {
            var start = trimmed[i].Start;
            while (separatorIndex < separators.Count && separators[separatorIndex] < start)
                separatorIndex++;
            var raw = separatorIndex;
            if (previousRaw < 0)
                previousRaw = raw;
            else if (raw != previousRaw)
            {
                paragraphIndex++;
                previousRaw = raw;
            }
            paragraphIndices[i] = paragraphIndex;
        }

        var paragraphCount = paragraphIndex + 1;
        return trimmed.Select((p, i) => new TextSegment(
            text[p.Start..p.End],
            p.Start,
            p.End - p.Start,
            i,
            count,
            paragraphIndices[i],
            paragraphCount)).ToArray();
    }

    /// <summary>Rango [Start, Start+Length) sobre el texto original; Level 3 = palabra, 4 = trozo.</summary>
    private readonly record struct Chunk(int Start, int Length, int Level, bool Glue = false);

    private readonly record struct Piece(int Start, int End);

    [GeneratedRegex(@"\n\s*\n", RegexOptions.Compiled, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex ParagraphPattern();

    [GeneratedRegex(@"(?<=[\.\!\?\;])\s+", RegexOptions.Compiled, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex SentencePattern();

    [GeneratedRegex(@"(?<=[\,\;\:])\s+", RegexOptions.Compiled, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex ClausePattern();
}
