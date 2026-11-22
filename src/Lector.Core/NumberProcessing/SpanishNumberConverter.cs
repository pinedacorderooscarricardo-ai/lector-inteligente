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

    public static string Convert(long value)
    {
        if (value == 0) return "cero";
        if (value < 0) return "menos " + Convert(-value);

        var parts = new List<string>();
        var scales = new (long Value, string Word)[]
        {
            (1_000_000_000_000L, "billón"),
            (1_000_000_000L, "mil millones"),
            (1_000_000L, "millón"),
            (1_000L, "mil"),
            (1L, "")
        };

        var rest = value;
        foreach (var (scale, word) in scales)
        {
            var quotient = rest / scale;
            if (quotient == 0) continue;
            rest %= scale;

            if (scale == 1)
            {
                parts.Add(Under1000((int)quotient));
            }
            else if (quotient == 1 && scale == 1_000L)
            {
                parts.Add("mil");
            }
            else
            {
                var scaleWord = word;
                if (quotient == 1 && scaleWord is "millón" or "billón")
                    parts.Add($"un {scaleWord}");
                else
                {
                    if (quotient > 1 && scaleWord == "millón") scaleWord = "millones";
                    if (quotient > 1 && scaleWord == "billón") scaleWord = "billones";
                    parts.Add($"{Under1000((int)quotient)} {scaleWord}");
                }
            }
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
