using System.Text;
using Lector.Core.Abstractions;
using Lector.Shared.Enums;
using Lector.Shared.Models;

namespace Lector.Core.Tests;

/// <summary>
/// Dobles deterministas para las pruebas de saltos y navegación. Las compuertas
/// son TaskCompletionSource/CancellationToken; los timeout amplios solo evitan que
/// un interbloqueo cuelgue la suite. Todo es simulado: ninguna prueba de este kit
/// describe audio en un dispositivo real.
/// </summary>
internal static class SkipTestKit
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
}

/// <summary>Recoge los estados publicados por el reproductor y permite esperar uno por predicado.</summary>
internal sealed class StatusRecorder : IDisposable
{
    private readonly object _sync = new();
    private readonly ISpeechPlaybackEngine _playback;
    private readonly List<PlaybackStatus> _statuses = new();
    private readonly List<(Func<PlaybackStatus, bool> Predicate, TaskCompletionSource<PlaybackStatus> Tcs)> _waiters = new();

    public StatusRecorder(ISpeechPlaybackEngine playback)
    {
        _playback = playback;
        playback.StatusChanged += OnStatus;
    }

    public void Dispose() => _playback.StatusChanged -= OnStatus;

    private void OnStatus(object? sender, PlaybackStatus status)
    {
        List<TaskCompletionSource<PlaybackStatus>>? notify = null;
        lock (_sync)
        {
            _statuses.Add(status);
            for (var i = _waiters.Count - 1; i >= 0; i--)
            {
                if (!_waiters[i].Predicate(status))
                    continue;
                (notify ??= new()).Add(_waiters[i].Tcs);
                _waiters.RemoveAt(i);
            }
        }
        if (notify is null)
            return;
        foreach (var tcs in notify)
            tcs.TrySetResult(status);
    }

    public PlaybackStatus[] Snapshot()
    {
        lock (_sync) return _statuses.ToArray();
    }

    public Task<PlaybackStatus> WaitAsync(Func<PlaybackStatus, bool> predicate, TimeSpan? timeout = null)
    {
        Task<PlaybackStatus> task;
        lock (_sync)
        {
            foreach (var status in _statuses)
            {
                if (predicate(status))
                    return Task.FromResult(status);
            }
            var tcs = new TaskCompletionSource<PlaybackStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add((predicate, tcs));
            task = tcs.Task;
        }
        return task.WaitAsync(timeout ?? SkipTestKit.Timeout);
    }

    public Task<PlaybackStatus> WaitForStateAsync(PlaybackState state, TimeSpan? timeout = null) =>
        WaitAsync(s => s.State == state, timeout);
}

/// <summary>
/// Segmentador guionado para pruebas: <c>|</c> separa fragmentos y <c>§</c> separa
/// párrafos. Cada fragmento conserva su rango exacto [StartIndex, StartIndex+Length)
/// dentro del texto hablado; los párrafos vacíos no existen como tokens.
/// </summary>
internal sealed class ParagraphSegmenter : ITextSegmenter
{
    public const char FragmentSeparator = '|';
    public const char ParagraphSeparator = '§';

    public IReadOnlyList<TextSegment> Segment(string text, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Array.Empty<TextSegment>();

        var items = new List<(string Text, int Start, int Length, int Paragraph)>();
        var paragraph = 0;
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            var end = i == text.Length;
            var current = end ? '\0' : text[i];
            if (!end && current != FragmentSeparator && current != ParagraphSeparator)
                continue;
            if (i > start)
                items.Add((text[start..i], start, i - start, paragraph));
            if (!end && current == ParagraphSeparator)
                paragraph++;
            start = i + 1;
        }

        if (items.Count == 0)
            return Array.Empty<TextSegment>();

        // Los separadores consecutivos sin fragmentos entre ellos no crean
        // párrafos vacíos: se comprimen igual que en LinguisticSegmenter.
        var compressed = new Dictionary<int, int>();
        foreach (var item in items)
        {
            if (!compressed.ContainsKey(item.Paragraph))
                compressed[item.Paragraph] = compressed.Count;
        }
        var paragraphCount = compressed.Count;
        return items.Select((item, index) => new TextSegment(
            item.Text, item.Start, item.Length, index, items.Count,
            compressed[item.Paragraph], paragraphCount)).ToArray();
    }
}

