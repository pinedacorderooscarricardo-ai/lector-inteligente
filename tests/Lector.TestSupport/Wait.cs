namespace Lector.TestSupport;

/// <summary>
/// Espera acotada por condición. Se usa solo para continuaciones que cruzan
/// hilos y no exponen un evento (p. ej. un campo interno que debe quedar a null
/// tras el finally del worker): la condición se comprueba de nuevo en cada vuelta
/// y el plazo máximo convierte un bloqueo en un fallo con diagnóstico.
/// Cuando el componente expone eventos, la prueba debe esperar el evento
/// (TaskCompletionSource) en lugar de sondear.
/// </summary>
public static class Wait
{
    public static Task UntilAsync(Func<bool> condition, string? message = null) =>
        UntilAsync(condition, TestTimeouts.Unit, message is null ? null : () => message,
            CancellationToken.None);

    public static Task UntilAsync(Func<bool> condition, Func<string>? messageFactory) =>
        UntilAsync(condition, TestTimeouts.Unit, messageFactory, CancellationToken.None);

    public static async Task UntilAsync(Func<bool> condition, TimeSpan timeout,
        Func<string>? messageFactory = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(condition);
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            ct.ThrowIfCancellationRequested();
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException(
                    messageFactory?.Invoke() ?? "La condición no se cumplió a tiempo.");
            await Task.Delay(10, ct).ConfigureAwait(false);
        }
    }
}
