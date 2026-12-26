using System.Collections.Concurrent;
using System.Text;

namespace Lector.Infrastructure.Documents;

/// <summary>
/// Resolución de páginas de códigos RTF: codificación de una página declarada,
/// cacheada. Registrar el proveedor de páginas es un proceso global de una sola
/// vez; si la plataforma no conoce la página se degrada a ISO-8859-1 (nunca lanza
/// sobre un documento dañado).
/// </summary>
internal static class RtfCodePages
{
    // Caché acotada: la página la declara el documento, así que sin tope crecería
    // durante toda la vida del proceso con cada \ansicpg distinto.
    private const int MaxCachedEncodings = 64;
    private static readonly ConcurrentDictionary<int, Encoding> EncodingsByCodePage = new();
    private static readonly Lazy<bool> ProviderRegistered = new(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return true;
    });

    internal static Encoding GetCodePageEncoding(int codePage)
    {
        if (EncodingsByCodePage.TryGetValue(codePage, out var cached))
            return cached;

        // Registro único del proveedor de páginas (Lazy es seguro entre hilos).
        _ = ProviderRegistered.Value;

        Encoding encoding;
        try
        {
            encoding = Encoding.GetEncoding(codePage);
        }
        catch (ArgumentException)
        {
            return Encoding.Latin1;
        }
        catch (NotSupportedException)
        {
            return Encoding.Latin1;
        }

        // Una página inválida no se cachea, y la caché no crece sin límite.
        if (EncodingsByCodePage.Count < MaxCachedEncodings)
            EncodingsByCodePage.TryAdd(codePage, encoding);
        return encoding;
    }
}
