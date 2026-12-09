using System.Text.RegularExpressions;
using Lector.Core.Abstractions;

namespace Lector.Core.Speech;

/// <summary>
/// Segmenta texto respetando (en orden) párrafos, oraciones, cláusulas y palabras.
/// Solo divide una palabra si su longitud supera el límite del motor de TTS.
/// </summary>
public sealed partial class LinguisticSegmenter : ITextSegmenter
{
    public IReadOnlyList<TextSegment> Segment(string text, int maxLength)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (string.IsNullOrWhiteSpace(text))
            return Array.Empty<TextSegment>();

        maxLength = Math.Clamp(maxLength, 40, int.MaxValue);

        var chunks = SplitByLevel(text, maxLength);
        var pieces = Pack(chunks, maxLength);
        return BuildSegments(text, pieces);
    }

    private static List<Chunk> SplitByLevel(string text, int maxLength)
    {
        var result = new List<Chunk>();
        var paragraphs = SplitByPattern(text, ParagraphPattern(), level: 0);
        foreach (var paragraph in paragraphs)
        {
            var sentences = SplitByPattern(paragraph.Text, SentencePattern(), level: 1)
                .Select(s => s.Shift(paragraph.Start));
            foreach (var sentence in sentences)
            {
                var clauses = SplitByPattern(sentence.Text, ClausePattern(), level: 2)
                    .Select(c => c.Shift(sentence.Start));
                foreach (var clause in clauses)
                {
                    var words = SplitWords(clause, maxLength);
                    foreach (var word in words)
                        result.Add(word.Shift(clause.Start));
                }
            }
        }
        return result;
    }

    private static List<Chunk> SplitWords(Chunk chunk, int maxLength)
    {
        var words = new List<Chunk>();
        var start = 0;
        for (var i = 0; i <= chunk.Text.Length; i++)
        {
            if (i < chunk.Text.Length && !char.IsWhiteSpace(chunk.Text[i]))
                continue;

            if (i > start)
            {
                var word = chunk.Text[start..i];
                var j = 0;
                while (j < word.Length)
                {
                    // El límite duro del motor de TTS es el propio maxLength: una
                    // palabra mayor se parte, pero sus trozos se vuelven a unir sin
                    // espacio (Glue) para no introducir una pausa artificial.
                    var length = Math.Min(maxLength, word.Length - j);
                    // Nunca partir un par surrogado (un carácter fuera del BMP
                    // ocuparía dos unidades y el corte dejaría mitades inválidas).
                    if (j + length < word.Length && length > 1 &&
                        char.IsHighSurrogate(word[j + length - 1]) &&
                        char.IsLowSurrogate(word[j + length]))
                        length--;
                    var level = j == 0 && j + length == word.Length ? 3 : 4;
                    words.Add(new Chunk(word.Substring(j, length), start + j, level, j > 0));
                    j += length;
                }
            }
            start = i + 1;
        }
        return words;
    }

    private static List<Chunk> SplitByPattern(string text, Regex pattern, int level)
    {
        var result = new List<Chunk>();
        var start = 0;
        foreach (Match match in pattern.Matches(text))
        {
            if (match.Index > start)
                result.Add(new Chunk(text[start..match.Index], start, level));
            start = match.Index + match.Length;
        }
        if (start < text.Length)
            result.Add(new Chunk(text[start..], start, level));
        return result.Count == 0 ? new List<Chunk> { new(text, 0, level) } : result;
    }

    /// <summary>
    /// Empaqueta palabras en fragmentos sin superar <paramref name="maxLength"/>.
    /// Cada fragmento es un rango [inicio, fin) de chunks sobre el texto original,
    /// así la concatenación de fragmentos reproduce el texto sin pérdidas.
    /// Cuando un fragmento no cabe entero se prefiere cortar en el último límite
    /// de oración (o, en su defecto, de cláusula) no anterior al 60 % del límite,
    /// antes que a mitad de una oración: el corte a mitad de frase reinicia la
    /// prosodia del TTS en cada fragmento y se percibe como una pausa artificial.
    /// Un salto de párrafo (separación de &gt;= 2 caracteres) sigue forzando corte.
    /// </summary>
    private static List<Piece> Pack(List<Chunk> chunks, int maxLength)
    {
        var usable = chunks.Where(c => c.Text.Length > 0).ToList();
        var pieces = new List<Piece>();
        if (usable.Count == 0)
            return pieces;

        // Longitud acumulada del fragmento si empezara en cada chunk: permite
        // medir un límite candidato sin reconstruir la cadena.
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
                    var previousEnd = usable[j - 1].Start + usable[j - 1].Text.Length;
                    if (chunk.Start > previousEnd + 1)
                    {
                        end = j - 1;
                        next = j;
                        break;
                    }
                }

                var added = (length == 0 ? 0 : chunk.Glue ? 0 : 1) + chunk.Text.Length;
                if (j > start && length + added > maxLength)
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

                length += added;
                end = j;
                next = j + 1;

                var lastChar = chunk.Text[^1];
                if (lastChar is '.' or '!' or '?' or ';')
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

            pieces.Add(new Piece(usable[start].Start, usable[end].Start + usable[end].Text.Length));
            start = next;
        }

        return pieces;
    }

    private static IReadOnlyList<TextSegment> BuildSegments(string text, List<Piece> pieces)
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
        return trimmed.Select((p, i) => new TextSegment(
            text[p.Start..p.End],
            p.Start,
            p.End - p.Start,
            i,
            count)).ToArray();
    }

    /// <summary>Glue indica que este trozo continúa la palabra anterior sin espacio.</summary>
    private readonly record struct Chunk(string Text, int Start, int Level, bool Glue = false)
    {
        public Chunk Shift(int offset) => new(Text, Start + offset, Level, Glue);
    }

    private readonly record struct Piece(int Start, int End);

    [GeneratedRegex(@"\n\s*\n", RegexOptions.Compiled)]
    private static partial Regex ParagraphPattern();

    [GeneratedRegex(@"(?<=[\.\!\?\;])\s+", RegexOptions.Compiled)]
    private static partial Regex SentencePattern();

    [GeneratedRegex(@"(?<=[\,\;\:])\s+", RegexOptions.Compiled)]
    private static partial Regex ClausePattern();
}