/// <summary>Segmentador mínimo anterior al contrato de párrafos: un fragmento por tramo separado por '|'.</summary>
internal sealed class LegacyPipeSegmenter : ITextSegmenter
{
    public IReadOnlyList<TextSegment> Segment(string text, int maxLength)
    {
        var parts = text.Split('|');
        var result = new List<TextSegment>(parts.Length);
        var start = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            result.Add(new TextSegment(parts[i], start, parts[i].Length, i, parts.Length));
            start += parts[i].Length + 1;
        }
        return result;
    }
}

/// <summary>Salida de audio simulada con compuerta por llamada y posición controlable.</summary>
internal sealed class GatedAudioOutput : IAudioOutput
{
    private readonly object _sync = new();
    private readonly List<string> _played = new();
    private readonly List<string> _completed = new();
    private readonly Dictionary<int, TaskCompletionSource> _started = new();
    private int _playCalls;
    private int _stopCalls;

    /// <summary>Compuerta opcional por (llamada, texto, token). Si no se fija, completa al instante.</summary>
    public Func<int, string, CancellationToken, Task>? PlayGate { get; set; }

    /// <summary>Fallo opcional por (llamada, texto) para simular errores de salida.</summary>
    public Func<int, string, Exception?>? PlayFailure { get; set; }

    /// <summary>Compuerta opcional para retener la pausa física (mantiene tomada la compuerta de sesión).</summary>
    public Func<CancellationToken, Task>? PauseGate { get; set; }

    public bool IsPlaying { get; private set; }
    public TimeSpan Position { get; set; }
    public TimeSpan Duration { get; set; } = TimeSpan.FromSeconds(1);

    public int PlayCalls { get { lock (_sync) return _playCalls; } }
    public int StopCalls { get { lock (_sync) return _stopCalls; } }

    public string[] PlayedSnapshot()
    {
        lock (_sync) return _played.ToArray();
    }

    public string[] CompletedSnapshot()
    {
        lock (_sync) return _completed.ToArray();
    }

    public Task WaitForPlayStartedAsync(int call, TimeSpan? timeout = null)
    {
        Task task;
        lock (_sync)
        {
            if (_playCalls >= call)
                return Task.CompletedTask;
            if (!_started.TryGetValue(call, out var tcs))
            {
                tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _started[call] = tcs;
            }
            task = tcs.Task;
        }
        return task.WaitAsync(timeout ?? SkipTestKit.Timeout);
    }

    public async Task PlayAsync(Stream audio, CancellationToken ct = default)
    {
        string text;
        using (var reader = new StreamReader(audio, Encoding.UTF8, leaveOpen: true))
            text = await reader.ReadToEndAsync(ct).ConfigureAwait(false);

        TaskCompletionSource? started;
        int call;
        lock (_sync)
        {
            call = ++_playCalls;
            _played.Add(text);
            IsPlaying = true;
            Position = TimeSpan.Zero;
            _started.Remove(call, out started);
        }
        started?.TrySetResult();

        try
        {
            if (PlayGate is { } gate)
                await gate(call, text, ct).ConfigureAwait(false);
            if (PlayFailure?.Invoke(call, text) is { } failure)
                throw failure;
            lock (_sync) _completed.Add(text);
        }
        finally
        {
            lock (_sync) IsPlaying = false;
        }
    }

    public async Task PauseAsync(CancellationToken ct = default)
    {
        if (PauseGate is { } gate)
            await gate(ct).ConfigureAwait(false);
        lock (_sync) IsPlaying = false;
    }

    public Task ResumeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_sync) IsPlaying = true;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        lock (_sync)
        {
            _stopCalls++;
            IsPlaying = false;
            Position = TimeSpan.Zero;
        }
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

#pragma warning disable CS0067 // eventos del contrato no consumidos por los dobles

/// <summary>
/// Motor de síntesis simulado con compuertas por texto/ocurrencia, registro de
/// llamadas con su token y trazabilidad de creación/liberación de streams.
/// </summary>
internal sealed class ScriptedSpeechEngine : ISpeechEngine
{
    public readonly record struct SynthCall(string Text, int Occurrence, CancellationToken Token);

    private readonly object _sync = new();
    private readonly List<SynthCall> _calls = new();
    private readonly List<(string Text, int Occurrence)> _created = new();
    private readonly List<string> _disposedTexts = new();
    private readonly List<(string Text, int Occurrence, TaskCompletionSource Tcs)> _startWaiters = new();
    private readonly List<(string Text, int Occurrence, TaskCompletionSource Tcs)> _createdWaiters = new();
    private int _disposed;
    private int _stopCalls;

