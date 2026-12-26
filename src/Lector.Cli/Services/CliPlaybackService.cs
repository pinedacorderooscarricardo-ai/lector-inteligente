using Lector.Core.Abstractions;
using Lector.Shared.Enums;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.Cli.Services;

/// <summary>
/// Dueño de la reproducción de la consola: crea la petición a partir del estado,
/// ejecuta la sesión con cancelación por Ctrl+C y expone pausa, reanudación,
/// parada y estado. Los comandos no tocan el motor de audio directamente: todo
/// pasa por <see cref="ISpeechPlaybackEngine"/> y por la sesión existente.
/// </summary>
public sealed class CliPlaybackService
{
    private readonly ISpeechPlaybackEngine _playback;
    private readonly PlaybackSession _session;
    private readonly CliPlaybackCoordinator _coordinator;
    private readonly Presentation.ICliConsole _console;

    public CliPlaybackService(ISpeechPlaybackEngine playback, PlaybackSession session,
        CliPlaybackCoordinator coordinator, Presentation.ICliConsole console)
    {
        _playback = playback ?? throw new ArgumentNullException(nameof(playback));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _console = console ?? throw new ArgumentNullException(nameof(console));
    }

    /// <summary>Estado real del reproductor: la CLI no mantiene una copia propia.</summary>
    public PlaybackState State => _playback.State;

    public PlaybackStatus CurrentStatus => _playback.CurrentStatus;

    /// <summary>Indica si hay una lectura en segundo plano viva o fallida retenida.</summary>
    public bool IsBusy => _coordinator.IsBusy;

    /// <summary>
    /// Hay reproducción ocupando el sintetizador: en curso, en pausa o cerrándose.
    /// Consultar el catálogo de voces mientras tanto esperaría a que termine (y en
    /// pausa, indefinidamente): los comandos de voz lo comprueban antes.
    /// </summary>
    public bool IsActive => IsBusy || State is PlaybackState.Preparing or PlaybackState.Playing
        or PlaybackState.Paused or PlaybackState.Initializing or PlaybackState.Buffering
        or PlaybackState.Stopping;

    /// <summary>
    /// Instantánea de preferencias del comando en curso. Se crea antes de
    /// arrancar el audio: un comando posterior no altera la lectura en curso.
    /// </summary>
    public PlaybackRequest CreateRequest(CliState state, string spokenText)
    {
        ArgumentNullException.ThrowIfNull(state);
        return new PlaybackRequest(
            spokenText,
            state.VoiceId,
            state.Rate,
            state.Volume,
            Pitch: 1.0,
            Culture: null,
            MaxFragmentLength: 900,
            PrefetchFragments: 2);
    }

    /// <summary>
    /// Reproduce en primer plano. Ctrl+C se captura: cancela esta lectura (el
    /// programa termina por su flujo normal, no por la señal) sin afectar a
    /// otras cancelaciones que lleguen por <paramref name="ct"/>.
    /// </summary>
    public async Task<PlaybackResult> PlayAsync(PlaybackRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true; // el programa debe terminar por su propio flujo, no por el SIGINT
            try { cancel.Cancel(); }
            catch (ObjectDisposedException) { /* cierre concurrente de la lectura */ }
        };
        Console.CancelKeyPress += onCancel;
        try
        {
            return await _session.PlayAsync(request, cancel.Token).ConfigureAwait(false);
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    /// <summary>Lectura en segundo plano: un fallo se informa pero no tumba el bucle.</summary>
    public async Task PlayInteractiveAsync(PlaybackRequest request, CancellationToken ct = default)
    {
        try
        {
            await PlayAsync(request, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _console.Error.WriteLine($"Error de reproducción: {UserFacingErrors.Describe(ex)}");
        }
    }

    /// <summary>
    /// Arranca la lectura en segundo plano para que el bucle siga aceptando
    /// comandos. Devuelve false si ya hay una lectura en curso.
    /// </summary>
    public bool TryStartBackground(PlaybackRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_coordinator.TryStart(token => PlayInteractiveAsync(request, token)))
            return false;

        _console.WriteLine("Reproduciendo en segundo plano. Usa 'pausa', 'reanudar', 'detener' o 'estado'.");
        return true;
    }

    public async Task PauseAsync()
    {
        if (_playback.State is PlaybackState.Playing or PlaybackState.Buffering or PlaybackState.Preparing)
        {
            await _playback.PauseAsync().ConfigureAwait(false);
            _console.WriteLine("Pausa solicitada (se aplica al terminar el fragmento actual).");
        }
        else
        {
            _console.WriteLine("No hay una lectura en curso.");
        }
    }

    public async Task ResumeAsync()
    {
        if (_playback.State == PlaybackState.Paused)
        {
            await _playback.ResumeAsync().ConfigureAwait(false);
            _console.WriteLine("Lectura reanudada.");
        }
        else
        {
            _console.WriteLine("La lectura no está en pausa.");
        }
    }

    /// <summary>Detiene la lectura en curso (si la hay) y espera a que termine.</summary>
    public async Task StopAsync()
    {
        if (!_coordinator.IsBusy)
        {
            _console.WriteLine("No hay una lectura en curso.");
            return;
        }

        await StopAndWaitAsync().ConfigureAwait(false);
        _console.WriteLine("Lectura detenida.");
    }

    /// <summary>
    /// Solicita la parada y espera a la lectura en curso. Propaga la excepción
    /// real de la tarea de reproducción si falló, en vez de silenciarla.
    /// </summary>
    public async Task StopAndWaitAsync()
    {
        await _coordinator.StopAsync(() => _playback.StopAsync()).ConfigureAwait(false);
        await _coordinator.WaitAsync().ConfigureAwait(false);
    }

    public void ShowStatus() =>
        _console.WriteLine(CliStatusFormatter.Format(_playback.CurrentStatus));
}
