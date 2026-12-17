using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

public class SegmenterAndPlaybackTests
{
    [Fact]
    public void Segmenter_NeverSplitsWords()
    {
        var segmenter = new LinguisticSegmenter();
        var text = string.Join(" ", Enumerable.Repeat("palabra", 300));
        var segments = segmenter.Segment(text, 60);

        Assert.All(segments, s =>
        {
            Assert.True(s.StartIndex >= 0);
            // Ningún fragmento debe contener una palabra parcial.
            Assert.All(s.Text.Split(' '), word => Assert.Equal("palabra", word));
        });
    }

    [Fact]
    public void Segmenter_CoversWholeText()
    {
        var segmenter = new LinguisticSegmenter();
        var text = "Primera oración. Segunda oración, con cláusula; y más texto final.";
        var segments = segmenter.Segment(text, 20);
        Assert.Equal(text.Replace(" ", ""), string.Concat(segments.Select(s => s.Text.Replace(" ", ""))));
    }

    [Theory]
    [InlineData("Esta es una frase larguísima que menciona al Dr. García y sigue.")]
    [InlineData("Se usan muchas abreviaturas en el texto, p. ej. esta frase que continúa aquí.")]
    public void Segmenter_DoesNotPreferCutAfterAbbreviation(string text)
    {
        var segmenter = new LinguisticSegmenter();
        var segments = segmenter.Segment(text, 60);

        Assert.True(segments.Count > 1, "El texto debía superar el límite y partirse.");
        // Un punto de abreviatura no es fin de oración: no debe ser el corte elegido.
        Assert.DoesNotContain(segments, s =>
            s.Text.EndsWith("Dr.", StringComparison.Ordinal) ||
            s.Text.EndsWith("p.", StringComparison.Ordinal) ||
            s.Text.EndsWith("ej.", StringComparison.Ordinal));
        // Cubre todo el texto: ningún carácter se pierde al no cortar ahí.
        Assert.Equal(text.Replace(" ", ""), string.Concat(segments.Select(s => s.Text.Replace(" ", ""))));
    }

    [Fact]
    public void Segmenter_SplitsOverlongWordAndRejoinsItWithoutSpaces()
    {
        var segmenter = new LinguisticSegmenter();
        var word = new string('a', 150);

        var segments = segmenter.Segment(word, 60);

        Assert.True(segments.Count > 1, "La palabra excedía maxLength y debió partirse.");
        Assert.All(segments, s => Assert.True(s.Text.Length <= 60,
            $"Fragmento de {s.Text.Length} caracteres supera el límite de 60."));
        Assert.Equal(word, string.Concat(segments.Select(s => s.Text)));
    }

    [Fact]
    public void Segmenter_RespectsLimitWithWideWhitespaceRuns()
    {
        var segmenter = new LinguisticSegmenter();
        // Cada separación real son 30 espacios: contar 1 por separación dejaba
        // fragmentos muy por encima del límite del motor.
        var text = string.Join(new string(' ', 30), Enumerable.Repeat("palabra", 20));

        var segments = segmenter.Segment(text, 60);

        Assert.All(segments, s => Assert.True(s.Text.Length <= 60,
            $"Fragmento de {s.Text.Length} caracteres supera el límite de 60."));
        Assert.Equal(text.Replace(" ", "", StringComparison.Ordinal),
            string.Concat(segments.Select(s => s.Text.Replace(" ", "", StringComparison.Ordinal))));
    }

