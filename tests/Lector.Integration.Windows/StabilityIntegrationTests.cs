using System.Diagnostics;
using Lector.Cli;
using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Integration.Support;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;
using Xunit.Abstractions;

namespace Lector.Integration.Windows;

/// <summary>
/// FASE G (estabilidad de duración controlada) con SAPI real: varias sesiones
/// consecutivas y cambios repetidos de voz sobre la misma instancia del motor.
/// Registra memoria inicial/final, pico del proceso, excepciones, sesiones
/// fallidas, fragmentos reproducidos y tiempos de respuesta. La memoria se
/// registra como evidencia de apoyo: un único valor no demuestra ni descarta
/// fugas (no se afirma ausencia de fugas por esta prueba).
///
/// Las rutas de pausa, salto y cancelación se cubren por separado en
/// <see cref="SapiPipelineIntegrationTests"/>: combinar todas ellas en una sola
/// prueba interactuó con SAPI de forma que bloqueó el host de pruebas (incidente
/// registrado en docs/informes/integracion-audio-2026-12-17.md); esta versión
/// acota cada espera y la liberación final para que un cuelgue del proveedor
/// falle la prueba en vez de colgar la suite.
/// </summary>
[Trait("Clase", "B")]
public sealed class StabilityIntegrationTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(3);
    private readonly ITestOutputHelper _output;

    public StabilityIntegrationTests(ITestOutputHelper output) => _output = output;

    private const string Text =
        "El lector inteligente procesa el texto por fragmentos. Cada frase se convierte en audio real. " +
        "La cola mantiene el orden del documento. El motor libera cada búfer al reproducirlo. " +
        "La siguiente sesión empieza con el motor limpio. Ninguna parte del texto se pierde.";

    [Fact]
    public async Task B30_Estabilidad_multisesion_con_SAPI_real()
    {
        await Evidence.RunAsync("B-30 estabilidad multisesión SAPI", async scope =>
        {
            SapiSpeechEngine? engine = null;
            if (OperatingSystem.IsWindows())
            {
                try { engine = new SapiSpeechEngine(); }
                catch (Exception) { }
            }

            if (engine is null)
            {
                scope.Skip("SAPI no disponible en el host.");
                _output.WriteLine("OMITIDA: SAPI no disponible.");
                return;
            }

            var output = new CapturingAudioOutput();
            var playback = new SpeechPlaybackEngine(engine, output,
                new LinguisticSegmenter(), new SpeechEngineCoordinator());
            var status = new StatusRecorder(playback);
            try
            {
                scope.SetProvider(engine.Id);
                var voices = (await engine.GetAvailableVoicesAsync().WaitAsync(Timeout))
                    .Where(v => v.IsOffline).Select(v => v.Id).ToArray();
                if (voices.Length == 0)
                {
                    scope.Skip("SAPI sin voces locales.");
                    return;
                }

                await engine.SelectVoiceAsync(voices[0]).WaitAsync(Timeout);
                scope.SetVoice(voices[0]);

                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                var memoryBefore = GC.GetTotalMemory(forceFullCollection: true);
                var process = Process.GetCurrentProcess();
                process.Refresh();
                var workingBefore = process.WorkingSet64;

                var failures = 0;
                var sessionsCompleted = 0;
                var playedFragments = 0;
                var expectedFragments = 0;
                var responseTimes = new List<double>();

                for (var session = 0; session < 4; session++)
                {
                    try
                    {
                        var voice = voices[session % voices.Length];
                        await engine.SelectVoiceAsync(voice).WaitAsync(Timeout);
                        var segments = new LinguisticSegmenter().Segment(Text, 90);
                        var clock = Stopwatch.StartNew();
                        await playback.PlayAsync(new PlaybackRequest(Text, VoiceId: voice,
                            MaxFragmentLength: 90)).WaitAsync(Timeout);
                        var generation = playback.CurrentStatus.SessionGeneration;
                        var terminal = await status.WaitForTerminalAsync(Timeout, generation);
                        clock.Stop();

                        if (terminal.State != PlaybackState.Completed) failures++;
                        else sessionsCompleted++;
                        playedFragments += output.CompletedCount;
                        expectedFragments += segments.Count;
                        responseTimes.Add(clock.Elapsed.TotalMilliseconds);
                        scope.Log($"sesion_{session + 1}",
                            $"{terminal.State} voz={voice} fragmentos={segments.Count} ms={clock.ElapsedMilliseconds}");
                    }
                    catch (Exception ex)
                    {
                        failures++;
                        scope.Log($"sesion_{session + 1}_excepcion", ex.GetType().Name + ": " + ex.Message);
                    }
                }

                process.Refresh();
                var workingAfter = process.WorkingSet64;
                var peakWorking = process.PeakWorkingSet64;
                var memoryAfter = GC.GetTotalMemory(forceFullCollection: true);

                Assert.Equal(0, failures);
                Assert.Equal(4, sessionsCompleted);
                Assert.True(playedFragments >= expectedFragments,
                    $"Reproducidos {playedFragments} < esperados {expectedFragments}.");

                // Guarda muy holgada: no es una prueba de fugas, solo detecta un
                // crecimiento desmesurado durante la sesión de estabilidad.
                Assert.True(workingAfter - workingBefore < 512L * 1024 * 1024,
                    $"Crecimiento de memoria de trabajo desmedido: {(workingAfter - workingBefore) / (1024 * 1024)} MB.");

                scope.Log("memoria_gestionada_inicial_bytes", memoryBefore);
                scope.Log("memoria_gestionada_final_bytes", memoryAfter);
                scope.Log("memoria_trabajo_inicial_bytes", workingBefore);
                scope.Log("memoria_trabajo_final_bytes", workingAfter);
                scope.Log("pico_memoria_trabajo_bytes", peakWorking);
                scope.Log("sesiones_completadas", sessionsCompleted);
                scope.Log("sesiones_fallidas", failures);
                scope.Log("fragmentos_reproducidos", playedFragments);
                scope.Log("fragmentos_esperados", expectedFragments);
                scope.Log("tiempos_respuesta_ms", string.Join(",", responseTimes.Select(t => t.ToString("F0"))));
            }
            finally
            {
                status.Dispose();
                // Liberación acotada: un cuelgue del proveedor falla aquí en vez
                // de dejar la suite esperando indefinidamente.
                await playback.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(60));
                await output.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));
                await engine.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));
            }
        });
    }
}
