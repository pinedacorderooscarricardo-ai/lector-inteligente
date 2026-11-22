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

    public static string Convert(long value)
    {
        if (value == 0) return "zero";
        if (value < 0) return "minus " + Convert(-value);

        var parts = new List<string>();
        var scales = new (long Value, string Word)[]
        {
            (1_000_000_000L, "billion"),
            (1_000_000L, "million"),
            (1_000L, "thousand")
        };

        var rest = value;
        foreach (var (scale, word) in scales)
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
