namespace Lector.App.Speech;

/// <summary>
/// Primitivas comunes de los adaptadores de plataforma. Solo recoge lo que es
/// idéntico en Android y Windows; el ciclo de vida y los errores propios de cada
/// sistema siguen en cada adaptador.
/// </summary>
internal static class PlatformGate
{
    /// <summary>
    /// Libera la compuerta sin que un <c>DisposeAsync</c> concurrente (que la
    /// dispone) enmascare el resultado de la operación con
    /// <see cref="ObjectDisposedException"/>. Es una única implementación para
    /// todos los adaptadores: antes cada uno copiaba este método (y
    /// <c>WindowsSpeechSynthesizer</c> liberaba sin proteger, pudiendo sustituir
    /// el error real de una síntesis por el de la liberación).
    /// </summary>
    public static void ReleaseQuietly(SemaphoreSlim gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        try { gate.Release(); }
        catch (ObjectDisposedException) { /* Dispose ya cerró la compuerta */ }
    }
}
