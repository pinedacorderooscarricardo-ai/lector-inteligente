namespace Lector.Core.NumberProcessing;

/// <summary>Convierte números a palabras en inglés (escala corta).</summary>
public static class EnglishNumberConverter
{
    private static readonly string[] Units =
    {
        "", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine",
        "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"
    };

    private static readonly string[] Tens =
    {
        "", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"
    };

    // Inmutables: se declaran una vez, no por cada número convertido.
    private static readonly (ulong Value, string Word)[] Scales =
    {
        (1_000_000_000_000_000_000UL, "quintillion"),
        (1_000_000_000_000_000UL, "quadrillion"),
        (1_000_000_000_000UL, "trillion"),
        (1_000_000_000UL, "billion"),
        (1_000_000UL, "million"),
        (1_000UL, "thousand")
    };

    public static string Convert(long value) => value switch
    {
        long.MinValue => "minus " + ConvertMagnitude((ulong)long.MaxValue + 1UL),
        < 0 => "minus " + ConvertMagnitude((ulong)(-value)),
        _ => ConvertMagnitude((ulong)value)
    };

    // La magnitud se maneja como ulong para que long.MinValue no desborde al negarse.
    private static string ConvertMagnitude(ulong value)
    {
        if (value == 0) return "zero";

        var parts = new List<string>(4);
        var rest = value;
        foreach (var (scale, word) in Scales)
        {
            var quotient = rest / scale;
            if (quotient == 0) continue;
            rest %= scale;
            parts.Add($"{Under1000((int)quotient)} {word}");
        }

        if (rest > 0)
            parts.Add(Under1000((int)rest));

        return string.Join(" ", parts);
    }

    private static string Under1000(int value)
    {
        if (value == 0) return string.Empty;

        var parts = new List<string>();
        var hundreds = value / 100;
        var rest = value % 100;

        if (hundreds > 0)
            parts.Add($"{Units[hundreds]} hundred");

        if (rest == 0)
            return string.Join(" ", parts);

        if (rest < 20)
        {
            parts.Add(Units[rest]);
        }
        else
        {
            var tens = rest / 10;
            var unit = rest % 10;
            parts.Add(unit == 0 ? Tens[tens] : $"{Tens[tens]}-{Units[unit]}");
        }

        return string.Join(" ", parts);
    }
}
