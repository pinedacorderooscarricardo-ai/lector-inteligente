using System.Globalization;
using Microsoft.Maui.Controls;

namespace Lector.App.Views;

/// <summary>Invierte un bool para enlazar visibilidad («vacío» = no HasHistory).</summary>
internal sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? false : true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? false : true;
}

/// <summary>
/// Muestra los ticks UTC de una entrada del historial como fecha local
/// «dd/MM/yyyy HH:mm». Un valor inválido se muestra vacío, nunca una fecha falsa.
/// </summary>
internal sealed class HistoryDateConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not long ticks ||
            ticks < DateTimeOffset.MinValue.UtcTicks ||
            ticks > DateTimeOffset.MaxValue.UtcTicks)
            return string.Empty;

        try
        {
            return new DateTimeOffset(ticks, TimeSpan.Zero).ToLocalTime()
                .ToString("dd/MM/yyyy HH:mm", CultureInfo.CurrentCulture);
        }
        catch (ArgumentException)
        {
            // Cerca de los extremos, el desfase local puede sacar la fecha del rango.
            return string.Empty;
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
