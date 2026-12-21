namespace Lector.Core.NumberProcessing;

/// <summary>Convierte números a palabras en español.</summary>
public static class SpanishNumberConverter
{
    private static readonly string[] Units =
    {
        "", "uno", "dos", "tres", "cuatro", "cinco", "seis", "siete", "ocho", "nueve",
        "diez", "once", "doce", "trece", "catorce", "quince", "dieciséis", "diecisiete", "dieciocho", "diecinueve"
    };

    private static readonly string[] Tens =
    {
        "", "", "veinte", "treinta", "cuarenta", "cincuenta", "sesenta", "setenta", "ochenta", "noventa"
    };

    private static readonly string[] Hundreds =
    {
        "", "ciento", "doscientos", "trescientos", "cuatrocientos", "quinientos",
        "seiscientos", "setecientos", "ochocientos", "novecientos"
    };

    // Las escalas son inmutables: se declaran una vez y no se asignan en cada
    // conversión (antes se creaba el array de 7 tuplas por cada número leído).
    private static readonly (ulong Value, string Word)[] Scales =
    {
        (1_000_000_000_000_000_000UL, "trillón"),
        (1_000_000_000_000_000UL, "mil billones"),
        (1_000_000_000_000UL, "billón"),
        (1_000_000_000UL, "mil millones"),
        (1_000_000UL, "millón"),
        (1_000UL, "mil"),
        (1UL, "")
    };

    public static string Convert(long value) => value switch
    {
        long.MinValue => "menos " + ConvertMagnitude((ulong)long.MaxValue + 1UL),
        < 0 => "menos " + ConvertMagnitude((ulong)(-value)),
        _ => ConvertMagnitude((ulong)value)
    };

    // La magnitud se maneja como ulong para que long.MinValue no desborde al negarse.
    private static string ConvertMagnitude(ulong value)
    {
        if (value == 0) return "cero";

        var parts = new List<string>(4);
        var rest = value;
        foreach (var (scale, word) in Scales)
        {
            var quotient = rest / scale;
            if (quotient == 0) continue;
            rest %= scale;

            if (scale == 1)
            {
                parts.Add(Under1000((int)quotient));
                continue;
            }

            // "mil", "mil millones" y "mil billones" ya incluyen el multiplicador:
            // "un mil millones" sería incorrecto en español.
            if (quotient == 1 && word is "mil" or "mil millones" or "mil billones")
            {
                parts.Add(word);
                continue;
            }

            if (quotient == 1 && word is "millón" or "billón" or "trillón")
            {
                parts.Add($"un {word}");
                continue;
            }

            var scaleWord = quotient > 1
                ? word switch
                {
                    "millón" => "millones",
                    "billón" => "billones",
                    "trillón" => "trillones",
                    _ => word
                }
                : word;
            parts.Add($"{Under1000((int)quotient)} {scaleWord}");
        }

        return string.Join(" ", parts);
    }

    private static string Veinti(int unit) => unit switch
    {
        1 => "veintiuno",
        2 => "veintidós",
        3 => "veintitrés",
        6 => "veintiséis",
        _ => $"veinti{Units[unit]}"
    };

    private static string Under1000(int value)
    {
        if (value == 0) return string.Empty;
        if (value == 100) return "cien";

        var parts = new List<string>();
        var hundreds = value / 100;
        var rest = value % 100;

        if (hundreds > 0)
            parts.Add(Hundreds[hundreds]);

        if (rest == 0)
            return string.Join(" ", parts);

        if (rest < 20)
        {
            parts.Add(Units[rest]);
        }
        else if (rest < 30)
        {
            parts.Add(rest == 20 ? "veinte" : Veinti(rest - 20));
        }
        else
        {
            var tens = rest / 10;
            var unit = rest % 10;
            parts.Add(unit == 0 ? Tens[tens] : $"{Tens[tens]} y {Units[unit]}");
        }

        return string.Join(" ", parts);
    }
}