    [Fact]
    public async Task Playback_PlaysEveryFragmentWithSingleSynthesisTask()
    {
        var engine = new FakeSpeechEngine();
        var output = new FakeAudioOutput();
        var playback = new SpeechPlaybackEngine(engine, output);
        var events = new List<string>();
        playback.StatusChanged += (_, s) => events.Add($"STATE:{s.State}:{s.CurrentFragment}/{s.TotalFragments}");
        playback.ErrorOccurred += (_, e) => events.Add($"ERROR:{e.Message}");

        var text = string.Join(" ", Enumerable.Repeat("fragmento", 120));
        var expectedFragments = new LinguisticSegmenter().Segment(text, 60).Count;
        await playback.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: 60, PrefetchFragments: 2));
        await WaitForConditionAsync(() => output.Played.Count >= expectedFragments,
            $"Síntesis={engine.SynthesisCount}, reproducciones={output.Played.Count}, eventos={string.Join(" | ", events)}");

        Assert.True(engine.SynthesisCount == output.Played.Count,
            $"Síntesis={engine.SynthesisCount}, reproducciones={output.Played.Count}, eventos={string.Join(" | ", events)}");
        Assert.Equal(1, engine.MaxConcurrentSynthesis);
        await WaitForTerminalAsync(playback);
    }

    [Fact]
    public async Task Playback_PreservesFragmentOrderWithoutLossOrDuplication()
    {
        var engine = new FakeSpeechEngine();
        var output = new FakeAudioOutput();
        var playback = new SpeechPlaybackEngine(engine, output);
        var text = string.Join(" ", Enumerable.Range(1, 60).Select(i => $"frag{i}"));
        var expected = new LinguisticSegmenter().Segment(text, 60)
            .Select(s => "WAV:" + s.Text).ToArray();

        await playback.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: 60));
        await WaitForTerminalAsync(playback);

        Assert.Equal(expected, output.Played);
        Assert.Equal(expected.Length, output.Played.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task Playback_SynthesizesNextFragmentWhileCurrentIsPlaying()
    {
        var engine = new FakeSpeechEngine { SynthesisDelay = TimeSpan.FromMilliseconds(1) };
        var output = new FakeAudioOutput { PlayDelay = TimeSpan.FromMilliseconds(300) };
        var playback = new SpeechPlaybackEngine(engine, output);
        var text = string.Join(" ", Enumerable.Repeat("fragmento", 120));

        await playback.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: 60, PrefetchFragments: 2));
        await WaitForConditionAsync(() => output.Played.Count == 1, "No empezó el primer fragmento.");
        await WaitForConditionAsync(() => engine.SynthesisCount >= 2,
            $"No se pregeneró el siguiente fragmento mientras sonaba el actual (síntesis={engine.SynthesisCount}).");

        Assert.True(output.Played.Count <= 2, "Se avanzó de fragmento antes de tiempo.");
        await playback.StopAsync();
    }

    [Fact]
    public async Task Playback_RecoversFromSynthesisError()
    {
        var engine = new FakeSpeechEngine { FailuresRemaining = 1 };
        var output = new FakeAudioOutput();
        var playback = new SpeechPlaybackEngine(engine, output);

        await playback.PlayAsync(new PlaybackRequest("uno dos tres", MaxFragmentLength: 60));
        await WaitForTerminalAsync(playback);

        Assert.NotEmpty(output.Played);
        Assert.True(engine.SynthesisAttempts >= 2);
    }

    [Fact]
    public async Task Playback_ExhaustedRetriesEndInFailedNotCompleted()
    {
        var engine = new FakeSpeechEngine { FailuresRemaining = 3 };
        var output = new FakeAudioOutput();
        var playback = new SpeechPlaybackEngine(engine, output);
        var errors = new List<string>();
        playback.ErrorOccurred += (_, e) => errors.Add(e.Message);

        await playback.PlayAsync(new PlaybackRequest("uno dos tres", MaxFragmentLength: 60));
        await WaitForStateAsync(playback, PlaybackState.Error);

        Assert.Equal(3, engine.SynthesisAttempts);
        Assert.Contains(errors, e => e.Contains("Error al sintetizar el fragmento"));
        Assert.Equal(1, ((IPlaybackMetricsProvider)playback).CurrentMetrics.SkippedFragments);
        await playback.DisposeAsync();
    }

    [Fact]
    public async Task Playback_LogsSynthesisFailureToDiagnosticsSink()
    {
        var engine = new FakeSpeechEngine { FailuresRemaining = 3 };
        var output = new FakeAudioOutput();
        var sink = new RecordingSink();
        var playback = new SpeechPlaybackEngine(engine, output, diagnostics: sink);

        await playback.PlayAsync(new PlaybackRequest("uno dos tres", MaxFragmentLength: 60));
        await WaitForStateAsync(playback, PlaybackState.Error);

        Assert.Contains(sink.Entries,
            e => e.Level == DiagnosticLevel.Error && e.Message.Contains("Error al sintetizar el fragmento"));
        await playback.DisposeAsync();
    }

    [Fact]
    public async Task Playback_StopCancelsPromptly()
    {
        var engine = new FakeSpeechEngine();
        // Una reproducción de 200 ms por fragmento garantiza que la sesión sigue
        // activa al detener: con 20 ms la lectura podía terminar antes del Stop y
        // el estado final era Completed, no Stopped.
        var output = new FakeAudioOutput { PlayDelay = TimeSpan.FromMilliseconds(200) };
        var playback = new SpeechPlaybackEngine(engine, output);

        await playback.PlayAsync(new PlaybackRequest(string.Join(' ', Enumerable.Repeat("texto", 200))));
        await WaitForStateAsync(playback, PlaybackState.Playing);
        await WaitForConditionAsync(() => output.Played.Count >= 1, "No empezó la reproducción.");
        await playback.StopAsync();

        Assert.Equal(PlaybackState.Stopped, playback.State);
    }

    [Fact]
    public async Task Playback_DisposeDoesNotDisposeInjectedDependencies()
    {
        // El composition root (contenedor MAUI o CLI) es el único dueño del motor y
        // de la salida: el reproductor no debe liberarlos también (doble Dispose).
        var engine = new FakeSpeechEngine();
        var output = new FakeAudioOutput();
        var playback = new SpeechPlaybackEngine(engine, output);

        await playback.DisposeAsync();

        Assert.False(engine.IsDisposed);
        Assert.False(output.IsDisposed);
    }

    [Fact]
    public async Task DirectPlayback_DisposeDoesNotDisposeInjectedEngine()
    {
        var engine = new FakeSpeechEngine();
        var playback = new DirectSpeechPlaybackEngine(engine);

        await playback.DisposeAsync();

        Assert.False(engine.IsDisposed);
    }

    [Fact]
    public async Task DirectPlayback_PauseDoesNotRestartCurrentFragment()
    {
        var engine = new FakeSpeechEngine { SpeakDelay = TimeSpan.FromMilliseconds(30) };
        var playback = new DirectSpeechPlaybackEngine(engine);
        // Textos distintos por fragmento para poder detectar repeticiones reales.
        var text = string.Join(" ", Enumerable.Range(1, 60).Select(i => $"frag{i}"));
        var expected = new LinguisticSegmenter().Segment(text, 60).Count;

        await playback.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: 60));
        await WaitForConditionAsync(() => engine.SpokenTexts.Count >= 1, "No empezó la reproducción.");

        await playback.PauseAsync();
        Assert.Equal(PlaybackState.Paused, playback.State);

        await Task.Delay(20);
        await playback.ResumeAsync();
        await WaitForTerminalAsync(playback);

        lock (engine.SpokenTexts)
        {
            Assert.Equal(expected, engine.SpokenTexts.Count);
            Assert.Equal(expected, engine.SpokenTexts.Distinct().Count());
        }
    }

    [Fact]
    public async Task DirectPlayback_ConcurrentPlayCallsDoNotOverlap()
    {
        var engine = new FakeSpeechEngine { SpeakDelay = TimeSpan.FromMilliseconds(15) };
        var playback = new DirectSpeechPlaybackEngine(engine);
        var request = new PlaybackRequest(string.Join(' ', Enumerable.Repeat("frag", 20)),
            MaxFragmentLength: 60);

        await Task.WhenAll(playback.PlayAsync(request), playback.PlayAsync(request));
        await WaitForTerminalAsync(playback);

        Assert.Equal(1, engine.MaxConcurrentSpeak);
        await playback.DisposeAsync();
    }

    [Fact]
    public async Task DirectPlayback_ExhaustedRetriesEndInFailedNotCompleted()
    {
        var engine = new FakeSpeechEngine
        {
            SpeakFailuresRemaining = 3,
            SpeakDelay = TimeSpan.FromMilliseconds(1)
        };
        var playback = new DirectSpeechPlaybackEngine(engine);
        var errors = new List<string>();
        playback.ErrorOccurred += (_, e) => errors.Add(e.Message);

        await playback.PlayAsync(new PlaybackRequest("uno dos tres", MaxFragmentLength: 60));
        await WaitForStateAsync(playback, PlaybackState.Failed);

        Assert.Contains(errors, e => e.Contains("Error al reproducir el fragmento"));
        await playback.DisposeAsync();
    }

    [Fact]
    public async Task DirectPlayback_UnrelatedCancellationIsTerminalWithoutRetryButReported()
    {
        using var unrelated = new CancellationTokenSource();
        unrelated.Cancel();
        var engine = new FakeSpeechEngine
        {
            SpeakException = new OperationCanceledException("cancelación del motor", unrelated.Token)
        };
        var playback = new DirectSpeechPlaybackEngine(engine);
        var errors = new List<string>();
        playback.ErrorOccurred += (_, e) => errors.Add(e.Message);

        await playback.PlayAsync(new PlaybackRequest("uno dos tres"));
        await WaitForStateAsync(playback, PlaybackState.Failed);

        // Solo un intento: una cancelación ajena no se reintenta, pero ahora
        // se reporta en lugar de perder el fragmento en silencio.
        Assert.Single(engine.SpokenTexts);
        Assert.Single(errors);
        await playback.DisposeAsync();
    }

    [Fact]
    public async Task DirectPlayback_StopAndResumeConcurrently_NeverPublishesPlayingAfterStopped()
    {
        var engine = new FakeSpeechEngine { SpeakDelay = TimeSpan.FromMilliseconds(200) };
        var stopEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var playback = new DirectSpeechPlaybackEngine(engine);
        var states = new List<PlaybackState>();
        playback.StatusChanged += (_, s) => { lock (states) states.Add(s.State); };

        await playback.PlayAsync(new PlaybackRequest(
            string.Join(' ', Enumerable.Repeat("palabra", 40)), MaxFragmentLength: 60));
        await WaitForConditionAsync(() => engine.SpokenTexts.Count >= 1, "No empezó la reproducción.");

        // El hook se instala después del primer PlayAsync: ese arranque llama a
        // StopAsync internamente y, con OnStop ya puesto, el test quedaría
        // bloqueado esperando una liberación que solo ocurre más abajo.
        // A partir de aquí, StopAsync queda retenido justo después de pasar a
        // Stopping: es la ventana exacta en la que un Resume concurrente
        // publicaba Playing por error.
        engine.OnStop = () =>
        {
            stopEntered.TrySetResult();
            releaseStop.Task.GetAwaiter().GetResult();
        };

        await playback.PauseAsync();
        Assert.Equal(PlaybackState.Paused, playback.State);

        // Se lanza en el pool porque engine.Stop() bloquea a propósito hasta liberar la barrera.
        var stop = Task.Run(() => playback.StopAsync());
        await stopEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(PlaybackState.Stopping, playback.State);

        await playback.ResumeAsync();
        releaseStop.TrySetResult();
        await stop.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(PlaybackState.Stopped, playback.State);
        lock (states)
        {
            var stoppedAt = states.IndexOf(PlaybackState.Stopped);
            Assert.True(stoppedAt >= 0, $"Estados observados: {string.Join(",", states)}");
            Assert.DoesNotContain(states.Skip(stoppedAt + 1), state => state == PlaybackState.Playing);
        }
        await playback.DisposeAsync();
    }

    [Fact]
    public async Task Playback_StopIsAsynchronousAndPrompt()
    {
        var engine = new FakeSpeechEngine();
        var output = new FakeAudioOutput { PlayDelay = TimeSpan.FromMilliseconds(800) };
        var playback = new SpeechPlaybackEngine(engine, output);

        await playback.PlayAsync(new PlaybackRequest(string.Join(' ', Enumerable.Repeat("texto", 100))));
        await WaitForConditionAsync(() => output.Played.Count >= 1, "No empezó la reproducción.");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await playback.StopAsync();
        sw.Stop();

        Assert.Equal(PlaybackState.Stopped, playback.State);
        Assert.True(sw.ElapsedMilliseconds < 500,
            $"StopAsync tardó {sw.ElapsedMilliseconds} ms (esperado < 500 ms).");
    }

    [Fact]
    public async Task Playback_DisposesEverySynthesizedStreamIncludingPrefetched()
    {
        var engine = new FakeSpeechEngine { SynthesisDelay = TimeSpan.FromMilliseconds(5) };
        var output = new FakeAudioOutput { PlayDelay = TimeSpan.FromMilliseconds(60) };
        var playback = new SpeechPlaybackEngine(engine, output);
        var text = string.Join(" ", Enumerable.Repeat("fragmento", 120));

        await playback.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: 60, PrefetchFragments: 3));
        await WaitForConditionAsync(() => engine.SynthesisCount >= 4, "No se pregeneraron fragmentos.");
        await playback.StopAsync();
        await Task.Delay(50);

        Assert.True(engine.SynthesisCount > output.Played.Count,
            "La prueba requiere que existan fragmentos pregenerados no reproducidos.");
        Assert.Equal(engine.SynthesisCount, engine.DisposedStreams);
    }

    [Fact]
    public async Task Playback_ReportsPositionAndPauseResumeOnAudioOutput()
    {
        var engine = new FakeSpeechEngine();
        // Un fragmento lo bastante largo evita que termine antes de medir la pausa.
        var output = new FakeAudioOutput { PlayDelay = TimeSpan.FromMilliseconds(500) };
        var playback = new SpeechPlaybackEngine(engine, output);

        await playback.PlayAsync(new PlaybackRequest(string.Join(' ', Enumerable.Repeat("texto", 50))));
        await WaitForConditionAsync(() => playback.State == PlaybackState.Playing, "No pasó a Playing.");

        // Simula que la salida real avanzó hasta 250 ms dentro del fragmento.
        output.Position = TimeSpan.FromMilliseconds(250);
        await playback.PauseAsync();
        Assert.Equal(PlaybackState.Paused, playback.State);
        Assert.Equal(TimeSpan.FromMilliseconds(250), playback.CurrentStatus.Position);
        Assert.Equal(1, output.PauseCount);

        await playback.ResumeAsync();
        Assert.Equal(1, output.ResumeCount);
        await playback.StopAsync();
    }

    private static async Task WaitForConditionAsync(Func<bool> condition, string diagnostics)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            if (cts.IsCancellationRequested)
                throw new Xunit.Sdk.XunitException("La condición no se cumplió a tiempo. " + diagnostics);
            await Task.Delay(10, cts.Token);
        }
    }

    private static async Task WaitForStateAsync(ISpeechPlaybackEngine playback, PlaybackState state)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (playback.State != state)
        {
            cts.Token.ThrowIfCancellationRequested();
            await Task.Delay(10, cts.Token);
        }
    }

    /// <summary>El motor distingue finalización natural (Completed) de detención (Stopped).</summary>
    private static async Task WaitForTerminalAsync(ISpeechPlaybackEngine playback)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!PlaybackStateMachine.IsTerminal(playback.State))
        {
            cts.Token.ThrowIfCancellationRequested();
            await Task.Delay(10, cts.Token);
        }
    }

    private sealed class RecordingSink : IDiagnosticsSink
    {
        public List<(DiagnosticLevel Level, string Category, string Message)> Entries { get; } = new();

        public void Log(DiagnosticLevel level, string category, string message, Exception? exception = null)
        {
            lock (Entries) Entries.Add((level, category, message));
        }
    }

