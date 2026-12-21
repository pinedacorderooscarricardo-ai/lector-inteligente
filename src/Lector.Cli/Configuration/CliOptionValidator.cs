using System.Globalization;

namespace Lector.Cli.Configuration;

/// <summary>
/// Reglas de validación compartidas entre el parser de opciones y los comandos
/// que cambian la configuración en caliente: cada rango se define una sola vez.
/// </summary>
public static class CliOptionValidator
{
    public const double MinRate = 0.5;
    public const double MaxRate = 2.0;
    public const int MinVolume = 0;
    public const int MaxVolume = 100;

    /// <summary>Rango de velocidad tal y como se muestra al usuario (0.5 a 2.0).</summary>
    public static string RateRange =>
        $"{MinRate.ToString("0.0#", CultureInfo.InvariantCulture)} a {MaxRate.ToString("0.0#", CultureInfo.InvariantCulture)}";

    /// <summary>Rango de volumen tal y como se muestra al usuario (0 a 100).</summary>
    public static string VolumeRange => $"{MinVolume} a {MaxVolume}";

    /// <summary>Velocidad válida (0.5 a 2.0), con cultura invariante.</summary>
    public static bool TryParseRate(string? value, out double rate) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out rate)
        && rate is >= MinRate and <= MaxRate;

    /// <summary>Volumen válido (0 a 100), con cultura invariante.</summary>
    public static bool TryParseVolume(string? value, out int volume) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out volume)
        && volume is >= MinVolume and <= MaxVolume;
}
