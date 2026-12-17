using System.Collections.Concurrent;
using Lector.Core.Abstractions;
using Lector.Shared.Errors;

namespace Lector.Core.Speech;

/// <summary>
/// Coordinador compartido por <see cref="SpeechPlaybackEngine"/> y el gestor de
/// voces. Usa una compuerta asíncrona por identificador de motor y una marca de
/// reproducción por la misma clave.
/// </summary>
/// <remarks>
/// No se usa <c>lock</c> alrededor de operaciones asíncronas: la exclusión la
/// aporta <see cref="SemaphoreSlim"/> y la marca de reproducción solo se lee o
/// escribe de forma atómica. La reserva de reproducción se mantiene durante toda
/// la sesión, de modo que una comprobación de voz no puede cambiar la voz del
/// usuario entre dos fragmentos. Al liberar la reserva se limpia primero la marca
/// y después se abre la compuerta, para que una espera despierte con el estado
/// correcto.
/// </remarks>
public sealed class SpeechEngineCoordinator : ISpeechEngineCoordinator
{
    private readonly ConcurrentDictionary<string, EngineGate> _gates =
        new(StringComparer.OrdinalIgnoreCase);

    public bool IsPlaybackActive(string engineId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(engineId);
        return _gates.TryGetValue(engineId, out var gate) &&
               Volatile.Read(ref gate.PlaybackActive) != 0;
    }

    public async Task<IDisposable> AcquirePlaybackAsync(string engineId,
        CancellationToken ct = default)
    {
        var gate = GetGate(engineId);
        await gate.Semaphore.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Volatile.Write(ref gate.PlaybackActive, 1);
            return new EngineLease(gate, ownsPlayback: true);
        }
        catch
        {
            // Ninguna reserva debe quedar tomada si la construcción falla.
            gate.Semaphore.Release();
            throw;
        }
    }

    public async Task<IDisposable> AcquireVoiceOperationAsync(string engineId,
        SpeechEngineVoiceAccess access = SpeechEngineVoiceAccess.WaitForPlayback,
        CancellationToken ct = default)
    {
        var gate = GetGate(engineId);

        // La comprobación temprana evita que una selección de voz quede esperando
        // toda una lectura cuando la política es posponer.
        if (access == SpeechEngineVoiceAccess.FailIfPlaybackActive &&
            Volatile.Read(ref gate.PlaybackActive) != 0)
            throw new SpeechEngineBusyException(engineId);

        await gate.Semaphore.WaitAsync(ct).ConfigureAwait(false);

        // La lectura pudo empezar entre la comprobación y la espera. Si ya
        // terminó, la operación puede continuar; si sigue activa, se pospone sin
        // retener la compuerta.
        if (access == SpeechEngineVoiceAccess.FailIfPlaybackActive &&
            Volatile.Read(ref gate.PlaybackActive) != 0)
        {
            gate.Semaphore.Release();
            throw new SpeechEngineBusyException(engineId);
        }

        return new EngineLease(gate, ownsPlayback: false);
    }

    private EngineGate GetGate(string engineId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(engineId);
        return _gates.GetOrAdd(engineId, static _ => new EngineGate());
    }

    private sealed class EngineGate
    {
        public readonly SemaphoreSlim Semaphore = new(1, 1);
        public int PlaybackActive;
    }

    /// <summary>
    /// Reserva liberable una sola vez. Limpiar la marca de reproducción antes de
    /// liberar la compuerta garantiza que quien despierte vea el estado real.
    /// </summary>
    private sealed class EngineLease : IDisposable
    {
        private readonly bool _ownsPlayback;
        private EngineGate? _gate;

        public EngineLease(EngineGate gate, bool ownsPlayback)
        {
            _gate = gate;
            _ownsPlayback = ownsPlayback;
        }

        public void Dispose()
        {
            var gate = Interlocked.Exchange(ref _gate, null);
            if (gate is null)
                return;

            try
            {
                if (_ownsPlayback)
                    Volatile.Write(ref gate.PlaybackActive, 0);
            }
            finally
            {
                gate.Semaphore.Release();
            }
        }
    }
}
