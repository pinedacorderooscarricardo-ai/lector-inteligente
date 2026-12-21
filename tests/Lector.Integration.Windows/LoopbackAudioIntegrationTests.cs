using System.Diagnostics;
using Lector.App.Speech;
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
/// FASE H — validación objetiva del audio realmente entregado al endpoint de
/// salida de Windows (clase D/E). La captura es WASAPI loopback en modo
/// compartido sobre el endpoint de reproducción por defecto, con el formato de
/// mezcla del sistema: exige un dispositivo de audio y no se ejecuta en CI.
/// Comprueba existencia de señal, contenido (frecuencia del tono de calibración)
/// y duración activa; las discontinuidades o huecos que reporte el motor se
/// registran como evidencia y no se ocultan. No evalúa calidad perceptual.
/// </summary>
[Trait("Clase", "D")]
public sealed class LoopbackAudioIntegrationTests
{
    private const string LoopbackConfiguration =
        "WASAPI loopback (AUDCLNT_STREAMFLAGS_LOOPBACK), modo compartido, endpoint de reproducción " +
        "por defecto (eRender/eMultimedia), formato de mezcla del sistema (AUDCLNT_STREAMFLAGS_LOOPBACK).";

    private static readonly TimeSpan PlayGuard = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan ConditionGuard = TimeSpan.FromSeconds(90);
    private readonly ITestOutputHelper _output;

    public LoopbackAudioIntegrationTests(ITestOutputHelper output) => _output = output;

    private bool SkipWithoutAudio(ScenarioScope scope)
    {
        if (WindowsEnvironment.HasAudioOutput)
            return false;
        scope.Skip($"Sin endpoint de salida de audio ({WindowsEnvironment.DescribeAudioOutput()}).");
        _output.WriteLine("OMITIDA: sin dispositivo de salida de audio.");
        return true;
    }

    private bool TryStartCapture(ScenarioScope scope, WasapiLoopbackCapture capture)
    {
        try
        {
            capture.Start();
            return true;
        }
        catch (Exception ex)
        {
            scope.Skip($"Captura loopback no disponible en este host: {ex.Message}");
            _output.WriteLine("OMITIDA: " + ex.Message);
            return false;
        }
    }

    private static SapiSpeechEngine? TryCreateSapi()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        try { return new SapiSpeechEngine(); }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// Frecuencia estimada de un tono a partir de la mediana de los periodos
    /// entre cruces ascendentes por cero con histéresis. Robusta frente a
    /// discontinuidades puntuales, que quedan como periodos atípicos.
    /// </summary>
    private static double EstimateToneFrequencyHz(float[] samples, int sampleRate)
    {
        if (samples.Length < 16 || sampleRate <= 0)
            return 0;
        const float threshold = 0.01f;
        var crossings = new List<int>();
        var lastSign = 0;
        for (var i = 0; i < samples.Length; i++)
        {
            var value = samples[i];
            if (value > threshold)
            {
                if (lastSign < 0)
                    crossings.Add(i);
                lastSign = 1;
            }
            else if (value < -threshold)
            {
                lastSign = -1;
            }
        }

        if (crossings.Count < 4)
            return 0;
        var periods = new List<int>(crossings.Count - 1);
        for (var i = 1; i < crossings.Count; i++)
            periods.Add(crossings[i] - crossings[i - 1]);
        periods.Sort();
        var median = periods[periods.Count / 2];
        return median > 0 ? sampleRate / (double)median : 0;
    }

    private static void LogLoopback(ScenarioScope scope, LoopbackCaptureResult result, SignalMetrics metrics)
    {
        var active = metrics.Duration - metrics.LeadingSilence - metrics.TrailingSilence;
        scope.Log("configuracion_loopback", LoopbackConfiguration);
        scope.Log("salida_audio", WindowsEnvironment.DescribeAudioOutput());
        scope.Log("formato_loopback", result.FormatDescription);
        scope.Log("paquetes_loopback", result.Packets);
        scope.Log("paquetes_discontinuos", result.DiscontinuityPackets);
        scope.Log("fotogramas_recibidos", result.ReceivedFrames);
        scope.Log("fotogramas_silencio", result.SilentFrames);
        scope.Log("fotogramas_ausentes", result.MissingFrames);
        scope.Log("reinicios_posicion", result.PositionResets);
        scope.Log("captura_truncada", result.Truncated);
        scope.Log("capturado_ms", Math.Round(result.Duration.TotalMilliseconds, 1));
        scope.Log("recibido_ms", Math.Round(result.ReceivedDuration.TotalMilliseconds, 1));
        scope.Log("pico_loopback", Math.Round(metrics.Peak, 4));
        scope.Log("rms_loopback", Math.Round(metrics.Rms, 4));
        scope.Log("regiones_activas", metrics.ActiveRegions);
        scope.Log("silencio_interno_max_ms", Math.Round(metrics.MaxInternalSilence.TotalMilliseconds, 1));
        scope.Log("duracion_activa_ms", Math.Round(active.TotalMilliseconds, 1));
    }

