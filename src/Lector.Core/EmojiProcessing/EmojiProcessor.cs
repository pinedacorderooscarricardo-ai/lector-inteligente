using System.Buffers;
using System.Text;
using Lector.Core.Abstractions;
using Lector.Core.Configuration;
using Lector.Core.TextProcessing;
using Lector.Shared.Enums;

namespace Lector.Core.EmojiProcessing;

/// <summary>Identifica emojis (incluidas secuencias compuestas) y los convierte a lenguaje hablado.</summary>
public sealed class EmojiProcessor : IEmojiProcessor
{
    private const int VariationSelector = 0xFE0F;
    private const int Keycap = 0x20E3;
    private const int Zwj = 0x200D;
    private const int RegionalIndicatorStart = 0x1F1E6;
    private const int RegionalIndicatorEnd = 0x1F1FF;
    private const int SkinToneStart = 0x1F3FB;
    private const int SkinToneEnd = 0x1F3FF;

    public string Process(string text, EmojiProcessingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        options ??= new EmojiProcessingOptions();
        if (string.IsNullOrEmpty(text)) return string.Empty;

        // El StringBuilder se crea solo al encontrar el primer emoji: en texto sin
        // emojis no se copia el documento carácter a carácter (antes se asignaba
        // una cadena por cada rune no emoji con rune.ToString()).
        StringBuilder? sb = null;
        var copied = 0;
        var index = 0;
        var consecutive = 0;
        string? lastDescription = null;

        while (index < text.Length)
        {
            var status = Rune.DecodeFromUtf16(text.AsSpan(index), out var rune, out var consumed);
            if (status != OperationStatus.Done)
            {
                index++;
                continue;
            }

            // Keycap: [0-9#*] con Variation Selector opcional y 20E3 (1️⃣, #️⃣, *️⃣).
            var isKeycapStart = (rune.Value is (>= '0' and <= '9') or '#' or '*') &&
                                IsKeycapSequence(text, index + consumed);

            if (!IsEmojiRune(rune) && !isKeycapStart)
            {
                index += consumed;
                consecutive = 0;
                lastDescription = null;
                continue;
            }

            // Primer emoji: se materializa de una vez todo lo anterior.
            sb ??= new StringBuilder(text.Length + 64).Append(text, copied, index - copied);

            var length = ConsumeSequence(text, index, consumed);
            var sequence = text.Substring(index, length);
            index += length;
            copied = index;

            if (options.Mode == EmojiMode.Omit)
                continue;

            consecutive++;
            var description = Describe(sequence, options.Culture);

            if (options.SuppressRepeatedDescriptions && description == lastDescription)
                continue;
            if (consecutive > options.MaxConsecutiveEmojis)
                continue;

            sb.Append(' ').Append(description).Append(' ');
            lastDescription = description;
        }

        // Sin emojis la única transformación es la normalización de espacios de
        // siempre; así se evita construir una copia intermedia del documento.
        if (sb is null)
            return TextNormalization.CollapseWhitespace(text);

        sb.Append(text, copied, text.Length - copied);
        return TextNormalization.CollapseWhitespace(sb.ToString());
    }

    private static readonly string[] SpanishDigitNames =
        { "cero", "uno", "dos", "tres", "cuatro", "cinco", "seis", "siete", "ocho", "nueve" };

    private static readonly string[] EnglishDigitNames =
        { "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine" };

    private static string Describe(string sequence, ProcessingCulture culture)
    {
        if (TryDescribeKeycap(sequence, culture, out var keycap))
            return keycap;

        if (EmojiCatalog.TryResolve(sequence, culture, out var name))
            return name;

        var tone = ExtractSkinTone(sequence);
        var stripped = StripModifiers(sequence);
        if (EmojiCatalog.TryResolve(stripped, culture, out name))
            return name + (tone is null ? "" : EmojiCatalog.SkinToneSuffix(tone.Value, culture));

        if (sequence.Contains('\u200D'))
        {
            var parts = sequence.Split('\u200D', StringSplitOptions.RemoveEmptyEntries)
                .Select(StripModifiers)
                .Select(p => EmojiCatalog.TryResolve(p, culture, out var n) ? n : null)
                .Where(n => n is not null)
                .ToArray();
            if (parts.Length > 0)
                return EmojiCatalog.JoinParts(parts, culture);
        }

        return EmojiCatalog.Fallback;
    }

    /// <summary>
    /// Describe un keycap por su tecla hablada: antes 1️⃣ caía en «emoji» (al
    /// quitar modificadores quedaba «1», sin entrada en el catálogo) y #️⃣/*️⃣ ni
    /// se detectaban.
    /// </summary>
    private static bool TryDescribeKeycap(string sequence, ProcessingCulture culture, out string name)
    {
        name = string.Empty;
        var status = Rune.DecodeFromUtf16(sequence.AsSpan(), out var rune, out var consumed);
        if (status != OperationStatus.Done ||
            rune.Value is not ((>= '0' and <= '9') or '#' or '*'))
            return false;

        var rest = sequence.AsSpan(consumed);
        if (rest.StartsWith("\uFE0F"))
            rest = rest[1..];
        if (!rest.SequenceEqual("\u20E3"))
            return false;

        var spanish = culture == ProcessingCulture.Spanish;
        name = rune.Value switch
        {
            '#' => spanish ? "número" : "number",
            '*' => spanish ? "asterisco" : "asterisk",
            _ => (spanish ? SpanishDigitNames : EnglishDigitNames)[rune.Value - '0']
        };
        return true;
    }

