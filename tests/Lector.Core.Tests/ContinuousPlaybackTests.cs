using System.Diagnostics;
using System.Text;
using Lector.Core.Abstractions;
using Lector.Core.Audio;
using Lector.Core.Speech;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;
using Xunit.Abstractions;

namespace Lector.Core.Tests;

/// <summary>
/// Pruebas del motor continuo con reproductores y sintetizadores simulados. Validan la
/// lógica (orden, cola, generaciones, pausa, cancelación, métricas); no sustituyen a las
/// pruebas acústicas en dispositivo descritas en la documentación.
/// </summary>
public class ContinuousPlaybackTests
{
    private readonly ITestOutputHelper _output;

    public ContinuousPlaybackTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void StateMachine_RejectsInvalidAndStaleTransitions()
    {
        var machine = new PlaybackStateMachine();
        Assert.Equal(PlaybackState.Idle, machine.State);

        Assert.True(machine.TryBegin(out var generation));
        Assert.Equal(PlaybackState.Initializing, machine.State);
        Assert.False(machine.TryBegin(out _), "No deben coexistir dos lecturas.");

        Assert.True(machine.TryTransition(generation, PlaybackState.Buffering));
        Assert.True(machine.TryTransition(generation, PlaybackState.Playing));
        Assert.False(machine.TryTransition(generation - 1, PlaybackState.Paused), "Una generación antigua no debe cambiar el estado.");
        Assert.True(machine.TryTransition(generation, PlaybackState.Paused));
        Assert.False(machine.TryTransition(generation, PlaybackState.Completed), "Paused -> Completed no es válida.");
        Assert.True(machine.TryTransition(generation, PlaybackState.Stopping));
        Assert.True(machine.TryTransition(generation, PlaybackState.Stopped));

        Assert.True(machine.TryBegin(out var next));
        Assert.True(next > generation);
        Assert.False(machine.TryTransition(generation, PlaybackState.Playing), "Evento tardío de la lectura anterior.");
    }

    [Fact]
    public void StateMachine_TreatsFailedAndErrorAsTheSameTerminalFailure()
    {
        foreach (var failure in new[] { PlaybackState.Failed, PlaybackState.Error })
        {
            Assert.True(PlaybackStateMachine.IsFailure(failure), $"{failure} debe ser un fallo.");
            Assert.True(PlaybackStateMachine.IsTerminal(failure), $"{failure} debe ser terminal.");
            Assert.True(PlaybackStateMachine.IsIdleOrTerminal(failure), $"{failure} debe permitir una sesión nueva.");
            Assert.False(PlaybackStateMachine.IsActive(failure), $"{failure} no debe estar activo.");
        }

        Assert.False(PlaybackStateMachine.IsFailure(PlaybackState.Completed));
        Assert.False(PlaybackStateMachine.IsFailure(PlaybackState.Stopped));
    }

    [Fact]
    public void AdaptivePrefetch_IncreasesTargetWhenSynthesisIsTheBottleneck()
    {
        var controller = new AdaptivePrefetchController(2, 1, 8);
        Assert.Equal(2, controller.Target);

        controller.RecordPlayback(TimeSpan.FromMilliseconds(100));
        controller.RecordSynthesis(TimeSpan.FromMilliseconds(500));

        Assert.True(controller.Target > 2, $"Objetivo={controller.Target}");
        Assert.True(controller.Target <= controller.MaxTarget);
    }

    [Fact]
    public void AdaptivePrefetch_DecreasesTargetWhenSynthesisIsFast()
    {
        var controller = new AdaptivePrefetchController(4, 1, 8);

        controller.RecordPlayback(TimeSpan.FromMilliseconds(500));
        controller.RecordSynthesis(TimeSpan.FromMilliseconds(50));

        Assert.Equal(1, controller.Target);
        controller.Reset();
        Assert.Equal(4, controller.Target);
    }

    [Fact]
    public async Task AdaptivePrefetch_WaitsAndWakesOnConsumption()
    {
        var controller = new AdaptivePrefetchController(1, 1, 4);
        using var cts = new CancellationTokenSource();
        var queued = 1;

        var waiting = controller.WaitForCapacityAsync(() => queued, cts.Token);
        Assert.False(waiting.IsCompleted, "Con la cola llena el productor debe esperar.");

        queued = 0;
        controller.OnFragmentConsumed();
        await waiting.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(waiting.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task Playback_CompletesOnlyAfterEveryFragmentAndEmptyQueue()
    {
        var engine = new ControlledSpeechEngine();
        var output = new ControlledAudioOutput();
        var playback = new SpeechPlaybackEngine(engine, output);
        var text = string.Join(' ', Enumerable.Range(1, 40).Select(i => $"frag{i}"));
        var expected = new LinguisticSegmenter().Segment(text, 60).Count;

        await playback.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: 60, PrefetchFragments: 2));
        await WaitForStateAsync(playback, PlaybackState.Completed);

        var metrics = ((IPlaybackMetricsProvider)playback).CurrentMetrics;
        Assert.Equal(expected, metrics.TotalFragments);
        Assert.Equal(expected, metrics.PlayedFragments);
        Assert.Equal(expected, metrics.SynthesizedFragments);
        Assert.Equal(0, metrics.SkippedFragments);
        Assert.True(metrics.PrefetchPeak > 0 && metrics.PrefetchPeak <= 3,
            $"Pico de cola={metrics.PrefetchPeak} (capacidad=3)");
        Assert.True(metrics.TimeToFirstFragment > TimeSpan.Zero);
        Assert.Equal(engine.DisposedStreams, engine.SynthesisCount);
    }