#pragma warning disable CS0067 // eventos exigidos por ISpeechEngine y no consumidos en la prueba
    private sealed class FakeSpeechEngine : ISpeechEngine
    {
        private int _concurrent;
        private int _concurrentSpeak;
        private int _synthesisCount;
        private int _synthesisAttempts;
        private int _disposedStreams;
        private int _disposed;
        public string Id => "fake";
        public string DisplayName => "Motor falso";
        public string Platform => "Prueba";
        public bool RequiresInternet => false;
        public string? CurrentVoiceId { get; private set; }
        public int SynthesisCount => _synthesisCount;
        public int SynthesisAttempts => _synthesisAttempts;
        public int DisposedStreams => _disposedStreams;
        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;
        public int MaxConcurrentSynthesis { get; private set; }
        public int MaxConcurrentSpeak { get; private set; }
        public int FailuresRemaining { get; set; }
        public int SpeakFailuresRemaining { get; set; }
        public Exception? SpeakException { get; set; }
        public TimeSpan SynthesisDelay { get; set; } = TimeSpan.FromMilliseconds(1);
        public TimeSpan SpeakDelay { get; set; } = TimeSpan.FromMilliseconds(1);
        public List<string> SpokenTexts { get; } = new();
        public Action? OnSpeakStarted { get; set; }
        public Action? OnStop { get; set; }

        public Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SpeechVoice>>(Array.Empty<SpeechVoice>());

        public Task SelectVoiceAsync(string voiceId, CancellationToken ct = default)
        {
            CurrentVoiceId = voiceId;
            return Task.CompletedTask;
        }

        public async Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default)
        {
            var current = Interlocked.Increment(ref _concurrent);
            MaxConcurrentSynthesis = Math.Max(MaxConcurrentSynthesis, current);
            try
            {
                Interlocked.Increment(ref _synthesisAttempts);
                if (FailuresRemaining > 0)
                {
                    FailuresRemaining--;
                    throw new InvalidOperationException("Fallo simulado del motor TTS.");
                }
                await Task.Delay(SynthesisDelay, ct);
                Interlocked.Increment(ref _synthesisCount);
                return new TrackingStream(
                    System.Text.Encoding.UTF8.GetBytes("WAV:" + request.Text),
                    () => Interlocked.Increment(ref _disposedStreams));
            }
            finally
            {
                Interlocked.Decrement(ref _concurrent);
            }
        }

        public async Task SpeakAsync(SpeechRequest request, CancellationToken ct = default)
        {
            var speaking = Interlocked.Increment(ref _concurrentSpeak);
            MaxConcurrentSpeak = Math.Max(MaxConcurrentSpeak, speaking);
            try
            {
                lock (SpokenTexts) SpokenTexts.Add(request.Text);
                if (SpeakException is not null)
                    throw SpeakException;
                if (SpeakFailuresRemaining > 0)
                {
                    SpeakFailuresRemaining--;
                    throw new InvalidOperationException("Fallo simulado de SAPI.");
                }
                OnSpeakStarted?.Invoke();
                await Task.Delay(SpeakDelay, ct);
            }
            finally
            {
                Interlocked.Decrement(ref _concurrentSpeak);
            }
        }
        public void SetRate(double rate) { }
        public void SetVolume(double volume) { }
        public void SetPitch(double pitch) { }
        public void Stop() => OnStop?.Invoke();
        public event EventHandler<SpeechProgress>? ProgressChanged;
        public event EventHandler<SpeechError>? ErrorOccurred;
        public ValueTask DisposeAsync()
        {
            Interlocked.Exchange(ref _disposed, 1);
            return ValueTask.CompletedTask;
        }
    }
