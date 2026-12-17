using Lector.Core.Abstractions;
using Lector.Core.Audio;
using Lector.Core.Reading;
using Lector.Infrastructure.Composition;
using Lector.Integration.Support;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Integration.Core;

/// <summary>
/// Pruebas de integración de clase A (cualquier máquina, sin hardware de audio ni
/// TTS del sistema). El motor, el segmentador, el procesador de texto, el lector de
/// código y el coordinador son los reales; el proveedor es el generador de tono
/// sintético determinista, que NO es un TTS real y se etiqueta así en la evidencia.
/// </summary>
[Trait("Clase", "A")]
public sealed class PipelineIntegrationTests
{
    private static readonly TimeSpan Timeout = EngineHarness.DefaultTimeout;

    private const string TextoNormal =
        "La primera frase abre la lectura. La segunda frase continúa el texto. La tercera frase cierra el documento.";

    [Fact]
    public async Task Texto_vacio_queda_Idle_sin_sintetizar_ni_reproducir()
    {
        await Evidence.RunAsync("A-01 texto vacío", async scope =>
        {
            await using var h = new EngineHarness();
            scope.SetProvider(h.Provider.Id);
            scope.SetNotes("Proveedor sintético de prueba (no TTS real); salida en memoria.");

            await h.Engine.PlayAsync(new PlaybackRequest("   \n\t  "));
            var idle = await h.Status.WaitForStateAsync(PlaybackState.Idle);

            Assert.Equal(PlaybackState.Idle, h.Engine.State);
            Assert.Equal(0, idle.TotalFragments);
            Assert.Empty(h.Provider.SynthesizedRequests);
            Assert.Equal(0, h.Output.PlayCalls);
            scope.Log("estado final", h.Engine.State);
        });
    }