    /// <summary>Compuerta opcional por (texto, ocurrencia, token) antes de crear el stream.</summary>
    public Func<string, int, CancellationToken, Task>? Gate { get; set; }

    /// <summary>Fallo opcional al aplicar la configuración (SetRate/SetVolume/SetPitch).</summary>
    public Action? OnSetRate { get; set; }

    public string Id { get; set; } = "scripted";
    public string DisplayName => "Motor simulado con compuertas";
    public string Platform => "Prueba simulada";
    public bool RequiresInternet => false;
    public string? SelectedVoice { get; private set; }
    public string? CurrentVoiceId => SelectedVoice;

    public int CreatedCount { get { lock (_sync) return _created.Count; } }
    public int DisposedCount => Volatile.Read(ref _disposed);
    public int StopCalls => Volatile.Read(ref _stopCalls);

    public SynthCall[] CallsSnapshot()
    {
        lock (_sync) return _calls.ToArray();
    }

    public string[] CreatedTextsSnapshot()
    {
        lock (_sync) return _created.Select(item => item.Text).ToArray();
    }

    public string[] DisposedTextsSnapshot()
    {
        lock (_sync) return _disposedTexts.ToArray();
    }

    public Task WaitForSynthesisStartAsync(string text, int occurrence = 1, TimeSpan? timeout = null)
    {
        Task task;
        lock (_sync)
        {
            if (_calls.Count(call => call.Text == text) >= occurrence)
                return Task.CompletedTask;
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _startWaiters.Add((text, occurrence, tcs));
            task = tcs.Task;
        }
        return task.WaitAsync(timeout ?? SkipTestKit.Timeout);
    }

    public Task WaitForStreamCreatedAsync(string text, int occurrence = 1, TimeSpan? timeout = null)
    {
        Task task;
        lock (_sync)
        {
            if (_created.Count(item => item.Text == text && item.Occurrence == occurrence) >= 1)
                return Task.CompletedTask;
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _createdWaiters.Add((text, occurrence, tcs));
            task = tcs.Task;
        }
        return task.WaitAsync(timeout ?? SkipTestKit.Timeout);
    }

    public async Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default)
    {
        int occurrence;
        List<TaskCompletionSource>? startWaiters = null;
        lock (_sync)
        {
            occurrence = 1;
            foreach (var call in _calls)
            {
                if (call.Text == request.Text)
                    occurrence++;
            }
            _calls.Add(new SynthCall(request.Text, occurrence, ct));
            for (var i = _startWaiters.Count - 1; i >= 0; i--)
            {
                var waiter = _startWaiters[i];
                if (waiter.Text != request.Text || waiter.Occurrence != occurrence)
                    continue;
                startWaiters ??= new List<TaskCompletionSource>();
                startWaiters.Add(waiter.Tcs);
                _startWaiters.RemoveAt(i);
            }
        }
        if (startWaiters is not null)
        {
            foreach (var tcs in startWaiters)
                tcs.TrySetResult();
        }

        if (Gate is { } gate)
            await gate(request.Text, occurrence, ct).ConfigureAwait(false);
        else
            ct.ThrowIfCancellationRequested();

        var text = request.Text;
        var stream = new SkipTrackingStream(Encoding.UTF8.GetBytes($"WAV:{text}"), () =>
        {
            Interlocked.Increment(ref _disposed);
            lock (_sync) _disposedTexts.Add(text);
        });

        List<TaskCompletionSource>? createdWaiters = null;
        lock (_sync)
        {
            _created.Add((text, occurrence));
            for (var i = _createdWaiters.Count - 1; i >= 0; i--)
            {
                var waiter = _createdWaiters[i];
                if (waiter.Text != text || waiter.Occurrence != occurrence)
                    continue;
                createdWaiters ??= new List<TaskCompletionSource>();
                createdWaiters.Add(waiter.Tcs);
                _createdWaiters.RemoveAt(i);
            }
        }
        if (createdWaiters is not null)
        {
            foreach (var tcs in createdWaiters)
                tcs.TrySetResult();
        }
        return stream;
    }

    public Task SpeakAsync(SpeechRequest request, CancellationToken ct = default) => Task.CompletedTask;

    public Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<SpeechVoice>>(Array.Empty<SpeechVoice>());

    public Task SelectVoiceAsync(string voiceId, CancellationToken ct = default)
    {
        SelectedVoice = voiceId;
        return Task.CompletedTask;
    }

    public void SetRate(double rate) => OnSetRate?.Invoke();
    public void SetVolume(double volume) { }
    public void SetPitch(double pitch) { }

    public void Stop() => Interlocked.Increment(ref _stopCalls);

    public event EventHandler<SpeechProgress>? ProgressChanged;
    public event EventHandler<SpeechError>? ErrorOccurred;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Motor directo simulado con compuertas por texto/ocurrencia y tokens observables.</summary>
