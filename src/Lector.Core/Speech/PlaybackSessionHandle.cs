namespace Lector.Core.Speech;

/// <summary>
/// Identidad y propiedad de UNA sesión de reproducción: su <see cref="Generation"/>,
/// su <see cref="CancellationTokenSource"/> enlazado y la reserva del sintetizador
/// (<c>ISpeechEngineCoordinator</c>) que la sesión tomó al arrancar.
/// </summary>
/// <remarks>
/// Antes cada motor guardaba el CTS y la reserva en campos sueltos y los liberaba
/// con comparaciones de generación repartidas por Play/Stop/finally del worker,
/// duplicando la misma lógica en <see cref="SpeechPlaybackEngine"/> y en
/// <see cref="DirectSpeechPlaybackEngine"/>. Aquí la identidad es el propio objeto:
/// liberar la sesión vieja solo puede tocar SU CTS y SU reserva, nunca los de la
/// sesión nueva, porque son objetos distintos. La liberación es exactamente una
/// vez gracias al intercambio atómico del campo; la cancelación tolera la carrera
/// con la liberación (<see cref="ObjectDisposedException"/> capturada) para que
/// ningún camino lance una excepción de uso tras Dispose.
/// </remarks>
internal sealed class PlaybackSessionHandle
{
    private CancellationTokenSource? _lifetime;
    private IDisposable? _lease;

    public PlaybackSessionHandle(long generation, CancellationTokenSource lifetime, IDisposable? lease)
    {
        ArgumentNullException.ThrowIfNull(lifetime);
        Generation = generation;
        _lifetime = lifetime;
        // El token se captura una sola vez: así ningún consumidor necesita leer el
        // CTS tras su liberación para conocer el token de la sesión.
        Token = lifetime.Token;
        _lease = lease;
    }

    public long Generation { get; }

    public CancellationToken Token { get; }

    /// <summary>Cancela la sesión. Idempotente y tolerante a liberación concurrente.</summary>
    public void Cancel()
    {
        var lifetime = Volatile.Read(ref _lifetime);
        try { lifetime?.Cancel(); }
        catch (ObjectDisposedException) { /* otro camino ya liberó la sesión */ }
        catch (AggregateException)
        {
            // Un callback registrado por un proveedor nativo lanzó. La cancelación
            // es limpieza de la sesión: debe completarse igualmente, y el fallo de
            // un registro ajeno no puede abortar Stop/Dispose.
        }
    }

    /// <summary>Libera la reserva del motor de esta sesión, una sola vez.</summary>
    public void ReleaseLease() => Interlocked.Exchange(ref _lease, null)?.Dispose();

    /// <summary>Libera el CTS de esta sesión, una sola vez.</summary>
    public void DisposeLifetime() => Interlocked.Exchange(ref _lifetime, null)?.Dispose();
}
