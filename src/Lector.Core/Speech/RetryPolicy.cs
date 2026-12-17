namespace Lector.Core.Speech;

/// <summary>
/// Política de reintentos compartida por los motores de reproducción. La cancelación
/// del token del llamador es terminal y silenciosa; una cancelación ajena (timeout o
/// parada del motor) también es terminal sin reintento, pero se reporta. Un fallo
/// permanente (<see cref="IsPermanent"/>: argumento inválido, p. ej. ritmo/volumen
/// fuera de rango) no se reintenta porque repetir la misma petición no lo arregla.
/// El resto de fallos se reintenta con backoff lineal corto y se reportan con la
/// marca de recuperable mientras queden intentos. Ningún camino es infinito:
/// <c>maxRetries</c> acota siempre los intentos.
/// </summary>
internal static class RetryPolicy
{
    /// <summary>
    /// Fallo que ningún reintento inmediato puede resolver: la petición es
    /// inválida tal cual o el motor no soporta la operación en este dispositivo.
    /// Se clasifica <see cref="ArgumentException"/> (incluye
    /// <see cref="ArgumentOutOfRangeException"/>) y <see cref="NotSupportedException"/>
    /// (incluye <see cref="PlatformNotSupportedException"/>, el fallo del motor
    /// sin adaptador nativo): el resto de excepciones de motor se tratan como
    /// transitorias acotadas, porque los motores reales envuelven fallos
    /// recuperables en tipos variados.
    /// </summary>
    public static bool IsPermanent(Exception exception) =>
        exception is ArgumentException or NotSupportedException;
    public static async Task<(bool Ok, T Value)> TryAsync<T>(int maxRetries,
        Func<CancellationToken, Task<T>> operation, Action<int, Exception> onError,
        CancellationToken ct)
    {
        for (var attempt = 0; attempt <= maxRetries; attempt++)
        {
            try
            {
                return (true, await operation(ct).ConfigureAwait(false));
            }
            catch (OperationCanceledException ex)
            {
                // Cancelación del llamador: terminal y silenciosa.
                if (ct.IsCancellationRequested)
                    return (false, default!);

                // Cancelación ajena (timeout interno o parada del motor): terminal
                // sin reintentar, pero no se oculta: el fragmento se perdería mudo.
                onError(attempt, ex);
                return (false, default!);
            }
            catch (Exception ex)
            {
                onError(attempt, ex);
                if (attempt == maxRetries || IsPermanent(ex))
                    return (false, default!);

                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(50 * (attempt + 1)), ct)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    // Cancelación del llamador durante el backoff: mismo contrato
                    // que la primera rama (terminal, silenciosa, sin resultado),
                    // no una OCE que escapa como si fuera un fallo del fragmento.
                    return (false, default!);
                }
            }
        }

        return (false, default!);
    }

    public static async Task<bool> TryAsync(int maxRetries,
        Func<CancellationToken, Task> operation, Action<int, Exception> onError,
        CancellationToken ct)
    {
        var (ok, _) = await TryAsync<object?>(maxRetries, async token =>
        {
            await operation(token).ConfigureAwait(false);
            return null;
        }, onError, ct).ConfigureAwait(false);
        return ok;
    }
}
