namespace Lector.Core.Speech;

/// <summary>
/// Política de reintentos compartida por los motores de reproducción. La cancelación
/// del token del llamador es terminal y silenciosa; una cancelación ajena (timeout o
/// parada del motor) también es terminal sin reintento, pero se reporta. El resto de
/// fallos se reintenta con backoff lineal corto y se reportan con la marca de
/// recuperable mientras queden intentos.
/// </summary>
internal static class RetryPolicy
{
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
                if (attempt == maxRetries)
                    return (false, default!);

                await Task.Delay(TimeSpan.FromMilliseconds(50 * (attempt + 1)), ct)
                    .ConfigureAwait(false);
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
