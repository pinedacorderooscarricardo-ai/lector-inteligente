using System.Text;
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

    private static List<Piece> Pack(List<Chunk> chunks, int maxLength)
    {
        var pieces = new List<Piece>();
        var current = new StringBuilder();
        var currentStart = 0;
        var currentEnd = 0;

        foreach (var chunk in chunks)
        {
            if (chunk.Text.Length == 0) continue;

            var candidate = current.Length == 0
                ? chunk.Text
                : current + (chunk.Glue ? string.Empty : " ") + chunk.Text;

            // una separación de >=2 caracteres indica un salto de párrafo.
            var startsParagraph = chunk.Level == 0 || chunk.Start > currentEnd + 1;
            if (current.Length > 0 && (candidate.Length > maxLength || startsParagraph))
            {
                pieces.Add(new Piece(currentStart, currentEnd));
                current.Clear();
            }

            if (current.Length == 0)
            {
                currentStart = chunk.Start;
                current.Append(chunk.Text);
            }
            else if (chunk.Glue)
            {
                current.Append(chunk.Text);
            }
            else
            {
                current.Append(' ').Append(chunk.Text);
            }
            currentEnd = chunk.Start + chunk.Text.Length;
        }

        if (current.Length > 0)
            pieces.Add(new Piece(currentStart, currentEnd));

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
