using Lector.Core.Abstractions;
using Lector.Shared.Enums;
using Lector.Shared.Models;

namespace Lector.Integration.Support;

/// <summary>
/// Observa un <see cref="ISpeechPlaybackEngine"/> real: registra cada estado y error
/// y permite esperar por una condición sin sondeos ni esperas fijas. La suscripción
/// se hace al construir, de modo que ningún evento temprano se pierde.
/// </summary>
public sealed class StatusRecorder : IDisposable
{
    private readonly ISpeechPlaybackEngine _engine;
    private readonly object _sync = new();
    private readonly List<PlaybackStatus> _statuses = new();
    private readonly List<SpeechError> _errors = new();
    private readonly List<Waiter> _waiters = new();
    private bool _disposed;

    public StatusRecorder(ISpeechPlaybackEngine engine)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _engine.StatusChanged += OnStatus;
        _engine.ErrorOccurred += OnError;
    }

    public IReadOnlyList<PlaybackStatus> Statuses
    {
        get { lock (_sync) return _statuses.ToArray(); }
    }

    public IReadOnlyList<SpeechError> Errors
    {
        get { lock (_sync) return _errors.ToArray(); }
    }

    public PlaybackStatus? Last
    {
        get { lock (_sync) return _statuses.Count == 0 ? null : _statuses[^1]; }
    }

    /// <summary>
    /// Espera un estado que cumpla el predicado. Si ya existe uno registrado que
    /// cumpla (con generación &gt;= <paramref name="minGeneration"/>), lo devuelve de
    /// inmediato. El tiempo límite es solo una cota de seguridad, no una espera fija.
    /// </summary>
    public Task<PlaybackStatus> WaitForAsync(Func<PlaybackStatus, bool> predicate,
        TimeSpan? timeout = null, long? minGeneration = null)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        TaskCompletionSource<PlaybackStatus> tcs;
        lock (_sync)
        {
            foreach (var status in _statuses)
            {
                if ((minGeneration is null || status.SessionGeneration >= minGeneration) && predicate(status))
                    return Task.FromResult(status);
            }

            tcs = new TaskCompletionSource<PlaybackStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add(new Waiter(predicate, minGeneration, tcs));
        }

        return CompleteWithTimeoutAsync(tcs, predicate, timeout ?? TimeSpan.FromSeconds(30));
    }

    /// <summary>
    /// Espera un estado que llegue <em>después</em> de esta llamada, ignorando el
    /// historial previo. Se usa para distinguir un Playing nuevo de uno anterior
    /// a una pausa o reanudación.
    /// </summary>
    public Task<PlaybackStatus> WaitForNextAsync(Func<PlaybackStatus, bool> predicate,
        TimeSpan? timeout = null, long? minGeneration = null)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        TaskCompletionSource<PlaybackStatus> tcs;
        lock (_sync)
        {
            tcs = new TaskCompletionSource<PlaybackStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add(new Waiter(predicate, minGeneration, tcs));
        }

        return CompleteWithTimeoutAsync(tcs, predicate, timeout ?? TimeSpan.FromSeconds(30));
    }

    public Task<PlaybackStatus> WaitForNextStateAsync(PlaybackState state, TimeSpan? timeout = null,
        long? minGeneration = null) =>
        WaitForNextAsync(status => status.State == state, timeout, minGeneration);

    public Task<PlaybackStatus> WaitForStateAsync(PlaybackState state, TimeSpan? timeout = null,
        long? minGeneration = null) =>
        WaitForAsync(status => status.State == state, timeout, minGeneration);

    /// <summary>Espera un estado terminal (Completed, Stopped, Failed, Error o Idle).</summary>
    public Task<PlaybackStatus> WaitForTerminalAsync(TimeSpan? timeout = null, long? minGeneration = null) =>
        WaitForAsync(IsTerminal, timeout, minGeneration);

    /// <summary>Espera un estado terminal concreto (Completed o Stopped, por ejemplo).</summary>
    public Task<PlaybackStatus> WaitForTerminalAsync(PlaybackState terminal, TimeSpan? timeout = null,
        long? minGeneration = null) =>
        WaitForAsync(status => status.State == terminal, timeout, minGeneration);

    public static bool IsTerminal(PlaybackStatus status) =>
        status.State is PlaybackState.Completed or PlaybackState.Stopped or PlaybackState.Failed
            or PlaybackState.Error or PlaybackState.Idle;

    public string Describe(string? predicateDescription = null)
    {
        lock (_sync)
        {
            var states = string.Join(" -> ", _statuses.Select(s =>
                $"{s.SessionGeneration}:{s.State}[{s.CurrentFragment}/{s.TotalFragments}]"));
            var errors = _errors.Count == 0
                ? "sin errores"
                : string.Join(" | ", _errors.Select(e => $"{e.EngineId}: {e.Message}"));
            return $"Historial: {states}. Errores: {errors}." +
                   (predicateDescription is null ? string.Empty : $" Se esperaba: {predicateDescription}.");
        }
    }

    private async Task<PlaybackStatus> CompleteWithTimeoutAsync(TaskCompletionSource<PlaybackStatus> tcs,
        Func<PlaybackStatus, bool> predicate, TimeSpan timeout)
    {
        try
        {
            return await tcs.Task.WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            lock (_sync)
                _waiters.RemoveAll(w => ReferenceEquals(w.Completion, tcs));
            throw new TimeoutException($"No llegó el estado esperado en {timeout}. {Describe()}");
        }
    }

    private void OnStatus(object? sender, PlaybackStatus status)
    {
        List<TaskCompletionSource<PlaybackStatus>>? completions = null;
        lock (_sync)
        {
            _statuses.Add(status);
            for (var i = _waiters.Count - 1; i >= 0; i--)
            {
                var waiter = _waiters[i];
                if (waiter.MinGeneration is long min && status.SessionGeneration < min)
                    continue;
                if (!waiter.Predicate(status))
                    continue;
                _waiters.RemoveAt(i);
                (completions ??= new()).Add(waiter.Completion);
            }
        }

        if (completions is null)
            return;
        foreach (var completion in completions)
            completion.TrySetResult(status);
    }

    private void OnError(object? sender, SpeechError error)
    {
        lock (_sync)
            _errors.Add(error);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _engine.StatusChanged -= OnStatus;
        _engine.ErrorOccurred -= OnError;
        lock (_sync)
        {
            foreach (var waiter in _waiters)
                waiter.Completion.TrySetCanceled();
            _waiters.Clear();
        }
    }

    private sealed record Waiter(Func<PlaybackStatus, bool> Predicate, long? MinGeneration,
        TaskCompletionSource<PlaybackStatus> Completion);
}