#pragma warning restore CS0067

    private sealed class FakeAudioOutput : IAudioOutput
    {
        private int _disposed;
        public List<string> Played { get; } = new();
        public TimeSpan PlayDelay { get; set; } = TimeSpan.FromMilliseconds(1);
        public bool IsPlaying { get; private set; }
        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;
        public TimeSpan Position { get; set; }
        public TimeSpan Duration { get; set; } = TimeSpan.FromSeconds(1);
        public int PauseCount { get; private set; }
        public int ResumeCount { get; private set; }

        public async Task PlayAsync(Stream audio, CancellationToken ct = default)
        {
            IsPlaying = true;
            Position = TimeSpan.Zero;
            using var reader = new StreamReader(audio, leaveOpen: true);
            Played.Add(await reader.ReadToEndAsync(ct));
            await Task.Delay(PlayDelay, ct);
            Position = Duration;
            IsPlaying = false;
        }

        public Task PauseAsync(CancellationToken ct = default)
        {
            PauseCount++;
            IsPlaying = false;
            return Task.CompletedTask;
        }

        public Task ResumeAsync(CancellationToken ct = default)
        {
            ResumeCount++;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken ct = default)
        {
            IsPlaying = false;
            Position = TimeSpan.Zero;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Exchange(ref _disposed, 1);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TrackingStream : MemoryStream
    {
        private readonly Action _onDispose;

        public TrackingStream(byte[] buffer, Action onDispose) : base(buffer, writable: false)
        {
            _onDispose = onDispose;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _onDispose();
            base.Dispose(disposing);
        }
    }
}