    [Fact]
    public async Task Playback_EmitsBufferingBeforeTheFirstFragment()
    {
        var engine = new ControlledSpeechEngine { SynthesisDelay = TimeSpan.FromMilliseconds(60) };
        var output = new ControlledAudioOutput { PlayDelay = TimeSpan.FromMilliseconds(1) };
        var playback = new SpeechPlaybackEngine(engine, output);
        var states = new List<PlaybackState>();
        playback.StatusChanged += (_, status) =>
        {
            lock (states) states.Add(status.State);
        };

        await playback.PlayAsync(new PlaybackRequest(
            string.Join(' ', Enumerable.Repeat("palabra", 60)), MaxFragmentLength: 60));
        await WaitForStateAsync(playback, PlaybackState.Completed);

        lock (states)
        {
            Assert.Contains(PlaybackState.Initializing, states);
            Assert.Contains(PlaybackState.Buffering, states);
            Assert.Contains(PlaybackState.Playing, states);
            Assert.DoesNotContain(PlaybackState.Stopping, states);
        }
    }

    [Fact]
    public async Task Playback_PauseAndResumePreserveOrderWithoutRepetitionOrLoss()
    {
        var engine = new ControlledSpeechEngine { SynthesisDelay = TimeSpan.FromMilliseconds(1) };
        var output = new ControlledAudioOutput { PlayDelay = TimeSpan.FromMilliseconds(12) };
        var playback = new SpeechPlaybackEngine(engine, output);
        var text = string.Join(' ', Enumerable.Range(1, 60).Select(i => $"frag{i}"));
        var expected = new LinguisticSegmenter().Segment(text, 60)
            .Select(s => "WAV:" + s.Text).ToArray();

        await playback.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: 60));
        await WaitForConditionAsync(() => output.PlayedCount >= 1, "No empezó la reproducción.");

        await playback.PauseAsync();
        Assert.Equal(PlaybackState.Paused, playback.State);
        var countAtPause = output.PlayedCount;
        await Task.Delay(40);
        Assert.True(output.PlayedCount == countAtPause, "El audio no debe avanzar mientras está en pausa.");

        await playback.ResumeAsync();
        await WaitForStateAsync(playback, PlaybackState.Completed);

        Assert.Equal(expected, output.PlayedSnapshot());
        Assert.Equal(expected.Length, output.PlayedSnapshot().Distinct(StringComparer.Ordinal).Count());
        Assert.True(output.PauseCount >= 1 && output.ResumeCount >= 1);
    }

    [Fact]
    public async Task Playback_PauseFailureKeepsPlayingAndDoesNotBlockThePipeline()
    {
        var engine = new ControlledSpeechEngine { SynthesisDelay = TimeSpan.FromMilliseconds(1) };
        var output = new ControlledAudioOutput
        {
            PlayDelay = TimeSpan.FromMilliseconds(10),
            FailPause = true
        };
        var playback = new SpeechPlaybackEngine(engine, output);
        var text = string.Join(' ', Enumerable.Range(1, 80).Select(i => $"frag{i}"));

        await playback.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: 60));
        await WaitForConditionAsync(
            () => playback.State == PlaybackState.Playing && output.PlayedCount >= 1,
            "No empezó la reproducción.");

        await playback.PauseAsync();

        Assert.Equal(PlaybackState.Playing, playback.State);
        await WaitForStateAsync(playback, PlaybackState.Completed);
    }

    [Fact]
    public async Task Playback_ResumeFailureKeepsPausedState()
    {
        var engine = new ControlledSpeechEngine { SynthesisDelay = TimeSpan.FromMilliseconds(1) };
        var output = new ControlledAudioOutput
        {
            PlayDelay = TimeSpan.FromMilliseconds(10),
            FailResume = true
        };
        var playback = new SpeechPlaybackEngine(engine, output);
        var text = string.Join(' ', Enumerable.Range(1, 80).Select(i => $"frag{i}"));

        await playback.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: 60));
        await WaitForConditionAsync(
            () => playback.State == PlaybackState.Playing && output.PlayedCount >= 1,
            "No empezó la reproducción.");

        await playback.PauseAsync();
        Assert.Equal(PlaybackState.Paused, playback.State);

        await playback.ResumeAsync();
        Assert.Equal(PlaybackState.Paused, playback.State);

        await playback.StopAsync();
    }

    [Fact]
    public async Task Playback_StopCancelsSynthesisAndReleasesEveryPrefetchedStream()
    {
        var engine = new ControlledSpeechEngine { SynthesisDelay = TimeSpan.FromMilliseconds(2) };
        var output = new ControlledAudioOutput { PlayDelay = TimeSpan.FromMilliseconds(120) };
        var playback = new SpeechPlaybackEngine(engine, output);

        await playback.PlayAsync(new PlaybackRequest(
            string.Join(' ', Enumerable.Repeat("fragmento", 200)), MaxFragmentLength: 60, PrefetchFragments: 3));
        await WaitForConditionAsync(() => engine.SynthesisCount >= 4, "No se pregeneraron fragmentos.");

        var stopwatch = Stopwatch.StartNew();
        await playback.StopAsync();
        stopwatch.Stop();

        Assert.Equal(PlaybackState.Stopped, playback.State);
        Assert.True(stopwatch.ElapsedMilliseconds < 500, $"Stop tardó {stopwatch.ElapsedMilliseconds} ms.");
        Assert.True(engine.StopCalls >= 1, "Debe cancelarse también la síntesis nativa.");
        Assert.Equal(engine.CreatedIds.Order(), engine.DisposedIds.Order());

        var metrics = ((IPlaybackMetricsProvider)playback).CurrentMetrics;
        Assert.True(metrics.StopResponseTime > TimeSpan.Zero);
    }

    [Fact]
    public async Task Playback_NewReadingNeverPlaysFragmentsFromThePreviousOne()
    {
        var engine = new ControlledSpeechEngine { SynthesisDelay = TimeSpan.FromMilliseconds(2) };
        var output = new ControlledAudioOutput { PlayDelay = TimeSpan.FromMilliseconds(60) };
        var playback = new SpeechPlaybackEngine(engine, output);

        await playback.PlayAsync(new PlaybackRequest(
            string.Join(' ', Enumerable.Repeat("textoAntiguo", 200)), MaxFragmentLength: 60));
        await WaitForConditionAsync(() => output.PlayedCount >= 1, "No empezó la lectura antigua.");
        await playback.StopAsync();
        var playedBefore = output.PlayedCount;

        await playback.PlayAsync(new PlaybackRequest(
            string.Join(' ', Enumerable.Repeat("textoNuevo", 200)), MaxFragmentLength: 60));
        await WaitForConditionAsync(() => output.PlayedCount > playedBefore, "No empezó la lectura nueva.");
        await playback.StopAsync();

        var played = output.PlayedSnapshot();
        Assert.All(played.Take(playedBefore), item => Assert.Contains("textoAntiguo", item));
        Assert.All(played.Skip(playedBefore), item => Assert.Contains("textoNuevo", item));
    }

    [Fact]
    public async Task Playback_ReportsOutputErrorsInsteadOfClaimingCleanCompletion()
    {
        var engine = new ControlledSpeechEngine();
        var output = new ControlledAudioOutput { FailPlayback = true };
        var playback = new SpeechPlaybackEngine(engine, output);
        var errors = new List<SpeechError>();
        playback.ErrorOccurred += (_, error) => { lock (errors) errors.Add(error); };

        await playback.PlayAsync(new PlaybackRequest("uno dos tres cuatro", MaxFragmentLength: 60));
        await WaitForStateAsync(playback, PlaybackState.Error);

        Assert.NotEmpty(errors);
        Assert.Contains(errors, error => error.Message.Contains("reproducir", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Playback_LongDocumentIsProcessedProgressivelyWithBoundedMemory()
    {
        var engine = new ControlledSpeechEngine { SynthesisDelay = TimeSpan.FromMilliseconds(1) };
        var output = new ControlledAudioOutput { PlayDelay = TimeSpan.FromMilliseconds(1) };
        var playback = new SpeechPlaybackEngine(engine, output);
        var text = string.Join(' ', Enumerable.Range(1, 800).Select(i => $"fragmento{i}"));
        var expected = new LinguisticSegmenter().Segment(text, 60).Count;

        await playback.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: 60, PrefetchFragments: 2));
        await WaitForStateAsync(playback, PlaybackState.Completed);

        var metrics = ((IPlaybackMetricsProvider)playback).CurrentMetrics;
        Assert.Equal(expected, metrics.PlayedFragments);
        Assert.Equal(expected, engine.SynthesisCount);
        Assert.Equal(expected, engine.DisposedStreams);
        Assert.True(metrics.PrefetchPeak <= 3, $"Pico={metrics.PrefetchPeak}");
        // ActiveAudioStreams = fragmentos en cola + el que suena. La capacidad
        // dura del canal es PrefetchFragments+1 = 3, así que el máximo real es 4;
        // el objetivo adaptativo puede subir del inicial 2 (el test fallaba de
        // forma intermitente asumiendo que nunca subía).
        Assert.True(metrics.ActiveAudioStreamsPeak <= 4, $"Pico de streams={metrics.ActiveAudioStreamsPeak}");
        Assert.True(metrics.ActiveAudioStreamsPeak <= metrics.PrefetchPeak + 1,
            $"Pico de streams={metrics.ActiveAudioStreamsPeak}, pico de prefetch={metrics.PrefetchPeak}");
        Assert.True(metrics.TotalSynthesisTime > TimeSpan.Zero);
    }

    [Fact]
    public void WavFormatInspector_ReadsHeaderWithoutMovingStream()
    {
        using var stream = new MemoryStream(ValidWav());
        Assert.True(WavFormatInspector.TryRead(stream, out var info));
        Assert.Equal(1, info.Channels);
        Assert.Equal(8000, info.SampleRate);
        Assert.Equal(16, info.BitsPerSample);
        Assert.Equal(0, stream.Position);

        using var notWav = new MemoryStream(Encoding.ASCII.GetBytes("no es wav"));
        Assert.False(WavFormatInspector.TryRead(notWav, out _));
        Assert.Equal(0, notWav.Position);
    }

    [Fact]
    public async Task TempAudioFileStream_TracksAndReleasesActiveInstances()
    {
        var baseline = TempAudioFileStream.ActiveCount;
        var baselineBytes = TempAudioFileStream.ActiveBytes;
        var path = Path.Combine(Path.GetTempPath(), $"lector-test-{Guid.NewGuid():N}.wav");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4 });

        var stream = new TempAudioFileStream(path);
        Assert.Equal(baseline + 1, TempAudioFileStream.ActiveCount);
        Assert.True(TempAudioFileStream.ActiveBytes >= baselineBytes + 4);

        await stream.DisposeAsync();
        Assert.Equal(baseline, TempAudioFileStream.ActiveCount);
        Assert.Equal(baselineBytes, TempAudioFileStream.ActiveBytes);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Playback_CallerCancellationStopsOutputAndReleasesEveryStream()
    {
        var engine = new ControlledSpeechEngine { SynthesisDelay = TimeSpan.FromMilliseconds(2) };
        var output = new ControlledAudioOutput { PlayDelay = TimeSpan.FromMilliseconds(200) };
        var playback = new SpeechPlaybackEngine(engine, output);
        using var cts = new CancellationTokenSource();

        await playback.PlayAsync(new PlaybackRequest(
            string.Join(' ', Enumerable.Repeat("fragmento", 200)), MaxFragmentLength: 60, PrefetchFragments: 3),
            cts.Token);
        await WaitForConditionAsync(() => output.PlayedCount >= 1, "No empezó la reproducción.");

        cts.Cancel();
        await WaitForStateAsync(playback, PlaybackState.Stopped);
        await WaitForConditionAsync(() => engine.DisposedStreams == engine.SynthesisCount,
            "La cancelación del llamador dejó streams sin liberar.");

        Assert.True(engine.StopCalls >= 1, "La cancelación del llamador debe detener la síntesis nativa.");
    }

    [Fact]
    public async Task Playback_ConcurrentPlayCallsKeepASingleProducerAndSession()
    {
        var engine = new ControlledSpeechEngine { SynthesisDelay = TimeSpan.FromMilliseconds(2) };
        var output = new ControlledAudioOutput { PlayDelay = TimeSpan.FromMilliseconds(5) };
        var playback = new SpeechPlaybackEngine(engine, output);

        var first = playback.PlayAsync(new PlaybackRequest(
            string.Join(' ', Enumerable.Repeat("primero", 120)), MaxFragmentLength: 60));
        var second = playback.PlayAsync(new PlaybackRequest(
            string.Join(' ', Enumerable.Repeat("segundo", 120)), MaxFragmentLength: 60));
        await Task.WhenAll(first, second);

        await WaitForStateAsync(playback, PlaybackState.Completed);

        Assert.Equal(1, engine.MaxConcurrentSynthesis);
        Assert.Contains(output.PlayedSnapshot(), item => item.Contains("segundo"));
        var metrics = ((IPlaybackMetricsProvider)playback).CurrentMetrics;
        Assert.Equal(2, metrics.Generation);
        Assert.Equal(metrics.PlayedFragments, metrics.TotalFragments);
    }

    [Fact]
    public async Task Playback_CanPauseWhileBufferingAndResume()
    {
        var engine = new ControlledSpeechEngine { SynthesisDelay = TimeSpan.FromMilliseconds(120) };
        var output = new ControlledAudioOutput { PlayDelay = TimeSpan.FromMilliseconds(1) };
        var playback = new SpeechPlaybackEngine(engine, output);

        await playback.PlayAsync(new PlaybackRequest(
            string.Join(' ', Enumerable.Repeat("palabra", 120)), MaxFragmentLength: 60));
        await WaitForConditionAsync(() => playback.State == PlaybackState.Buffering,
            "El motor no expuso el estado Buffering.");

        await playback.PauseAsync();
        Assert.Equal(PlaybackState.Paused, playback.State);

        await playback.ResumeAsync();
        await playback.StopAsync();
        Assert.Equal(PlaybackState.Stopped, playback.State);
    }

    [Fact]
    public async Task Playback_PausingOnLastFragmentStillCompletes()
    {
        var engine = new ControlledSpeechEngine();
        // Barrera determinista: la salida queda retenida justo después de registrar
        // el fragmento, de modo que la pausa se pide siempre mientras suena, sin
        // depender de sondear una ventana de tiempo real.
        var playing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePlay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var output = new ControlledAudioOutput
        {
            PlayDelay = TimeSpan.Zero,
            // El reproductor termina el fragmento en curso aunque la UI ya haya
            // marcado la pausa; la compuerta del motor es la que retiene al pipeline.
            BlockWhilePaused = false,
            OnPlayStarted = async () =>
            {
                playing.TrySetResult();
                await releasePlay.Task.ConfigureAwait(false);
            }
        };
        var playback = new SpeechPlaybackEngine(engine, output);

        // Un solo fragmento: la pausa llega mientras suena y no queda otro fragmento.
        await playback.PlayAsync(new PlaybackRequest("uno dos tres cuatro cinco", MaxFragmentLength: 900));
        await playing.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await playback.PauseAsync();
        Assert.Equal(PlaybackState.Paused, playback.State);

        releasePlay.TrySetResult();
        await WaitForStateAsync(playback, PlaybackState.Completed);
        Assert.Equal(1, ((IPlaybackMetricsProvider)playback).CurrentMetrics.PlayedFragments);
    }

    [Fact]
    public async Task ResumeAsync_WithCanceledToken_KeepsPausedUntilSuccessfulResume()
    {
        var engine = new ControlledSpeechEngine();
        var output = new ControlledAudioOutput
        {
            PlayDelay = TimeSpan.FromMilliseconds(20),
            // La salida no debe quedar esperando una reanudación real: solo se
            // comprueba el contrato de la compuerta cuando el resume se cancela.
            BlockWhilePaused = false
        };
        var playback = new SpeechPlaybackEngine(engine, output);
        using var cts = new CancellationTokenSource();

        // Varios fragmentos: la lectura no puede completarse mientras la pausa
        // siga vigente, así que el estado debe permanecer Paused de forma estable.
        var text = string.Join(' ', Enumerable.Repeat("palabra", 60));
        await playback.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: 60));
        await WaitForConditionAsync(() => output.PlayedCount >= 1, "No empezó la reproducción.");
        await playback.PauseAsync();
        Assert.Equal(PlaybackState.Paused, playback.State);

        cts.Cancel();
        // ThrowsAny: con la compuerta de sesión el token cancelado puede
        // materializarse como TaskCanceledException (subclase), que es lo que
        // los llamadores ya capturan como OperationCanceledException.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => playback.ResumeAsync(cts.Token));

        // Contrato F3: un resume cancelado NO abre la compuerta ni reanuda la
        // salida a medias; la sesión sigue Paused y admite un nuevo intento.
        Assert.Equal(PlaybackState.Paused, playback.State);

        await playback.ResumeAsync();
        await WaitForStateAsync(playback, PlaybackState.Completed);
        Assert.True(PlaybackStateMachine.IsTerminal(playback.State));
    }

    [Fact]
    public void StateMachine_TryFinishCompletesAtomicallyFromPaused()
    {
        var machine = new PlaybackStateMachine();
        Assert.True(machine.TryBegin(out var generation));
        Assert.True(machine.TryTransition(generation, PlaybackState.Buffering));
        Assert.True(machine.TryTransition(generation, PlaybackState.Playing));
        Assert.True(machine.TryTransition(generation, PlaybackState.Paused));

        // El cierre terminal desde Paused es atómico (sin paso por Playing) y
        // acotado por generación; la tabla de TryTransition no cambia.
        Assert.True(machine.TryFinish(generation, PlaybackState.Completed));
        Assert.Equal(PlaybackState.Completed, machine.State);
        Assert.False(machine.TryFinish(generation - 1, PlaybackState.Failed),
            "Una generación antigua no puede cerrar la sesión.");
        Assert.False(machine.TryFinish(generation, PlaybackState.Playing),
            "TryFinish solo acepta destinos terminales.");
    }

    [Fact]
    public async Task Playback_ThrowingStreamDisposeDoesNotLoseRemainingFragments()
    {
        var engine = new ControlledSpeechEngine
        {
            StreamFactory = text => new ThrowingDisposeStream(Encoding.UTF8.GetBytes($"WAV:{text}"))
        };
        var output = new ControlledAudioOutput { PlayDelay = TimeSpan.FromMilliseconds(1) };
        var playback = new SpeechPlaybackEngine(engine, output);
        var errors = new List<string>();
        playback.ErrorOccurred += (_, e) =>
        {
            lock (errors) errors.Add(e.Message);
        };
        var text = string.Join(' ', Enumerable.Range(1, 40).Select(i => $"frag{i}"));
        var expected = new LinguisticSegmenter().Segment(text, 60).Count;

        await playback.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: 60));
        await WaitForStateAsync(playback, PlaybackState.Completed);

        var metrics = ((IPlaybackMetricsProvider)playback).CurrentMetrics;
        Assert.Equal(expected, metrics.PlayedFragments);
        Assert.Equal(expected, output.PlayedCount);
        lock (errors)
            Assert.Contains(errors, m => m.Contains("liberar el búfer", StringComparison.Ordinal));
    }

    [Fact]
    public void FinishCanceledPipeline_EndsNonTerminalStateInStopped()
    {
        // La rama de cancelación del pipeline puede ejecutarse sin excepción cuando
        // la cancelación llega en la ventana posterior al fin de ambas mitades.
        // Esa carrera no es reproducible de forma determinista con los fakes, así
        // que se prueba directamente la transición que ejecuta la rama.
        var machine = new PlaybackStateMachine();
        Assert.True(machine.TryBegin(out var generation));
        Assert.True(machine.TryTransition(generation, PlaybackState.Buffering));
        Assert.True(machine.TryTransition(generation, PlaybackState.Playing));
        var raised = new List<PlaybackState>();

        SpeechPlaybackEngine.FinishCanceledPipeline(machine, generation, raised.Add);

        Assert.Equal(PlaybackState.Stopped, machine.State);
        Assert.Equal(new[] { PlaybackState.Stopped }, raised);
    }

    [Fact]
    public void FinishCanceledPipeline_LeavesTerminalAndStoppingStatesUntouched()
    {
        var machine = new PlaybackStateMachine();
        Assert.True(machine.TryBegin(out var completedGeneration));
        Assert.True(machine.TryTransition(completedGeneration, PlaybackState.Buffering));
        Assert.True(machine.TryTransition(completedGeneration, PlaybackState.Playing));
        Assert.True(machine.TryTransition(completedGeneration, PlaybackState.Completed));
        var raised = new List<PlaybackState>();

        SpeechPlaybackEngine.FinishCanceledPipeline(machine, completedGeneration, raised.Add);
        Assert.Equal(PlaybackState.Completed, machine.State);
        Assert.Empty(raised);

        // En Stopping, StopCoreAsync es quien completa la secuencia y publica Stopped.
        Assert.True(machine.TryBegin(out var stoppingGeneration));
        Assert.True(machine.TryTransition(stoppingGeneration, PlaybackState.Buffering));
        Assert.True(machine.TryTransition(stoppingGeneration, PlaybackState.Playing));
        Assert.True(machine.TryTransition(stoppingGeneration, PlaybackState.Stopping));

        SpeechPlaybackEngine.FinishCanceledPipeline(machine, stoppingGeneration, raised.Add);
        Assert.Equal(PlaybackState.Stopping, machine.State);
        Assert.Empty(raised);
    }

    [Fact]
    public async Task Playback_CancellationAfterLastFragmentStillEndsTerminal()
    {
        // Un solo fragmento: el canal ya está completado cuando la salida pide la
        // cancelación del llamador. Ninguna de las dos mitades debe lanzar.
        var engine = new ControlledSpeechEngine();
        var output = new ControlledAudioOutput { PlayDelay = TimeSpan.Zero };
        var playback = new SpeechPlaybackEngine(engine, output);
        using var cts = new CancellationTokenSource();
        var states = new List<PlaybackState>();
        playback.StatusChanged += (_, status) =>
        {
            lock (states) states.Add(status.State);
        };
        output.OnPlayStarted = () =>
        {
            cts.Cancel();
            return Task.CompletedTask;
        };

        await playback.PlayAsync(new PlaybackRequest("uno dos tres cuatro cinco", MaxFragmentLength: 900), cts.Token);
        await WaitForConditionAsync(() => PlaybackStateMachine.IsTerminal(playback.State),
            $"El pipeline quedó en {playback.State}.");

        Assert.Equal(PlaybackState.Stopped, playback.State);
        lock (states)
        {
            Assert.Contains(PlaybackState.Stopped, states);
        }
    }

    [Fact]
    public async Task Playback_RecordsPerformanceMetricsUnderControlledConditions()
    {
        // Condiciones controladas: 100 fragmentos, síntesis 2 ms, salida 2 ms, prefetch 2.
        // Los valores son del motor con simuladores, NO mediciones acústicas de dispositivo.
        var engine = new ControlledSpeechEngine { SynthesisDelay = TimeSpan.FromMilliseconds(2) };
        var output = new ControlledAudioOutput { PlayDelay = TimeSpan.FromMilliseconds(2) };
        var playback = new SpeechPlaybackEngine(engine, output);
        var text = string.Join(' ', Enumerable.Range(1, 500).Select(i => $"palabra{i}"));

        await playback.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: 60, PrefetchFragments: 2));
        await WaitForStateAsync(playback, PlaybackState.Completed);

        var m = ((IPlaybackMetricsProvider)playback).CurrentMetrics;
        _output.WriteLine("Métricas controladas (simulación, NO audio real):");
        _output.WriteLine($"  Fragmentos: {m.TotalFragments}");
        _output.WriteLine($"  Tiempo hasta primer fragmento: {m.TimeToFirstFragment.TotalMilliseconds:F1} ms");
        _output.WriteLine($"  Síntesis total: {m.TotalSynthesisTime.TotalMilliseconds:F1} ms");
        _output.WriteLine($"  Reproducción total: {m.TotalPlaybackTime.TotalMilliseconds:F1} ms");
        _output.WriteLine($"  Intervalo máximo entre fragmentos: {m.MaxInterFragmentGap.TotalMilliseconds:F1} ms");
        _output.WriteLine($"  Intervalo medio entre fragmentos: {m.AverageInterFragmentGap.TotalMilliseconds:F1} ms");
        _output.WriteLine($"  Pico de cola: {m.PrefetchPeak} (objetivo adaptativo: {m.AdaptivePrefetchTarget})");
        _output.WriteLine($"  Pico de streams activos: {m.ActiveAudioStreamsPeak}");

        Assert.Equal(m.TotalFragments, m.PlayedFragments);
        Assert.Equal(m.TotalFragments, m.SynthesizedFragments);
        Assert.True(m.PrefetchPeak <= 3);
        Assert.True(m.MaxInterFragmentGap < TimeSpan.FromSeconds(1),
            "El simulador no debe introducir intervalos de un segundo entre fragmentos.");
    }

    private static async Task WaitForConditionAsync(Func<bool> condition, string message)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            cts.Token.ThrowIfCancellationRequested();
            await Task.Delay(5, cts.Token);
        }
    }

    private static async Task WaitForStateAsync(ISpeechPlaybackEngine playback, PlaybackState state)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (playback.State != state)
        {
            cts.Token.ThrowIfCancellationRequested();
            await Task.Delay(5, cts.Token);
        }
    }

    private static byte[] ValidWav(int samples = 8)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        var dataSize = samples * 2;
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataSize);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(8000);
        writer.Write(8000 * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataSize);
        for (var i = 0; i < samples; i++)
            writer.Write((short)(i % 2 == 0 ? 500 : -500));
        writer.Flush();
        return stream.ToArray();
    }