    [Fact]
    public async Task Flujo_completo_texto_normal_reproduce_todos_los_fragmentos_sin_perdidas_ni_duplicados()
    {
        await Evidence.RunAsync("A-02 flujo completo texto normal", async scope =>
        {
            await using var h = new EngineHarness();
            scope.SetProvider(h.Provider.Id);
            scope.SetNotes("Proveedor sintético de prueba (no TTS real); salida en memoria.");

            const int maxLength = 55;
            var segments = EngineHarness.Segment(TextoNormal, maxLength);
            Assert.True(segments.Count >= 2, $"Se esperaban al menos 2 fragmentos, fueron {segments.Count}.");
            var expected = EngineHarness.ExpectedHashes(h.Provider, segments);

            await h.Engine.PlayAsync(new PlaybackRequest(TextoNormal, MaxFragmentLength: maxLength));
            var generation = h.Engine.CurrentStatus.SessionGeneration;
            var completed = await h.Status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation);

            Assert.Equal(PlaybackState.Completed, completed.State);
            Assert.Equal(PlaybackState.Completed, h.Engine.State);
            Assert.Equal(segments.Count, completed.TotalFragments);
            Assert.Equal(segments.Count - 1, completed.CurrentFragment);
            Assert.Equal(1.0, completed.Fraction, 6);

            Assert.Equal(segments.Count, h.Output.CompletedCount);
            var playedHashes = EngineHarness.Hashes(h.Output.CompletedBuffers);
            Assert.Equal(expected, playedHashes);

            var synthesizedTexts = h.Provider.SynthesizedRequests.Select(r => r.Text).ToArray();
            Assert.Equal(segments.Select(s => s.Text).ToArray(), synthesizedTexts);
            Assert.Empty(h.Provider.SpokenRequests);
            Assert.Empty(h.Status.Errors);

            foreach (var buffer in h.Output.CompletedBuffers)
            {
                Assert.True(WavSignalAnalyzer.TryParse(buffer, out var audio, out var error),
                    $"WAV inválido: {error}");
                var analyzed = WavSignalAnalyzer.AnalyzeParsed(audio!);
                Assert.True(analyzed.Metrics.HasSignal, "Fragmento sin señal.");
                Assert.True(analyzed.Duration > TimeSpan.Zero);
                Assert.True(analyzed.Metrics.NonSilentRatio > 0.9,
                    $"Proporción no silenciosa inesperada: {analyzed.Metrics.NonSilentRatio:F3}");
                Assert.True(analyzed.Metrics.MaxInternalSilence < TimeSpan.FromMilliseconds(30),
                    $"Silencio interno inesperado: {analyzed.Metrics.MaxInternalSilence}.");
            }

            var metrics = h.Engine.CurrentMetrics;
            Assert.Equal(segments.Count, metrics.TotalFragments);
            Assert.Equal(segments.Count, metrics.PlayedFragments);
            Assert.Equal(segments.Count, metrics.SynthesizedFragments);
            Assert.Equal(0, metrics.FormatMismatches);
            Assert.Equal(generation, metrics.Generation);

            var states = h.Status.Statuses.Select(s => s.State).ToArray();
            Assert.Contains(PlaybackState.Playing, states);
            Assert.Contains(PlaybackState.Completed, states);
            Assert.DoesNotContain(PlaybackState.Error, states);
            Assert.DoesNotContain(PlaybackState.Failed, states);

            scope.SetVoice(h.Provider.CurrentVoiceId);
            scope.Log("fragmentos", segments.Count);
            scope.Log("hashes", string.Join(",", playedHashes.Select(x => x[..12])));
            scope.SaveAudio("A-02-fragmento-0", h.Output.CompletedBuffers[0]);
        });
    }

    [Fact]
    public async Task Documento_largo_reproduce_todos_los_fragmentos_sin_perdidas_ni_duplicados()
    {
        await Evidence.RunAsync("A-03 documento largo", async scope =>
        {
            var provider = new SyntheticToneProvider(millisecondsPerCharacter: 1.5,
                minDurationMs: 50, maxDurationMs: 250);
            await using var h = new EngineHarness(provider);
            scope.SetProvider(h.Provider.Id);
            scope.SetNotes("Proveedor sintético de prueba (no TTS real); documento sintético de 14 párrafos.");

            var paragraphs = Enumerable.Range(1, 14).Select(p =>
                string.Join(" ", Enumerable.Range(1, 3).Select(s =>
                    $"Párrafo {p}, oración {s}: el lector inteligente procesa el contenido sin perder ninguna parte.")));
            var text = string.Join("\n\n", paragraphs);
            const int maxLength = 140;
            var segments = EngineHarness.Segment(text, maxLength);
            Assert.True(segments.Count >= 20, $"Se esperaban al menos 20 fragmentos, fueron {segments.Count}.");
            var expected = EngineHarness.ExpectedHashes(h.Provider, segments);

            await h.Engine.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: maxLength, PrefetchFragments: 4));
            var generation = h.Engine.CurrentStatus.SessionGeneration;
            var completed = await h.Status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation);

            Assert.Equal(PlaybackState.Completed, completed.State);
            Assert.Equal(segments.Count, completed.TotalFragments);
            Assert.Equal(segments.Count, h.Output.CompletedCount);
            Assert.Equal(expected, EngineHarness.Hashes(h.Output.CompletedBuffers));
            Assert.Empty(h.Status.Errors);

            var totalSignal = TimeSpan.Zero;
            foreach (var buffer in h.Output.CompletedBuffers)
            {
                var analyzed = WavSignalAnalyzer.Analyze(buffer);
                Assert.True(analyzed.Metrics.HasSignal);
                totalSignal += analyzed.Duration;
            }

            var metrics = h.Engine.CurrentMetrics;
            Assert.Equal(segments.Count, metrics.PlayedFragments);
            Assert.Equal(segments.Count, metrics.SynthesizedFragments);
            Assert.True(metrics.ActiveAudioStreamsPeak >= 1);

            scope.SetVoice(h.Provider.CurrentVoiceId);
            scope.Log("caracteres", text.Length);
            scope.Log("fragmentos", segments.Count);
            scope.Log("audio_total_ms", totalSignal.TotalMilliseconds);
            scope.Log("prefetch_peak", metrics.PrefetchPeak);
        });
    }

    public static IEnumerable<object[]> CasosProcesamiento => new[]
    {
        new object[] { "numeros", "El año 2026 tiene 12 meses y el 25% de 1.250 € es 312,5 €.", ReadingInputKind.PlainText, false },
        new object[] { "emojis", "Hola 😀 mundo 🚀, seguimos leyendo el texto completo.", ReadingInputKind.PlainText, false },
        new object[] { "simbolos", "A + B = C & el 50% del total es correcto.", ReadingInputKind.PlainText, false },
        new object[] { "codigo_explicito", "public class Saludo { public static void Main() { Console.WriteLine(\"Hola mundo\"); } }", ReadingInputKind.Code, true },
        new object[] { "codigo_automatico", "public class Saludo { public static void Main() { Console.WriteLine(\"Hola mundo\"); } }", ReadingInputKind.Auto, true }
    };

    [Theory]
    [MemberData(nameof(CasosProcesamiento))]
    public async Task Flujo_completo_con_procesamiento_real_de_texto_y_codigo(
        string nombre, string content, ReadingInputKind kind, bool esperaCodigo)
    {
        await Evidence.RunAsync($"A-04 procesamiento {nombre}", async scope =>
        {
            var provider = new SyntheticToneProvider(millisecondsPerCharacter: 6,
                minDurationMs: 50, maxDurationMs: 400);
            await using var h = new EngineHarness(provider);
            scope.SetProvider(h.Provider.Id);
            scope.SetNotes($"Proveedor sintético de prueba (no TTS real); caso {nombre}.");

            var coordinator = LectorComposition.CreateReadingCoordinator(h.Engine);
            const int maxLength = 110;
            var request = new ReadingRequest(content, Kind: kind,
                Playback: new PlaybackRequest(string.Empty, MaxFragmentLength: maxLength));
            var prepared = await coordinator.PrepareAsync(request);

            Assert.False(string.IsNullOrWhiteSpace(prepared.SpokenText));
            Assert.Equal(esperaCodigo, prepared.WasCode);
            Assert.NotEqual(content, prepared.SpokenText);

            var segments = EngineHarness.Segment(prepared.SpokenText, maxLength);
            var expected = EngineHarness.ExpectedHashes(h.Provider, segments);

            await coordinator.PlayAsync(prepared);
            var generation = h.Engine.CurrentStatus.SessionGeneration;
            var completed = await h.Status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation);

            Assert.Equal(PlaybackState.Completed, completed.State);
            Assert.Equal(segments.Count, completed.TotalFragments);
            Assert.Equal(segments.Count, h.Output.CompletedCount);
            Assert.Equal(expected, EngineHarness.Hashes(h.Output.CompletedBuffers));
            Assert.Empty(h.Status.Errors);

            foreach (var buffer in h.Output.CompletedBuffers)
                Assert.True(WavSignalAnalyzer.Analyze(buffer).Metrics.HasSignal);

            scope.SetVoice(h.Provider.CurrentVoiceId);
            scope.Log("texto_original", content.Length > 90 ? content[..90] : content);
            scope.Log("texto_hablado", prepared.SpokenText.Length > 120 ? prepared.SpokenText[..120] : prepared.SpokenText);
            scope.Log("fragmentos", segments.Count);
            scope.SaveAudio($"A-04-{nombre}-fragmento-0", h.Output.CompletedBuffers[0]);
        });
    }

    [Fact]
    public async Task Cambio_de_voz_y_parametros_se_aplican_a_la_sintesis_y_entre_sesiones()
    {
        await Evidence.RunAsync("A-05 cambio de voz y parámetros", async scope =>
        {
            await using var h = new EngineHarness();
            scope.SetProvider(h.Provider.Id);
            scope.SetNotes("Proveedor sintético de prueba (no TTS real); dos sesiones con voz y parámetros distintos.");

            const string text = "Primera frase de la sesión. Segunda frase de la sesión.";
            const int maxLength = 60;
            var segments = EngineHarness.Segment(text, maxLength);

            var firstRequest = new PlaybackRequest(text, VoiceId: "synthetic-en", Rate: 1.6, Volume: 0.4,
                Pitch: 1.2, MaxFragmentLength: maxLength);
            await h.Engine.PlayAsync(firstRequest);
            var generation1 = h.Engine.CurrentStatus.SessionGeneration;
            var completed1 = await h.Status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation1);
            Assert.Equal(PlaybackState.Completed, completed1.State);

            // La voz viaja en cada SpeechRequest (la aplica el proveedor al
            // sintetizar); el motor de reproducción no re-selecciona la voz del
            // proveedor, así que CurrentVoiceId no cambia aquí.
            Assert.Equal(1.6, h.Provider.CurrentRate, 3);
            Assert.Equal(0.4, h.Provider.CurrentVolume, 3);
            Assert.Equal(1.2, h.Provider.CurrentPitch, 3);
            var firstRequests = h.Provider.SynthesizedRequests;
            Assert.Equal(segments.Count, firstRequests.Count);
            Assert.All(firstRequests, r =>
            {
                Assert.Equal("synthetic-en", r.VoiceId);
                Assert.Equal(1.6, r.Rate, 3);
                Assert.Equal(0.4, r.Volume, 3);
                Assert.Equal(1.2, r.Pitch, 3);
            });
            var expectedFirst = EngineHarness.ExpectedHashes(h.Provider, segments, "synthetic-en", 1.6, 0.4, 1.2);
            Assert.Equal(expectedFirst, EngineHarness.Hashes(h.Output.CompletedBuffers));
            var firstPlays = h.Output.Plays.ToArray();
            var firstPeak = firstPlays.Max(p => p.Analysis!.Metrics.Peak);
            var firstDuration = firstPlays.Sum(p => p.Analysis!.Duration.TotalMilliseconds);
            Assert.InRange(firstPeak, 0.05, 0.25);
            scope.SaveAudio("A-05-sesion1-fragmento-0", firstPlays[0].Bytes);

            var firstCount = h.Output.CompletedCount;
            var secondRequest = new PlaybackRequest(text, VoiceId: "synthetic-es", Rate: 1.0, Volume: 1.0,
                Pitch: 1.0, MaxFragmentLength: maxLength);
            await h.Engine.PlayAsync(secondRequest);
            var generation2 = h.Engine.CurrentStatus.SessionGeneration;
            Assert.True(generation2 > generation1);
            var completed2 = await h.Status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation2);
            Assert.Equal(PlaybackState.Completed, completed2.State);

            var secondBuffers = h.Output.CompletedBuffers.Skip(firstCount).ToArray();
            Assert.Equal(segments.Count, secondBuffers.Length);
            var expectedSecond = EngineHarness.ExpectedHashes(h.Provider, segments, "synthetic-es", 1.0, 1.0, 1.0);
            Assert.Equal(expectedSecond, EngineHarness.Hashes(secondBuffers));
            var secondPlays = h.Output.Plays.Skip(firstPlays.Length).ToArray();
            var secondPeak = secondPlays.Max(p => p.Analysis!.Metrics.Peak);
            var secondDuration = secondPlays.Sum(p => p.Analysis!.Duration.TotalMilliseconds);
            Assert.True(secondPeak > firstPeak * 1.5, $"Pico sesión 2 {secondPeak:F3} no supera al de sesión 1 {firstPeak:F3}.");
            Assert.True(secondDuration > firstDuration * 1.2,
                $"Duración sesión 2 {secondDuration:F0} ms no supera suficientemente a sesión 1 {firstDuration:F0} ms.");
            scope.SaveAudio("A-05-sesion2-fragmento-0", secondBuffers[0]);

            var callsBeforeInvalid = h.Provider.SynthesizedRequests.Count;
            var statusBeforeInvalid = h.Engine.CurrentStatus.TotalFragments;
            await Assert.ThrowsAnyAsync<ArgumentException>(() =>
                h.Engine.PlayAsync(new PlaybackRequest("Texto válido para validar parámetros.", Rate: 0.0)));
            Assert.Equal(callsBeforeInvalid, h.Provider.SynthesizedRequests.Count);
            Assert.Equal(statusBeforeInvalid, h.Engine.CurrentStatus.TotalFragments);
            Assert.Empty(h.Status.Errors);

            scope.Log("voz_sesion1", "synthetic-en");
            scope.Log("voz_sesion2", "synthetic-es");
            scope.Log("pico_sesion1", firstPeak);
            scope.Log("pico_sesion2", secondPeak);
            scope.Log("duracion_sesion1_ms", firstDuration);
            scope.Log("duracion_sesion2_ms", secondDuration);
            scope.Log("parametros_invalidos_rechazados", true);
        });
    }

    [Fact]
    public async Task Pausa_y_reanudacion_conservan_el_fragmento_y_completan_la_lectura()
    {
        await Evidence.RunAsync("A-06 pausa y reanudación", async scope =>
        {
            await using var h = new EngineHarness();
            scope.SetProvider(h.Provider.Id);
            scope.SetNotes("Proveedor sintético de prueba (no TTS real); pausa con fragmento en curso.");

            const string text = "Fragmento uno de la pausa. Fragmento dos de la pausa. Fragmento tres de la pausa.";
            const int maxLength = 45;
            var segments = EngineHarness.Segment(text, maxLength);
            Assert.True(segments.Count >= 2, $"Se esperaban al menos 2 fragmentos, fueron {segments.Count}.");
            var expected = EngineHarness.ExpectedHashes(h.Provider, segments);

            var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            h.Output.PlayHandler = async (_, index, ct) =>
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

            await h.Engine.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: maxLength));
            var generation = h.Engine.CurrentStatus.SessionGeneration;
            await firstStarted.Task.WaitAsync(Timeout);
            await h.Status.WaitForStateAsync(PlaybackState.Playing, Timeout, generation);

            await h.Engine.PauseAsync();
            var paused = await h.Status.WaitForStateAsync(PlaybackState.Paused, Timeout, generation);
            Assert.Equal(PlaybackState.Paused, h.Engine.State);
            Assert.True(h.Output.IsPaused);
            Assert.Equal(1, h.Output.PauseCalls);
            Assert.Equal(0, paused.CurrentFragment);
            Assert.True(paused.Duration > TimeSpan.Zero);
            Assert.True(paused.Position > TimeSpan.Zero);

            releaseFirst.TrySetResult();
            await h.Output.WaitForCompletedCountAsync(1, Timeout);
            // Ventana de observación acotada para comprobar ausencia de actividad
            // mientras está pausado (no se usa para sincronizar ningún evento).
            await Task.Delay(200);
            Assert.Equal(1, h.Output.PlayCalls);
            Assert.False(secondStarted.Task.IsCompleted);
            Assert.Equal(PlaybackState.Paused, h.Engine.State);
            scope.Log("fragmentos_reproducidos_en_pausa", h.Output.CompletedCount);

            await h.Engine.ResumeAsync();
            await h.Status.WaitForNextStateAsync(PlaybackState.Playing, Timeout, generation);
            Assert.Equal(1, h.Output.ResumeCalls);
            Assert.False(h.Output.IsPaused);

            releaseSecond.TrySetResult();
            var completed = await h.Status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation);
            Assert.Equal(PlaybackState.Completed, completed.State);
            Assert.Equal(segments.Count, h.Output.CompletedCount);
            Assert.Equal(expected, EngineHarness.Hashes(h.Output.CompletedBuffers));
            Assert.Empty(h.Status.Errors);

            var states = h.Status.Statuses.Select(s => s.State).ToArray();
            var pauseIndex = Array.IndexOf(states, PlaybackState.Paused);
            Assert.True(pauseIndex > 0);
            Assert.Equal(PlaybackState.Playing, states[pauseIndex - 1]);
            Assert.Equal(PlaybackState.Playing, states[pauseIndex + 1]);

            scope.SetVoice(h.Provider.CurrentVoiceId);
            scope.Log("pausa_en_fragmento", paused.CurrentFragment);
            scope.Log("posicion_pausa_ms", paused.Position.TotalMilliseconds);
            scope.Log("estados", string.Join("->", states));
        });
    }

    [Fact]
    public async Task Stop_cancela_reproduccion_y_sintesis_y_permite_reiniciar()
    {
        await Evidence.RunAsync("A-07 stop y reinicio", async scope =>
        {
            await using var h = new EngineHarness();
            scope.SetProvider(h.Provider.Id);
            scope.SetNotes("Proveedor sintético de prueba (no TTS real); detención durante reproducción activa.");

            const string text = "Uno de parada. Dos de parada. Tres de parada. Cuatro de parada.";
            const int maxLength = 22;
            var segments = EngineHarness.Segment(text, maxLength);
            Assert.True(segments.Count >= 2);
            var expected = EngineHarness.ExpectedHashes(h.Provider, segments);

            var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            h.Output.PlayHandler = async (_, index, ct) =>
            {
                if (index == 0)
                {
                    firstStarted.TrySetResult();
                    await Task.Delay(System.Threading.Timeout.Infinite, ct);
                }
            };

            await h.Engine.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: maxLength));
            var generation = h.Engine.CurrentStatus.SessionGeneration;
            await firstStarted.Task.WaitAsync(Timeout);
            await h.Status.WaitForStateAsync(PlaybackState.Playing, Timeout, generation);

            await h.Engine.StopAsync();
            var stopped = await h.Status.WaitForTerminalAsync(PlaybackState.Stopped, Timeout, generation);
            Assert.Equal(PlaybackState.Stopped, stopped.State);
            Assert.Equal(PlaybackState.Stopped, h.Engine.State);
            Assert.True(h.Provider.StopCalls >= 1);
            Assert.True(h.Output.StopCalls >= 1);
            Assert.Equal(0, h.Output.CompletedCount);
            Assert.Equal(1, h.Output.PlayCalls);
            Assert.False(h.Output.IsPlaying);

            h.Output.PlayHandler = null;
            await h.Engine.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: maxLength));
            var generation2 = h.Engine.CurrentStatus.SessionGeneration;
            Assert.True(generation2 > generation);
            var completed = await h.Status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation2);
            Assert.Equal(PlaybackState.Completed, completed.State);
            Assert.Equal(segments.Count, h.Output.CompletedCount);
            Assert.Equal(expected, EngineHarness.Hashes(h.Output.CompletedBuffers));
            Assert.Empty(h.Status.Errors);

            scope.SetVoice(h.Provider.CurrentVoiceId);
            scope.Log("generacion_detenida", generation);
            scope.Log("generacion_reinicio", generation2);
            scope.Log("fragmentos_reproducidos_tras_reinicio", h.Output.CompletedCount);
        });
    }

    [Fact]
    public async Task Cancelacion_por_token_del_llamador_detiene_la_sesion_y_permite_reintentar()
    {
        await Evidence.RunAsync("A-08 cancelación por token", async scope =>
        {
            await using var h = new EngineHarness();
            scope.SetProvider(h.Provider.Id);
            scope.SetNotes("Proveedor sintético de prueba (no TTS real); cancelación con token del llamador.");

            const string text = "Primera frase cancelable. Segunda frase cancelable. Tercera frase cancelable.";
            const int maxLength = 42;
            var segments = EngineHarness.Segment(text, maxLength);
            var expected = EngineHarness.ExpectedHashes(h.Provider, segments);

            using (var preCanceled = new CancellationTokenSource())
            {
                preCanceled.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    h.Engine.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: maxLength), preCanceled.Token));
            }

            Assert.Equal(PlaybackState.Idle, h.Engine.State);
            Assert.Equal(0, h.Output.PlayCalls);
            Assert.Empty(h.Provider.SynthesizedRequests);

            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            h.Output.PlayHandler = async (_, index, ct) =>
            {
                if (index == 0)
                {
                    started.TrySetResult();
                    await Task.Delay(System.Threading.Timeout.Infinite, ct);
                }
            };

            using var cts = new CancellationTokenSource();
            await h.Engine.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: maxLength), cts.Token);
            var generation = h.Engine.CurrentStatus.SessionGeneration;
            await started.Task.WaitAsync(Timeout);
            await h.Status.WaitForStateAsync(PlaybackState.Playing, Timeout, generation);

            cts.Cancel();
            var stopped = await h.Status.WaitForTerminalAsync(PlaybackState.Stopped, Timeout, generation);
            Assert.Equal(PlaybackState.Stopped, stopped.State);
            Assert.Equal(PlaybackState.Stopped, h.Engine.State);
            Assert.Equal(0, h.Output.CompletedCount);
            Assert.True(h.Output.StopCalls >= 1);

            h.Output.PlayHandler = null;
            await h.Engine.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: maxLength));
            var generation2 = h.Engine.CurrentStatus.SessionGeneration;
            Assert.True(generation2 > generation);
            var completed = await h.Status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation2);
            Assert.Equal(PlaybackState.Completed, completed.State);
            Assert.Equal(segments.Count, h.Output.CompletedCount);
            Assert.Equal(expected, EngineHarness.Hashes(h.Output.CompletedBuffers));

            scope.SetVoice(h.Provider.CurrentVoiceId);
            scope.Log("token_precancelado", "OperationCanceledException sin iniciar sesión");
            scope.Log("cancelacion_en_vuelo", stopped.State);
            scope.Log("reintento", completed.State);
        });
    }

    [Fact]
    public async Task Error_de_sintesis_reporta_el_fallo_y_permite_reintentar()
    {
        await Evidence.RunAsync("A-09 error de síntesis y recuperación", async scope =>
        {
            await using var h = new EngineHarness();
            scope.SetProvider(h.Provider.Id);
            scope.SetNotes("Proveedor sintético de prueba (no TTS real); fallo de síntesis controlado.");

            const string text = "Frase única para el fallo de síntesis.";
            var segments = EngineHarness.Segment(text, 100);
            Assert.Single(segments);
            var expected = EngineHarness.ExpectedHashes(h.Provider, segments);

            var failSynthesis = 1;
            h.Provider.SynthesizeHook = (_, _) => Volatile.Read(ref failSynthesis) == 1
                ? Task.FromException(new InvalidOperationException("Fallo de síntesis controlado."))
                : Task.CompletedTask;

            await h.Engine.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: 100));
            var generation = h.Engine.CurrentStatus.SessionGeneration;
            var failed = await h.Status.WaitForTerminalAsync(PlaybackState.Error, Timeout, generation);

            Assert.Equal(PlaybackState.Error, failed.State);
            Assert.Equal(PlaybackState.Error, h.Engine.State);
            Assert.NotEmpty(h.Status.Errors);
            Assert.Contains(h.Status.Errors, e => e.Message.Contains("Error al sintetizar", StringComparison.Ordinal));
            Assert.Equal(0, h.Output.PlayCalls);
            Assert.Equal(0, h.Output.CompletedCount);
            Assert.True(h.Provider.StopCalls >= 1);

            var errorsBefore = h.Status.Errors.Count;
            Volatile.Write(ref failSynthesis, 0);
            await h.Engine.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: 100));
            var generation2 = h.Engine.CurrentStatus.SessionGeneration;
            Assert.True(generation2 > generation);
            var completed = await h.Status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation2);
            Assert.Equal(PlaybackState.Completed, completed.State);
            Assert.Equal(1, h.Output.CompletedCount);
            Assert.Equal(expected, EngineHarness.Hashes(h.Output.CompletedBuffers));
            Assert.Equal(errorsBefore, h.Status.Errors.Count);

            scope.SetVoice(h.Provider.CurrentVoiceId);
            scope.Log("errores_reportados", h.Status.Errors.Count);
            scope.Log("primer_error", h.Status.Errors[0].Message);
            scope.Log("recuperacion", completed.State);
        });
    }

    [Fact]
    public async Task Error_de_salida_de_audio_reporta_el_fallo_y_permite_reintentar()
    {
        await Evidence.RunAsync("A-10 error de salida y recuperación", async scope =>
        {
            await using var h = new EngineHarness();
            scope.SetProvider(h.Provider.Id);
            scope.SetNotes("Proveedor sintético de prueba (no TTS real); fallo de salida controlado.");

            const string text = "Primera frase con salida fallida. Segunda frase con salida fallida.";
            const int maxLength = 45;
            var segments = EngineHarness.Segment(text, maxLength);
            Assert.Equal(2, segments.Count);
            var expected = EngineHarness.ExpectedHashes(h.Provider, segments);

            var failOutput = 1;
            h.Output.PlayHandler = (_, _, _) => Volatile.Read(ref failOutput) == 1
                ? Task.FromException(new InvalidOperationException("Fallo de salida controlado."))
                : Task.CompletedTask;

            await h.Engine.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: maxLength));
            var generation = h.Engine.CurrentStatus.SessionGeneration;
            var failed = await h.Status.WaitForTerminalAsync(PlaybackState.Error, Timeout, generation);

            Assert.Equal(PlaybackState.Error, failed.State);
            Assert.Contains(h.Status.Errors, e => e.Message.Contains("Error al reproducir", StringComparison.Ordinal));
            Assert.Equal(0, h.Output.CompletedCount);

            QueryErrors(scope, h);
            Volatile.Write(ref failOutput, 0);
            await h.Engine.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: maxLength));
            var generation2 = h.Engine.CurrentStatus.SessionGeneration;
            Assert.True(generation2 > generation);
            var completed = await h.Status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation2);
            Assert.Equal(PlaybackState.Completed, completed.State);
            Assert.Equal(2, h.Output.CompletedCount);
            Assert.Equal(expected, EngineHarness.Hashes(h.Output.CompletedBuffers));

            scope.SetVoice(h.Provider.CurrentVoiceId);
            scope.Log("recuperacion", completed.State);
        });
    }

    private static void QueryErrors(ScenarioScope scope, EngineHarness h)
    {
        foreach (var error in h.Status.Errors)
            scope.Log("error", error.Message);
    }

    [Fact]
    public async Task Archivos_temporales_de_sintesis_se_liberan_al_completar_y_al_detener()
    {
        await Evidence.RunAsync("A-11 liberación de temporales", async scope =>
        {
            var directory = Path.Combine(Path.GetTempPath(),
                "lector-integracion-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var baselineCount = TempAudioFileStream.ActiveCount;
            var baselineBytes = TempAudioFileStream.ActiveBytes;
            try
            {
                await using var h = new EngineHarness(tempDirectory: directory);
                scope.SetProvider(h.Provider.Id);
                scope.SetNotes("Proveedor sintético de prueba con TempAudioFileStream; directorio temporal aislado.");

                const string text = "Uno temporal. Dos temporal. Tres temporal.";
                const int maxLength = 20;
                var segments = EngineHarness.Segment(text, maxLength);
                var expected = EngineHarness.ExpectedHashes(h.Provider, segments);

                var sawOpenTempFile = false;
                h.Output.PlayHandler = (_, _, _) =>
                {
                    if (Directory.GetFiles(directory, "lector-tts-*.wav").Length > 0)
                        sawOpenTempFile = true;
                    return Task.CompletedTask;
                };

                await h.Engine.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: maxLength));
                var generation = h.Engine.CurrentStatus.SessionGeneration;
                var completed = await h.Status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation);
                Assert.Equal(PlaybackState.Completed, completed.State);
                Assert.True(sawOpenTempFile, "No se observó ningún archivo temporal abierto durante la reproducción.");
                Assert.Equal(expected, EngineHarness.Hashes(h.Output.CompletedBuffers));
                Assert.Empty(Directory.GetFiles(directory));
                Assert.Equal(baselineCount, TempAudioFileStream.ActiveCount);
                Assert.Equal(baselineBytes, TempAudioFileStream.ActiveBytes);

                var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var blockIndex = h.Output.PlayCalls;
                h.Output.PlayHandler = async (_, index, ct) =>
                {
                    if (index == blockIndex)
                    {
                        started.TrySetResult();
                        await Task.Delay(System.Threading.Timeout.Infinite, ct);
                    }
                };

                await h.Engine.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: maxLength));
                var generation2 = h.Engine.CurrentStatus.SessionGeneration;
                await started.Task.WaitAsync(Timeout);
                await h.Status.WaitForStateAsync(PlaybackState.Playing, Timeout, generation2);
                await h.Engine.StopAsync();
                var stopped = await h.Status.WaitForTerminalAsync(PlaybackState.Stopped, Timeout, generation2);
                Assert.Equal(PlaybackState.Stopped, stopped.State);
                Assert.Empty(Directory.GetFiles(directory));
                Assert.Equal(baselineCount, TempAudioFileStream.ActiveCount);
                Assert.Equal(baselineBytes, TempAudioFileStream.ActiveBytes);

                scope.Log("fragmentos", segments.Count);
                scope.Log("temporales_restantes", Directory.GetFiles(directory).Length);
                scope.Log("temporales_activos", TempAudioFileStream.ActiveCount - baselineCount);
            }
            finally
            {
                try { Directory.Delete(directory, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        });
    }
}