    [Fact]
    public async Task D20_Captura_loopback_detecta_el_tono_de_calibracion_reproducido()
    {
        await Evidence.RunAsync("D-20 captura loopback del tono reproducido por WindowsAudioOutput", async scope =>
        {
            scope.SetNotes(
                "Tono de calibración de 1000 Hz (no es TTS): valida que la salida real de Windows entrega " +
                "la señal al endpoint y que la captura loopback la mide.");
            if (SkipWithoutAudio(scope))
                return;

            using var capture = new WasapiLoopbackCapture();
            if (!TryStartCapture(scope, capture))
                return;

            const int sampleRate = 48000;
            const double toneFrequency = 1000;
            var tone = new float[(int)(sampleRate * 2.5)];
            for (var i = 0; i < tone.Length; i++)
                tone[i] = (float)(0.25 * Math.Sin(2 * Math.PI * toneFrequency * i / sampleRate));
            var wav = PcmCapture.ToPcm16Wav(tone, sampleRate);
            var source = WavSignalAnalyzer.Analyze(wav);
            Assert.True(source.Metrics.HasSignal);

            await using var output = new WindowsAudioOutput();
            var sw = Stopwatch.StartNew();
            await output.PlayAsync(new MemoryStream(wav)).WaitAsync(PlayGuard);
            sw.Stop();
            var result = capture.Stop();

            Assert.True(sw.Elapsed > TimeSpan.FromMilliseconds(300),
                $"La reproducción terminó en {sw.Elapsed}: no hubo audio real.");
            Assert.Equal(0, output.PlaybackErrors);
            Assert.True(result.Packets > 0, "La captura loopback no recibió ningún paquete del endpoint.");
            Assert.False(result.Truncated);

            var metrics = PcmSignalAnalyzer.Analyze(result.MonoSamples, result.SampleRate);
            Assert.True(metrics.HasSignal,
                $"La captura loopback no contiene señal (pico={metrics.Peak:F4}, regiones={metrics.ActiveRegions}).");
            Assert.True(metrics.Peak > 0.01, $"Pico demasiado bajo en la captura: {metrics.Peak:F4}.");
            var measuredFrequency = EstimateToneFrequencyHz(result.MonoSamples, result.SampleRate);
            Assert.InRange(measuredFrequency, 850, 1150);
            var active = metrics.Duration - metrics.LeadingSilence - metrics.TrailingSilence;
            Assert.True(active > TimeSpan.FromMilliseconds(250),
                $"Señal activa capturada demasiado corta: {active.TotalMilliseconds:F0} ms.");

            var trimmed = PcmCapture.TrimActiveRegion(result.MonoSamples, result.SampleRate);
            scope.SaveAudio("D-20-loopback-tono-1000Hz", PcmCapture.ToPcm16Wav(trimmed, result.SampleRate));

            scope.Log("frecuencia_tono_hz", toneFrequency);
            scope.Log("frecuencia_medida_hz", Math.Round(measuredFrequency, 1));
            scope.Log("duracion_fuente_ms", Math.Round(source.Metrics.Duration.TotalMilliseconds, 1));
            scope.Log("reproduccion_ms", sw.ElapsedMilliseconds);
            scope.Log("duracion_reportada_ms", Math.Round(output.Duration.TotalMilliseconds, 1));
            scope.Log("errores_reproductor", output.PlaybackErrors);
            LogLoopback(scope, result, metrics);
        });
    }