#pragma warning disable CS0067
    private sealed class ControlledSpeechEngine : ISpeechEngine
    {
        private int _synthesisCount;
        private int _disposedStreams;
        private int _stopCalls;
        private int _concurrent;
        public readonly System.Collections.Concurrent.ConcurrentBag<int> CreatedIds = new();
        public readonly System.Collections.Concurrent.ConcurrentBag<int> DisposedIds = new();

        public string Id => "controlled";
        public string DisplayName => "Motor simulado controlado";
        public string Platform => "Prueba";
        public bool RequiresInternet => false;
        public string? CurrentVoiceId => null;
        public int SynthesisCount => Volatile.Read(ref _synthesisCount);
        public int DisposedStreams => Volatile.Read(ref _disposedStreams);
        public int StopCalls => Volatile.Read(ref _stopCalls);
        public int MaxConcurrentSynthesis { get; private set; }
        public TimeSpan SynthesisDelay { get; set; } = TimeSpan.FromMilliseconds(1);
        public Func<string, Stream>? StreamFactory { get; set; }

        public async Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default)
        {
            var concurrent = Interlocked.Increment(ref _concurrent);
            MaxConcurrentSynthesis = Math.Max(MaxConcurrentSynthesis, concurrent);
            try
            {
                await Task.Delay(SynthesisDelay, ct);
                // El contador se incrementa solo cuando el stream existe de verdad:
                // una síntesis cancelada durante el retardo no debe contarse como creada.
                var index = Interlocked.Increment(ref _synthesisCount);
                CreatedIds.Add(index);
                return StreamFactory?.Invoke(request.Text) ?? new TrackingStream(Encoding.UTF8.GetBytes($"WAV:{request.Text}"),
                    () =>
                    {
                        Interlocked.Increment(ref _disposedStreams);
                        DisposedIds.Add(index);
                    }, index);
            }
            finally
            {
                Interlocked.Decrement(ref _concurrent);
            }
        }

        public Task SpeakAsync(SpeechRequest request, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SpeechVoice>>(Array.Empty<SpeechVoice>());
        public Task SelectVoiceAsync(string voiceId, CancellationToken ct = default) => Task.CompletedTask;
        public void SetRate(double rate) { }
        public void SetVolume(double volume) { }
        public void SetPitch(double pitch) { }
        public void Stop() => Interlocked.Increment(ref _stopCalls);
        public event EventHandler<SpeechProgress>? ProgressChanged;
        public event EventHandler<SpeechError>? ErrorOccurred;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
#pragma warning restore CS0067

    private sealed class ControlledAudioOutput : IAudioOutput
    {
        private readonly object _sync = new();
        private readonly List<string> _played = new();
        private TaskCompletionSource? _resume;

        public TimeSpan PlayDelay { get; set; } = TimeSpan.FromMilliseconds(2);
        public bool FailPlayback { get; set; }
        public bool FailPause { get; set; }
        public bool FailResume { get; set; }
        public bool BlockWhilePaused { get; set; } = true;
        public Func<Task>? OnPlayStarted { get; set; }
        public bool IsPlaying { get; private set; }
        public TimeSpan Position { get; set; }
        public TimeSpan Duration { get; set; } = TimeSpan.FromSeconds(1);
        public int PauseCount { get; private set; }
        public int ResumeCount { get; private set; }
        public int PlayedCount { get { lock (_sync) return _played.Count; } }

        public string[] PlayedSnapshot()
        {
            lock (_sync) return _played.ToArray();
        }

        public async Task PlayAsync(Stream audio, CancellationToken ct = default)
        {
            string text;
            using (var reader = new StreamReader(audio, Encoding.UTF8, leaveOpen: true))
                text = await reader.ReadToEndAsync(ct).ConfigureAwait(false);

            if (FailPlayback)
                throw new InvalidOperationException("Fallo simulado de salida.");

            lock (_sync)
            {
                _played.Add(text);
                IsPlaying = true;
                Position = TimeSpan.Zero;
            }

            if (OnPlayStarted is not null)
                await OnPlayStarted().ConfigureAwait(false);

            try
            {
                var remaining = PlayDelay.TotalMilliseconds;
                while (remaining > 0)
                {
                    TaskCompletionSource? resume;
                    lock (_sync) resume = _paused && BlockWhilePaused ? _resume : null;
                    if (resume is not null)
                    {
                        await resume.Task.WaitAsync(ct).ConfigureAwait(false);
                        continue;
                    }

                    await Task.Delay(1, ct).ConfigureAwait(false);
                    remaining -= 1;
                }
            }
            finally
            {
                lock (_sync)
                {
                    IsPlaying = false;
                    Position = Duration;
                }
            }
        }

        private bool _paused;

        public Task PauseAsync(CancellationToken ct = default)
        {
            if (FailPause)
                throw new InvalidOperationException("Fallo simulado de pausa.");
            lock (_sync)
            {
                PauseCount++;
                _paused = true;
                _resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                IsPlaying = false;
            }
            return Task.CompletedTask;
        }

        public Task ResumeAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (FailResume)
                throw new InvalidOperationException("Fallo simulado de reanudación.");
            TaskCompletionSource? resume;
            lock (_sync)
            {
                ResumeCount++;
                _paused = false;
                resume = _resume;
                _resume = null;
            }
            resume?.TrySetResult();
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken ct = default)
        {
            TaskCompletionSource? resume;
            lock (_sync)
            {
                _paused = false;
                resume = _resume;
                _resume = null;
                IsPlaying = false;
            }
            resume?.TrySetResult();
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class ThrowingDisposeStream : MemoryStream
    {
        public ThrowingDisposeStream(byte[] buffer) : base(buffer, writable: false) { }

        public override ValueTask DisposeAsync() =>
            throw new InvalidOperationException("Fallo simulado al liberar el búfer.");
    }

    private sealed class TrackingStream : MemoryStream
    {
        private readonly Action _onDispose;

        public TrackingStream(byte[] buffer, Action onDispose, int _) : base(buffer, writable: false)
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
