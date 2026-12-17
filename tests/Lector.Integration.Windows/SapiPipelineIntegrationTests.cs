using System.Diagnostics;
using Lector.Cli;
using Lector.Core.Abstractions;
using Lector.Core.Reading;
using Lector.Core.Speech;
using Lector.Infrastructure.Composition;
using Lector.Integration.Support;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;
using Xunit.Abstractions;

namespace Lector.Integration.Windows;

/// <summary>
/// FASE E/F/G sobre Windows real (clase B): el pipeline completo
/// (<see cref="SpeechPlaybackEngine"/>), el segmentador lingüístico, el
/// procesador de texto y el coordinador de producción con el motor SAPI real.
/// La salida de audio se captura en memoria para poder analizar cada fragmento
/// sin depender del altavoz; la síntesis sí es la voz real del sistema.
/// </summary>
[Trait("Clase", "B")]
public sealed class SapiPipelineIntegrationTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(3);

    private readonly ITestOutputHelper _output;

    public SapiPipelineIntegrationTests(ITestOutputHelper output) => _output = output;

    private static SapiSpeechEngine? TryCreate()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        try { return new SapiSpeechEngine(); }
        catch (Exception) { return null; }
    }

    private bool SkipWithoutSapi(ScenarioScope scope)
    {
        scope.Skip("SAPI no disponible en el host (sin voces instaladas o motor no utilizable).");
        _output.WriteLine("OMITIDA: SAPI no disponible en el host.");
        return true;
    }

    [Fact]
    public async Task B10_Pipeline_completo_con_SAPI_real_reproduce_todos_los_fragmentos()
    {
        await Evidence.RunAsync("B-10 pipeline completo SAPI", async scope =>
        {
            await using var engine = TryCreate();
            if (engine is null) { SkipWithoutSapi(scope); return; }
            scope.SetProvider(engine.Id);
            var voice = await WindowsEnvironment.PickOfflineVoiceAsync(engine);
            if (voice is not null) scope.SetVoice(voice);

            var output = new CapturingAudioOutput();
            await using var playback = new SpeechPlaybackEngine(engine, output,
                new LinguisticSegmenter(), new SpeechEngineCoordinator());
            using var status = new StatusRecorder(playback);

            const string text =
                "La primera frase abre la lectura. La segunda frase continúa el texto. La tercera frase cierra el documento.";
            const int maxLength = 55;
            var segments = new LinguisticSegmenter().Segment(text, maxLength);
            Assert.True(segments.Count >= 2);

            await playback.PlayAsync(new PlaybackRequest(text, VoiceId: voice,
                MaxFragmentLength: maxLength)).WaitAsync(Timeout);
            var generation = playback.CurrentStatus.SessionGeneration;
            var completed = await status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation);

            Assert.Equal(PlaybackState.Completed, completed.State);
            Assert.Equal(segments.Count, completed.TotalFragments);
            Assert.Equal(segments.Count - 1, completed.CurrentFragment);
            Assert.Equal(1.0, completed.Fraction, 6);
            Assert.Equal(segments.Count, output.CompletedCount);
            Assert.Empty(status.Errors);

            foreach (var buffer in output.CompletedBuffers)
            {
                var audio = WavSignalAnalyzer.Analyze(buffer);
                Assert.True(audio.Metrics.HasSignal, "Fragmento SAPI sin señal.");
                Assert.True(audio.Duration > TimeSpan.FromMilliseconds(100));
            }

            var metrics = playback.CurrentMetrics;
            Assert.Equal(segments.Count, metrics.PlayedFragments);
            Assert.Equal(segments.Count, metrics.SynthesizedFragments);

            scope.Log("fragmentos", segments.Count);
            scope.Log("reproducidos", output.CompletedCount);
            scope.Log("estados", string.Join("->", status.Statuses.Select(s => s.State).Distinct()));
            scope.SaveAudio("B-10-fragmento-0", output.CompletedBuffers[0]);
        });
    }

    [Fact]
    public async Task B11_Documento_extenso_con_procesamiento_real_y_SAPI_completa_sin_perdidas()
    {
        await Evidence.RunAsync("B-11 documento extenso SAPI", async scope =>
        {
            await using var engine = TryCreate();
            if (engine is null) { SkipWithoutSapi(scope); return; }
            scope.SetProvider(engine.Id);
            var voice = await WindowsEnvironment.PickOfflineVoiceAsync(engine);
            if (voice is not null) scope.SetVoice(voice);

            var output = new CapturingAudioOutput();
            await using var playback = new SpeechPlaybackEngine(engine, output,
                new LinguisticSegmenter(), new SpeechEngineCoordinator());
            using var status = new StatusRecorder(playback);

            var paragraphs = Enumerable.Range(1, 6).Select(p =>
                $"Párrafo {p}: el lector inteligente convierte números como 2.026 y símbolos " +
                $"(50%) en contenido hablado, sin perder ninguna parte del documento original.");
            var text = string.Join("\n\n", paragraphs);
            var coordinator = LectorComposition.CreateReadingCoordinator(playback);
            const int maxLength = 150;
            var prepared = await coordinator.PrepareAsync(new ReadingRequest(text,
                Playback: new PlaybackRequest(string.Empty, MaxFragmentLength: maxLength)));
            var segments = new LinguisticSegmenter().Segment(prepared.SpokenText, maxLength);
            Assert.True(segments.Count >= 8, $"Se esperaban al menos 8 fragmentos, fueron {segments.Count}.");

            await coordinator.PlayAsync(prepared).WaitAsync(Timeout);
            var generation = playback.CurrentStatus.SessionGeneration;
            var completed = await status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation);

            Assert.Equal(PlaybackState.Completed, completed.State);
            Assert.Equal(segments.Count, completed.TotalFragments);
            Assert.Equal(segments.Count, output.CompletedCount);
            Assert.Empty(status.Errors);
            foreach (var buffer in output.CompletedBuffers)
                Assert.True(WavSignalAnalyzer.Analyze(buffer).Metrics.HasSignal);

            scope.Log("caracteres", text.Length);
            scope.Log("texto_hablado_caracteres", prepared.SpokenText.Length);
            scope.Log("fragmentos", segments.Count);
            scope.Log("reproducidos", output.CompletedCount);
        });
    }

    [Fact]
    public async Task B12_Pausa_y_reanudacion_con_SAPI_real_conservan_el_fragmento()
    {
        await Evidence.RunAsync("B-12 pausa y reanudación SAPI", async scope =>
        {
            await using var engine = TryCreate();
            if (engine is null) { SkipWithoutSapi(scope); return; }
            scope.SetProvider(engine.Id);
            var voice = await WindowsEnvironment.PickOfflineVoiceAsync(engine);
            if (voice is not null) scope.SetVoice(voice);

            var output = new CapturingAudioOutput();
            await using var playback = new SpeechPlaybackEngine(engine, output,
                new LinguisticSegmenter(), new SpeechEngineCoordinator());
            using var status = new StatusRecorder(playback);

            const string text =
                "Fragmento uno de la pausa. Fragmento dos de la pausa. Fragmento tres de la pausa.";
            const int maxLength = 45;
            var segments = new LinguisticSegmenter().Segment(text, maxLength);
            Assert.True(segments.Count >= 2, $"Se esperaban al menos 2 fragmentos, fueron {segments.Count}.");

            var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            output.PlayHandler = async (_, index, ct) =>
            {
                if (index == 0)
                {
                    firstStarted.TrySetResult();
                    await releaseFirst.Task.WaitAsync(ct);
                }
                else if (index == 1)
                {
                    secondStarted.TrySetResult();
                    await releaseSecond.Task.WaitAsync(ct);
                }
            };

            await playback.PlayAsync(new PlaybackRequest(text, VoiceId: voice,
                MaxFragmentLength: maxLength)).WaitAsync(Timeout);
            var generation = playback.CurrentStatus.SessionGeneration;
            await firstStarted.Task.WaitAsync(Timeout);
            await status.WaitForStateAsync(PlaybackState.Playing, Timeout, generation);

            await playback.PauseAsync().WaitAsync(Timeout);
            var paused = await status.WaitForStateAsync(PlaybackState.Paused, Timeout, generation);
            Assert.Equal(PlaybackState.Paused, playback.State);
            Assert.True(output.IsPaused);
            Assert.Equal(1, output.PauseCalls);

            releaseFirst.TrySetResult();
            await output.WaitForCompletedCountAsync(1, Timeout);
            // Ventana de observación acotada: comprueba que no arranca otro fragmento en pausa.
            await Task.Delay(300);
            Assert.False(secondStarted.Task.IsCompleted);
            Assert.Equal(PlaybackState.Paused, playback.State);

            await playback.ResumeAsync().WaitAsync(Timeout);
            await status.WaitForNextStateAsync(PlaybackState.Playing, Timeout, generation);
            Assert.Equal(1, output.ResumeCalls);
            Assert.False(output.IsPaused);

            releaseSecond.TrySetResult();
            var completed = await status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation);
            Assert.Equal(PlaybackState.Completed, completed.State);
            Assert.Equal(segments.Count, output.CompletedCount);
            Assert.Empty(status.Errors);

            scope.Log("pausa_en_fragmento", paused.CurrentFragment);
            scope.Log("posicion_pausa_ms", paused.Position.TotalMilliseconds);
            scope.Log("reproducidos", output.CompletedCount);
        });
    }

    [Fact]
    public async Task B13_Salto_con_SAPI_real_reanuda_en_el_destino_sin_perdidas()
    {
        await Evidence.RunAsync("B-13 salto con SAPI", async scope =>
        {
            await using var engine = TryCreate();
            if (engine is null) { SkipWithoutSapi(scope); return; }
            scope.SetProvider(engine.Id);
            var voice = await WindowsEnvironment.PickOfflineVoiceAsync(engine);
            if (voice is not null) scope.SetVoice(voice);

            var output = new CapturingAudioOutput();
            await using var playback = new SpeechPlaybackEngine(engine, output,
                new LinguisticSegmenter(), new SpeechEngineCoordinator());
            using var status = new StatusRecorder(playback);

            const string text =
                "El gato duerme sobre la alfombra roja. El perro corre por el parque cercano. " +
                "La niña lee un libro interesante. El tren llega puntual a la estación. " +
                "El sol brilla sobre la montaña. La noche trae estrellas y calma.";
            const int maxLength = 60;
            var segments = new LinguisticSegmenter().Segment(text, maxLength);
            Assert.True(segments.Count >= 4, $"Se esperaban al menos 4 fragmentos, fueron {segments.Count}.");

            var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resumedStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseResumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            output.PlayHandler = async (_, index, ct) =>
            {
                if (index == 0)
                {
                    firstStarted.TrySetResult();
                    await Task.Delay(System.Threading.Timeout.Infinite, ct);
                }
                else if (index == 1)
                {
                    resumedStarted.TrySetResult();
                    await releaseResumed.Task.WaitAsync(ct);
                }
            };

            await playback.PlayAsync(new PlaybackRequest(text, VoiceId: voice,
                MaxFragmentLength: maxLength)).WaitAsync(Timeout);
            var generation0 = playback.CurrentStatus.SessionGeneration;
            await firstStarted.Task.WaitAsync(Timeout);
            await status.WaitForStateAsync(PlaybackState.Playing, Timeout, generation0);

            await playback.SkipAsync(2).WaitAsync(Timeout);
            await resumedStarted.Task.WaitAsync(Timeout);
            var generation1 = playback.CurrentStatus.SessionGeneration;
            Assert.True(generation1 > generation0);
            await status.WaitForStateAsync(PlaybackState.Playing, Timeout, generation1);
            var current = playback.CurrentStatus;
            Assert.Equal(2, current.CurrentFragment);
            Assert.Equal(segments[2].Text, current.CurrentText);

            releaseResumed.TrySetResult();
            var completed = await status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation1);
            Assert.Equal(PlaybackState.Completed, completed.State);
            Assert.Equal(segments.Count - 1, completed.CurrentFragment);
            Assert.Equal(segments.Count - 2, output.CompletedCount);
            Assert.Empty(status.Errors);

            scope.Log("origen", 0);
            scope.Log("destino", 2);
            scope.Log("generaciones", $"{generation0}->{generation1}");
            scope.Log("reproducidos_tras_salto", output.CompletedCount);
        });
    }

    [Fact]
    public async Task B14_Stop_y_reinicio_con_SAPI_real()
    {
        await Evidence.RunAsync("B-14 stop y reinicio SAPI", async scope =>
        {
            await using var engine = TryCreate();
            if (engine is null) { SkipWithoutSapi(scope); return; }
            scope.SetProvider(engine.Id);
            var voice = await WindowsEnvironment.PickOfflineVoiceAsync(engine);
            if (voice is not null) scope.SetVoice(voice);

            var output = new CapturingAudioOutput();
            await using var playback = new SpeechPlaybackEngine(engine, output,
                new LinguisticSegmenter(), new SpeechEngineCoordinator());
            using var status = new StatusRecorder(playback);

            const string text = "Uno de parada. Dos de parada. Tres de parada. Cuatro de parada.";
            const int maxLength = 22;
            var segments = new LinguisticSegmenter().Segment(text, maxLength);

            var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            output.PlayHandler = async (_, index, ct) =>
            {
                if (index == 0)
                {
                    firstStarted.TrySetResult();
                    await Task.Delay(System.Threading.Timeout.Infinite, ct);
                }
            };

            await playback.PlayAsync(new PlaybackRequest(text, VoiceId: voice,
                MaxFragmentLength: maxLength)).WaitAsync(Timeout);
            var generation = playback.CurrentStatus.SessionGeneration;
            await firstStarted.Task.WaitAsync(Timeout);
            await status.WaitForStateAsync(PlaybackState.Playing, Timeout, generation);

            await playback.StopAsync().WaitAsync(Timeout);
            var stopped = await status.WaitForTerminalAsync(PlaybackState.Stopped, Timeout, generation);
            Assert.Equal(PlaybackState.Stopped, stopped.State);
            Assert.False(output.IsPlaying);

            output.PlayHandler = null;
            await playback.PlayAsync(new PlaybackRequest(text, VoiceId: voice,
                MaxFragmentLength: maxLength)).WaitAsync(Timeout);
            var generation2 = playback.CurrentStatus.SessionGeneration;
            Assert.True(generation2 > generation);
            var completed = await status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation2);
            Assert.Equal(PlaybackState.Completed, completed.State);
            // La primera sesión se detuvo antes de completar ningún fragmento y la
            // segunda reprodujo todos: el total acumulado es exactamente la lectura.
            Assert.Equal(segments.Count, output.CompletedCount);
            Assert.Empty(status.Errors);

            scope.Log("generacion_detenida", generation);
            scope.Log("generacion_reinicio", generation2);
        });
    }

    [Fact]
    public async Task B15_Cancelacion_por_token_con_SAPI_real_cierra_la_sesion()
    {
        await Evidence.RunAsync("B-15 cancelación por token SAPI", async scope =>
        {
            await using var engine = TryCreate();
            if (engine is null) { SkipWithoutSapi(scope); return; }
            scope.SetProvider(engine.Id);
            var voice = await WindowsEnvironment.PickOfflineVoiceAsync(engine);
            if (voice is not null) scope.SetVoice(voice);

            var output = new CapturingAudioOutput();
            await using var playback = new SpeechPlaybackEngine(engine, output,
                new LinguisticSegmenter(), new SpeechEngineCoordinator());
            using var status = new StatusRecorder(playback);

            const string text = "Primera frase cancelable. Segunda frase cancelable. Tercera frase cancelable.";
            const int maxLength = 42;

            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            output.PlayHandler = async (_, index, ct) =>
            {
                if (index == 0)
                {
                    started.TrySetResult();
                    await Task.Delay(System.Threading.Timeout.Infinite, ct);
                }
            };

            using var cts = new CancellationTokenSource();
            await playback.PlayAsync(new PlaybackRequest(text, VoiceId: voice,
                MaxFragmentLength: maxLength), cts.Token).WaitAsync(Timeout);
            var generation = playback.CurrentStatus.SessionGeneration;
            await started.Task.WaitAsync(Timeout);
            await status.WaitForStateAsync(PlaybackState.Playing, Timeout, generation);

            cts.Cancel();
            var stopped = await status.WaitForTerminalAsync(PlaybackState.Stopped, Timeout, generation);
            Assert.Equal(PlaybackState.Stopped, stopped.State);
            Assert.Equal(PlaybackState.Stopped, playback.State);

            output.PlayHandler = null;
            await playback.PlayAsync(new PlaybackRequest(text, VoiceId: voice,
                MaxFragmentLength: maxLength)).WaitAsync(Timeout);
            var generation2 = playback.CurrentStatus.SessionGeneration;
            var completed = await status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation2);
            Assert.Equal(PlaybackState.Completed, completed.State);

            scope.Log("cancelacion", stopped.State);
            scope.Log("reintento", completed.State);
        });
    }

    [Fact]
    public async Task B16_PlayAsync_no_espera_al_fin_de_la_reproduccion()
    {
        await Evidence.RunAsync("B-16 PlayAsync no bloquea", async scope =>
        {
            await using var engine = TryCreate();
            if (engine is null) { SkipWithoutSapi(scope); return; }
            scope.SetProvider(engine.Id);
            var voice = await WindowsEnvironment.PickOfflineVoiceAsync(engine);
            if (voice is not null) scope.SetVoice(voice);

            var output = new CapturingAudioOutput();
            await using var playback = new SpeechPlaybackEngine(engine, output,
                new LinguisticSegmenter(), new SpeechEngineCoordinator());
            using var status = new StatusRecorder(playback);

            const string text = "La primera frase se reproduce. La segunda frase continúa. La tercera cierra.";
            var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            output.PlayHandler = async (_, index, ct) =>
            {
                if (index == 0)
                {
                    firstStarted.TrySetResult();
                    await releaseFirst.Task.WaitAsync(ct);
                }
            };

            var sw = Stopwatch.StartNew();
            await playback.PlayAsync(new PlaybackRequest(text, VoiceId: voice,
                MaxFragmentLength: 45)).WaitAsync(Timeout);
            sw.Stop();
            await firstStarted.Task.WaitAsync(Timeout);

            // PlayAsync regresa con la reproducción aún en curso (bloqueada en la salida).
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30),
                $"PlayAsync tardó {sw.Elapsed} en regresar.");
            Assert.NotEqual(PlaybackState.Completed, playback.State);

            var generation = playback.CurrentStatus.SessionGeneration;
            releaseFirst.TrySetResult();
            var completed = await status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation);
            Assert.Equal(PlaybackState.Completed, completed.State);

            scope.Log("play_async_ms", sw.ElapsedMilliseconds);
            scope.Log("estado_al_regresar", PlaybackState.Playing);
        });
    }
}
