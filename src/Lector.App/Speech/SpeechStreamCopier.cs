namespace Lector.App.Speech;

/// <summary>
/// Copia común de streams no propios a un <see cref="MemoryStream"/> independiente.
/// Tanto la salida de Android (un stream no buscable no puede atender retrocesos
/// del <c>MediaPlayer</c>) como la de Windows (solo acepta <c>MemoryStream</c>)
/// necesitan materializar el fragmento acotado antes de reproducirlo: la copia
/// es propiedad de la salida y se libera al cambiar de fragmento.
/// </summary>
internal static class SpeechStreamCopier
{
    /// <summary>
    /// Copia <paramref name="source"/> desde el inicio en una memoria nueva. Si la
    /// copia se cancela o falla, la copia parcial se libera antes de propagar:
    /// nunca queda asignada como búfer reutilizable de la salida.
    /// </summary>
    public static async Task<MemoryStream> CopyToMemoryAsync(Stream source, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var copy = new MemoryStream();
        try
        {
            await source.CopyToAsync(copy, ct).ConfigureAwait(false);
            copy.Position = 0;
            return copy;
        }
        catch
        {
            copy.Dispose();
            throw;
        }
    }
}