    [Fact]
    public async Task D21_Captura_loopback_del_pipeline_SAPI_detecta_audio_real()
    {
        await Evidence.RunAsync("D-21 captura loopback del pipeline SAPI con salida real", async scope =>
        {
            scope.SetNotes(
                "Flujo completo con SAPI real, SpeechPlaybackEngine real y WindowsAudioOutput real; " +
                "la captura loopback valida que el audio de todos los fragmentos llega al endpoint.");
            await using var engine = TryCreateSapi();
            if (engine is null)
            {
                scope.Skip("SAPI no disponible en el host (sin voces instaladas o motor no utilizable).");
                _output.WriteLine("OMITIDA: SAPI no disponible.");
                return;
            }

            scope.SetProvider(engine.Id);
            if (SkipWithoutAudio(scope))
                return;

            var voice = await WindowsEnvironment.PickOfflineVoiceAsync(engine).WaitAsync(ConditionGuard);
            if (voice is not null)
                scope.SetVoice(voice);

            using var capture = new WasapiLoopbackCapture();
            if (!TryStartCapture(scope, capture))
                return;

            const string text =
                "La captura loopback comprueba que el audio del lector llega a la salida de Windows. " +
                "La segunda frase confirma que el pipeline encadena los fragmentos.";
            const int maxLength = 62;
            var segments = new LinguisticSegmenter().Segment(text, maxLength);
            Assert.True(segments.Count >= 2, $"Se esperaban al menos 2 fragmentos, fueron {segments.Count}.");

            var output = new WindowsAudioOutput();
            try
            {
                await using (var playback = new SpeechPlaybackEngine(engine, output,
                    new LinguisticSegmenter(), new SpeechEngineCoordinator()))
                {
                    using var status = new StatusRecorder(playback);
                    var sw = Stopwatch.StartNew();
                    await playback.PlayAsync(new PlaybackRequest(text, VoiceId: voice,
                        MaxFragmentLength: maxLength)).WaitAsync(PlayGuard);
                    var generation = playback.CurrentStatus.SessionGeneration;
                    var completed = await status.WaitForTerminalAsync(PlaybackState.Completed, PlayGuard, generation);
                    sw.Stop();
                    var result = capture.Stop();

                    Assert.Equal(PlaybackState.Completed, completed.State);
                    Assert.Equal(segments.Count, completed.TotalFragments);
                    Assert.Equal(segments.Count - 1, completed.CurrentFragment);
                    Assert.Empty(status.Errors);
                    Assert.Equal(0, output.PlaybackErrors);
                    Assert.True(sw.Elapsed > TimeSpan.FromMilliseconds(300),
                        $"El pipeline terminó en {sw.Elapsed}: no hubo audio real.");
                    Assert.True(result.Packets > 0, "La captura loopback no recibió ningún paquete del endpoint.");
                    Assert.False(result.Truncated);

                    var metrics = PcmSignalAnalyzer.Analyze(result.MonoSamples, result.SampleRate);
                    Assert.True(metrics.HasSignal,
                        $"La captura loopback no contiene señal (pico={metrics.Peak:F4}, regiones={metrics.ActiveRegions}).");
                    var active = metrics.Duration - metrics.LeadingSilence - metrics.TrailingSilence;
                    Assert.True(active > TimeSpan.FromMilliseconds(300),
                        $"Señal activa capturada demasiado corta: {active.TotalMilliseconds:F0} ms.");

                    var trimmed = PcmCapture.TrimActiveRegion(result.MonoSamples, result.SampleRate);
                    scope.SaveAudio("D-21-loopback-pipeline-sapi", PcmCapture.ToPcm16Wav(trimmed, result.SampleRate));

                    scope.Log("caracteres", text.Length);
                    scope.Log("fragmentos", segments.Count);
                    scope.Log("fragmentos_completados", completed.TotalFragments);
                    scope.Log("estados", string.Join("->", status.Statuses.Select(s => s.State).Distinct()));
                    scope.Log("reproduccion_ms", sw.ElapsedMilliseconds);
                    scope.Log("errores_motor", status.Errors.Count);
                    scope.Log("errores_reproductor", output.PlaybackErrors);
                    LogLoopback(scope, result, metrics);
                }
            }
            finally
            {
                // La salida se libera de forma acotada tras detener el pipeline.
                await output.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));
            }
        });
    }
}
