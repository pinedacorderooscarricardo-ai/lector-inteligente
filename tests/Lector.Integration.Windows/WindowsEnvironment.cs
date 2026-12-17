using Lector.Core.Abstractions;
using Windows.Media.Devices;

namespace Lector.Integration.Windows;

/// <summary>
/// Sondeo real del entorno Windows de la máquina de pruebas: presencia de un
/// endpoint de salida de audio (API WinRT <see cref="MediaDevice"/>) y utilidades
/// comunes. No simula nada: cuando falta un recurso, la prueba lo declara
/// omitido con su motivo en vez de fingir un resultado.
/// </summary>
internal static class WindowsEnvironment
{
    /// <summary>
    /// Identificador del endpoint de reproducción por defecto, o null si la
    /// sesión no tiene tarjeta de sonido / dispositivo de salida.
    /// </summary>
    public static string? DefaultAudioRenderId
    {
        get
        {
            if (!OperatingSystem.IsWindows())
                return null;
            try
            {
                var id = MediaDevice.GetDefaultAudioRenderId(AudioDeviceRole.Default);
                return string.IsNullOrWhiteSpace(id) ? null : id;
            }
            catch (Exception)
            {
                // Sin endpoint, la API WinRT lanza (o devuelve vacío) según la sesión.
                return null;
            }
        }
    }

    public static bool HasAudioOutput => DefaultAudioRenderId is not null;

    public static string DescribeAudioOutput() =>
        HasAudioOutput ? $"endpoint por defecto: {DefaultAudioRenderId}" : "sin endpoint de salida de audio";

    /// <summary>Lee un stream hasta el final y lo libera siempre (éxito o error).</summary>
    public static async Task<byte[]> ReadAllAsync(Stream stream, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        try
        {
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy, ct).ConfigureAwait(false);
            return copy.ToArray();
        }
        finally
        {
            await stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Primera voz local (offline) del motor; si no hay metadatos, la primera voz.</summary>
    public static async Task<string?> PickOfflineVoiceAsync(ISpeechEngine engine,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        var voices = await engine.GetAvailableVoicesAsync(ct).ConfigureAwait(false);
        return voices.FirstOrDefault(v => v.IsOffline)?.Id ?? voices.FirstOrDefault()?.Id;
    }

    /// <summary>
    /// Espera acotada por condición, sin esperas fijas: comprueba cada 20 ms
    /// hasta que se cumple o vence el plazo. Solo para APIs que no exponen
    /// eventos (p. ej. la posición de un reproductor nativo).
    /// </summary>
    public static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(condition);
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (condition())
                return true;
            await Task.Delay(20, ct).ConfigureAwait(false);
        }

        return condition();
    }
}