internal sealed class ScriptedDirectEngine : ISpeechEngine
{
    public readonly record struct SpeakCall(string Text, int Occurrence, CancellationToken Token);

    private readonly object _sync = new();
    private readonly List<SpeakCall> _calls = new();
    private readonly List<SpeakCall> _completed = new();
    private readonly List<(string Text, int Occurrence, TaskCompletionSource Tcs)> _waiters = new();
    private int _stopCalls;

    public Func<string, int, CancellationToken, Task>? Gate { get; set; }

    /// <summary>Fallo opcional al aplicar la configuración (SetRate/SetVolume/SetPitch).</summary>
    public Action? OnSetRate { get; set; }

    public string Id => "scripted-direct";
    public string DisplayName => "Motor directo simulado con compuertas";
    public string Platform => "Prueba simulada";
    public bool RequiresInternet => false;
    public string? CurrentVoiceId => null;
    public int StopCalls => Volatile.Read(ref _stopCalls);

    public SpeakCall[] CallsSnapshot()
    {
        lock (_sync) return _calls.ToArray();
    }

    public SpeakCall[] CompletedSnapshot()
    {
        lock (_sync) return _completed.ToArray();
    }

    public Task WaitForSpeakStartAsync(string text, int occurrence = 1, TimeSpan? timeout = null)
    {
        Task task;
        lock (_sync)
        {
            if (_calls.Count(call => call.Text == text) >= occurrence)
                return Task.CompletedTask;
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add((text, occurrence, tcs));
            task = tcs.Task;
        }
        return task.WaitAsync(timeout ?? SkipTestKit.Timeout);
    }

    public async Task SpeakAsync(SpeechRequest request, CancellationToken ct = default)
    {
        int occurrence;
        List<TaskCompletionSource>? notify = null;
        lock (_sync)
        {
            occurrence = 1;
            foreach (var call in _calls)
            {
                if (call.Text == request.Text)
                    occurrence++;
            }
            _calls.Add(new SpeakCall(request.Text, occurrence, ct));
            for (var i = _waiters.Count - 1; i >= 0; i--)
            {
                var waiter = _waiters[i];
                if (waiter.Text != request.Text || waiter.Occurrence != occurrence)
                    continue;
                notify ??= new List<TaskCompletionSource>();
                notify.Add(waiter.Tcs);
                _waiters.RemoveAt(i);
            }
        }
        if (notify is not null)
        {
            foreach (var tcs in notify)
                tcs.TrySetResult();
        }

        if (Gate is { } gate)
            await gate(request.Text, occurrence, ct).ConfigureAwait(false);
        else
            ct.ThrowIfCancellationRequested();

        lock (_sync)
            _completed.Add(new SpeakCall(request.Text, occurrence, ct));
    }

    public Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default) =>
        Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes($"WAV:{request.Text}")));

    public Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<SpeechVoice>>(Array.Empty<SpeechVoice>());

    public Task SelectVoiceAsync(string voiceId, CancellationToken ct = default) => Task.CompletedTask;
    public void SetRate(double rate) => OnSetRate?.Invoke();
    public void SetVolume(double volume) { }
    public void SetPitch(double pitch) { }
    public void Stop() => Interlocked.Increment(ref _stopCalls);

    public event EventHandler<SpeechProgress>? ProgressChanged;
    public event EventHandler<SpeechError>? ErrorOccurred;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

#pragma warning restore CS0067

internal sealed class SkipTrackingStream : MemoryStream
{
    private readonly Action _onDispose;
    private int _disposed;

    public SkipTrackingStream(byte[] buffer, Action onDispose) : base(buffer, writable: false)
    {
        _onDispose = onDispose;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
            _onDispose();
        base.Dispose(disposing);
    }
}
