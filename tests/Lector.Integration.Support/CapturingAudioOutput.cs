using Lector.Core.Abstractions;

namespace Lector.Integration.Support;

/// <summary>
/// Salida de audio en memoria para las pruebas de integración de clase A
/// (sin hardware de audio). Sustituye únicamente el extremo ligado al sistema
/// operativo (el dispositivo de salida): el motor, el segmentador, el coordinador
/// y el proveedor sintético son los reales. Captura y analiza cada fragmento que
/// el motor entrega y permite sincronizar pausa/salto/cancelación mediante TCS,
/// sin esperas arbitrarias.
/// </summary>
public sealed class CapturingAudioOutput : IAudioOutput
{
    private readonly object _sync = new();
    private readonly List<CapturedPlay> _plays = new();
    private readonly List<byte[]> _completedBuffers = new();
    private readonly List<(int Target, TaskCompletionSource Completion)> _countWaiters = new();
    private readonly List<(int Target, TaskCompletionSource Completion)> _playWaiters = new();
    private CancellationTokenSource? _activePlayCancel;
    private TimeSpan _position;
    private TimeSpan _duration;
    private int _activePlays;
    private bool _paused;
    private int _playCalls;
    private int _completedCount;
    private int _pauseCalls;
    private int _resumeCalls;
    private int _stopCalls;
    private int _disposed;

    /// <summary>
    /// Si se asigna, reemplaza la finalización inmediata de PlayAsync. El manejador
    /// recibe el WAV y el token de la sesión: debe respetar el token (WaitAsync)
    /// para que StopAsync/cancelación se propaguen sin esperas fijas.
    /// </summary>
    public Func<byte[], int, CancellationToken, Task>? PlayHandler { get; set; }

    public int PlayCalls => Volatile.Read(ref _playCalls);
    public int CompletedCount => Volatile.Read(ref _completedCount);
    public int PauseCalls => Volatile.Read(ref _pauseCalls);
    public int ResumeCalls => Volatile.Read(ref _resumeCalls);
    public int StopCalls => Volatile.Read(ref _stopCalls);

    public IReadOnlyList<CapturedPlay> Plays
    {
        get { lock (_sync) return _plays.ToArray(); }
    }

    public IReadOnlyList<byte[]> CompletedBuffers
    {
        get { lock (_sync) return _completedBuffers.ToArray(); }
    }

    /// <summary>Espera a que se hayan completado al menos <paramref name="count"/> reproducciones.</summary>
    public Task WaitForCompletedCountAsync(int count, TimeSpan? timeout = null)
    {
        Task task;
        lock (_sync)
        {
            if (_completedCount >= count)
                return Task.CompletedTask;
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _countWaiters.Add((count, tcs));
            task = tcs.Task;
        }

        return WithTimeoutAsync(task, timeout ?? TimeSpan.FromSeconds(15),
            $"No se completaron {count} reproducciones (completadas: {CompletedCount}).");
    }

    /// <summary>Espera a que se hayan iniciado al menos <paramref name="count"/> reproducciones.</summary>
    public Task WaitForPlayCallsAsync(int count, TimeSpan? timeout = null)
    {
        Task task;
        lock (_sync)
        {
            if (_playCalls >= count)
                return Task.CompletedTask;
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _playWaiters.Add((count, tcs));
            task = tcs.Task;
        }

        return WithTimeoutAsync(task, timeout ?? TimeSpan.FromSeconds(15),
            $"No se iniciaron {count} reproducciones (iniciadas: {PlayCalls}).");
    }

    private async Task WithTimeoutAsync(Task task, TimeSpan timeout, string message)
    {
        try
        {
            await task.WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException(message);
        }
    }

    public bool IsPlaying
    {
        get { lock (_sync) return _activePlays > 0 && !_paused; }
    }

    public TimeSpan Position
    {
        get { lock (_sync) return _position; }
    }

    public TimeSpan Duration
    {
        get { lock (_sync) return _duration; }
    }

    public bool IsPaused
    {
        get { lock (_sync) return _paused; }
    }

    public async Task PlayAsync(Stream audio, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(audio);
        using var copy = new MemoryStream();
        await audio.CopyToAsync(copy, ct).ConfigureAwait(false);
        var bytes = copy.ToArray();

        WavAudio? analyzed = null;
        if (WavSignalAnalyzer.TryParse(bytes, out var parsed, out _))
            analyzed = WavSignalAnalyzer.AnalyzeParsed(parsed!);

        var index = Interlocked.Increment(ref _playCalls) - 1;
        var play = new CapturedPlay(index, bytes, analyzed);
        lock (_sync)
        {
            _plays.Add(play);
            _activePlays++;
            _duration = analyzed?.Duration ?? TimeSpan.Zero;
            _position = analyzed is null ? TimeSpan.Zero : TimeSpan.FromTicks(analyzed.Duration.Ticks / 2);
            _paused = false;
            _activePlayCancel = new CancellationTokenSource();
        }

        CompleteWaiters(_playWaiters, _playCalls);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _activePlayCancel.Token);
        try
        {
            if (PlayHandler is { } handler)
                await handler(bytes, index, linked.Token).ConfigureAwait(false);

            linked.Token.ThrowIfCancellationRequested();
            lock (_sync)
            {
                _completedBuffers.Add(bytes);
                _position = analyzed?.Duration ?? TimeSpan.Zero;
            }

            Interlocked.Increment(ref _completedCount);
            CompleteWaiters(_countWaiters, _completedCount);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            throw new OperationCanceledException(linked.Token);
        }
        finally
        {
            lock (_sync)
            {
                _activePlays = Math.Max(0, _activePlays - 1);
                if (_activePlays == 0)
                {
                    _position = _duration;
                    _paused = false;
                }

                _activePlayCancel = null;
            }
        }
    }

    public Task PauseAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _pauseCalls);
        lock (_sync)
        {
            // Pausa diferida como los adaptadores reales: solo marca pausa real
            // si hay un fragmento en curso.
            if (_activePlays > 0)
                _paused = true;
        }

        return Task.CompletedTask;
    }

    public Task ResumeAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _resumeCalls);
        lock (_sync)
        {
            if (_paused)
            {
                _paused = false;
                _position = _duration;
            }
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        Interlocked.Increment(ref _stopCalls);
        if (Volatile.Read(ref _disposed) != 0)
            return Task.CompletedTask;

        CancellationTokenSource? active;
        lock (_sync)
        {
            _paused = false;
            active = _activePlayCancel;
        }

        try { active?.Cancel(); }
        catch (ObjectDisposedException) { }
        return Task.CompletedTask;
    }

    private void CompleteWaiters(List<(int Target, TaskCompletionSource Completion)> waiters, int current)
    {
        List<TaskCompletionSource>? ready = null;
        lock (_sync)
        {
            for (var i = waiters.Count - 1; i >= 0; i--)
            {
                if (waiters[i].Target > current)
                    continue;
                (ready ??= new()).Add(waiters[i].Completion);
                waiters.RemoveAt(i);
            }
        }

        if (ready is null)
            return;
        foreach (var completion in ready)
            completion.TrySetResult();
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return ValueTask.CompletedTask;
        return new ValueTask(StopAsync());
    }
}

/// <summary>Fragmento entregado por el motor a <see cref="CapturingAudioOutput"/>.</summary>
public sealed record CapturedPlay(int Index, byte[] Bytes, WavAudio? Analysis);