    private static bool IsKeycapSequence(string text, int index)
    {
        if (IsFollowingCodePoint(text, index, VariationSelector))
            index++;
        return IsFollowingCodePoint(text, index, Keycap);
    }

    private static int? ExtractSkinTone(string sequence)
    {
        foreach (var rune in sequence.EnumerateRunes())
        {
            if (rune.Value is >= SkinToneStart and <= SkinToneEnd)
                return rune.Value - SkinToneStart;
        }
        return null;
    }

    private static string StripModifiers(string sequence)
    {
        var sb = new StringBuilder(sequence.Length);
        var index = 0;
        while (index < sequence.Length)
        {
            var status = Rune.DecodeFromUtf16(sequence.AsSpan(index), out var rune, out var consumed);
            if (status != OperationStatus.Done)
            {
                sb.Append(sequence[index]);
                index++;
                continue;
            }
            if (rune.Value is VariationSelector or Keycap or (>= SkinToneStart and <= SkinToneEnd))
            {
                index += consumed;
                continue;
            }
            sb.Append(sequence.AsSpan(index, consumed));
            index += consumed;
        }
        return sb.ToString();
    }

    private static bool IsFollowingCodePoint(string text, int index, int codePoint)
    {
        if (index >= text.Length) return false;
        var status = Rune.DecodeFromUtf16(text.AsSpan(index), out var rune, out _);
        return status == OperationStatus.Done && rune.Value == codePoint;
    }

    private static int ConsumeSequence(string text, int start, int firstLength)
    {
        var index = start + firstLength;
        while (index < text.Length)
        {
            var status = Rune.DecodeFromUtf16(text.AsSpan(index), out var rune, out var length);
            if (status != OperationStatus.Done) break;
            var value = rune.Value;

            if (value is VariationSelector or Keycap or (>= SkinToneStart and <= SkinToneEnd))
            {
                index += length;
                continue;
            }

            if (value == Zwj && index + length < text.Length)
            {
                var nextStatus = Rune.DecodeFromUtf16(text.AsSpan(index + length), out var next, out var nextLength);
                if (nextStatus == OperationStatus.Done && (IsEmojiRune(next) || next.Value is >= '0' and <= '9'))
                {
                    index += length + nextLength;
                    continue;
                }
            }

            if (IsRegionalIndicator(value) && index + length < text.Length)
            {
                var nextStatus = Rune.DecodeFromUtf16(text.AsSpan(index + length), out var next, out var nextLength);
                if (nextStatus == OperationStatus.Done && IsRegionalIndicator(next.Value))
                {
                    index += length + nextLength;
                    continue;
                }
            }

            break;
        }
        return index - start;
    }

    private static bool IsRegionalIndicator(int value) =>
        value is >= RegionalIndicatorStart and <= RegionalIndicatorEnd;

    private static bool IsEmojiRune(Rune rune)
    {
        var value = rune.Value;
        if (value is 0x00A9 or 0x00AE or 0x203C or 0x2049 or 0x2122 or 0x2139 or
            0x2194 or 0x2195 or 0x2196 or 0x2197 or 0x2198 or 0x2199 or
            0x21A9 or 0x21AA or 0x231A or 0x231B or 0x2328 or 0x23CF or
            0x23E9 or 0x23EA or 0x23EB or 0x23EC or 0x23F0 or 0x23F3 or
            0x24C2 or 0x25AA or 0x25AB or 0x25B6 or 0x25C0 or 0x25FB or 0x25FC or
            0x2600 or 0x2601 or 0x260E or 0x2611 or 0x2614 or 0x2615 or 0x2618 or
            0x2620 or 0x262A or 0x262E or 0x262F or 0x2638 or 0x2639 or 0x263A or
            0x2640 or 0x2642 or 0x2648 or 0x2649 or 0x264A or 0x264B or 0x264C or
            0x264D or 0x264E or 0x264F or 0x2650 or 0x2651 or 0x2652 or 0x2653 or
            0x265F or 0x2660 or 0x2663 or 0x2665 or 0x2666 or 0x2668 or 0x267B or
            0x267E or 0x2692 or 0x2694 or 0x2695 or 0x2696 or 0x2697 or 0x2699 or
            0x269B or 0x269C or 0x26A0 or 0x26A1 or 0x26AA or 0x26AB or 0x26B0 or
            0x26B1 or 0x26BD or 0x26BE or 0x26C4 or 0x26C5 or 0x26CE or 0x26D4 or
            0x26EA or 0x26F2 or 0x26F3 or 0x26F5 or 0x26FA or 0x26FD or 0x2702 or
            0x2705 or 0x2708 or 0x2709 or 0x270A or 0x270B or 0x270C or 0x270D or
            0x270F or 0x2712 or 0x2714 or 0x2716 or 0x271D or 0x2721 or 0x2728 or
            0x2733 or 0x2734 or 0x2744 or 0x2747 or 0x274C or 0x274E or 0x2753 or
            0x2754 or 0x2755 or 0x2757 or 0x2763 or 0x2764 or 0x2795 or 0x2796 or
            0x2797 or 0x27A1 or 0x27B0 or 0x27BF or 0x2934 or 0x2935 or 0x2B05 or
            0x2B06 or 0x2B07 or 0x2B1B or 0x2B1C or 0x2B50 or 0x2B55 or
            0x3030 or 0x303D or 0x3297 or 0x3299)
            return true;

        return value is >= 0x1F000 and <= 0x1FAFF;
    }

}
