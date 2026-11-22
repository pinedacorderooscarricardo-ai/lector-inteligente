using System.Buffers;
using System.Text;
using Lector.Core.Abstractions;
using Lector.Core.Configuration;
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

    private static readonly string[] SkinTones =
        { " tono de piel claro", " tono de piel medio claro", " tono de piel medio",
          " tono de piel medio oscuro", " tono de piel oscuro" };

    public string Process(string text, EmojiProcessingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        options ??= new EmojiProcessingOptions();
        if (string.IsNullOrEmpty(text)) return string.Empty;

        var sb = new StringBuilder(text.Length + 64);
        var index = 0;
        var consecutive = 0;
        string? lastDescription = null;

        while (index < text.Length)
        {
            var status = Rune.DecodeFromUtf16(text.AsSpan(index), out var rune, out var consumed);
            if (status != OperationStatus.Done)
            {
                sb.Append(text[index]);
                index++;
                continue;
            }

            var isKeycapStart = rune.Value is >= '0' and <= '9' &&
                                IsFollowingCodePoint(text, index + consumed, VariationSelector);

            if (!IsEmojiRune(rune) && !isKeycapStart)
            {
                sb.Append(rune.ToString());
                index += consumed;
                consecutive = 0;
                lastDescription = null;
                continue;
            }

            var length = ConsumeSequence(text, index, consumed);
            var sequence = text.Substring(index, length);
            index += length;

            if (options.Mode == EmojiMode.Omit)
                continue;

            consecutive++;
            var description = Describe(sequence);

            if (options.SuppressRepeatedDescriptions && description == lastDescription)
                continue;
            if (consecutive > options.MaxConsecutiveEmojis)
                continue;

            sb.Append(' ').Append(description).Append(' ');
            lastDescription = description;
        }

        return CollapseSpaces(sb.ToString());
    }

    private static string Describe(string sequence)
    {
        if (EmojiCatalog.TryGetSpanish(sequence, out var name))
            return name;

        var tone = ExtractSkinTone(sequence);
        var stripped = StripModifiers(sequence);
        if (EmojiCatalog.TryGetSpanish(stripped, out name))
            return name + (tone is null ? "" : SkinTones[tone.Value]);

        if (sequence.Contains('\u200D'))
        {
            var parts = sequence.Split('\u200D', StringSplitOptions.RemoveEmptyEntries)
                .Select(StripModifiers)
                .Select(p => EmojiCatalog.TryGetSpanish(p, out var n) ? n : null)
                .Where(n => n is not null)
                .ToArray();
            if (parts.Length > 0)
                return string.Join(" y ", parts!);
        }

        return "emoji";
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
        foreach (var rune in sequence.EnumerateRunes())
        {
            if (rune.Value is VariationSelector or Keycap or (>= SkinToneStart and <= SkinToneEnd))
                continue;
            sb.Append(rune.ToString());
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

    private static string CollapseSpaces(string text)
    {
        var sb = new StringBuilder(text.Length);
        var space = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                space = sb.Length > 0;
                continue;
            }
            if (space)
            {
                sb.Append(' ');
                space = false;
            }
            sb.Append(c);
        }
        return sb.ToString().Trim();
    }
}
