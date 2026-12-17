using System.Diagnostics;
using System.Speech.Synthesis;
using Lector.Cli;
using Lector.Core.Abstractions;
using Lector.Integration.Support;
using Lector.Shared.Models;
using Xunit;
using Xunit.Abstractions;

namespace Lector.Integration.Windows;

/// <summary>
/// Integración real del motor SAPI de Windows (clase B): usa
/// <see cref="SapiSpeechEngine"/>, la misma implementación de producción que la
/// CLI, contra las voces instaladas del sistema. No hay dobles: se valida el WAV
/// generado con métricas objetivas y, cuando la máquina tiene endpoint de audio,
/// la reproducción audible (clase D dentro de esta clase de pruebas).
/// Si el host no tiene SAPI utilizable, cada escenario queda registrado como
/// omitido con su motivo, nunca como superado.
/// </summary>
[Trait("Clase", "B")]
public sealed class SapiSpeechEngineIntegrationTests
{
    private static readonly TimeSpan SynthesisGuard = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan PlaybackGuard = TimeSpan.FromMinutes(2);
    private readonly ITestOutputHelper _output;

    public SapiSpeechEngineIntegrationTests(ITestOutputHelper output) => _output = output;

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

    private bool SkipWithoutAudio(ScenarioScope scope)
    {
        if (WindowsEnvironment.HasAudioOutput)
            return false;
        scope.Skip($"Sin endpoint de salida de audio ({WindowsEnvironment.DescribeAudioOutput()}).");
        _output.WriteLine("OMITIDA: sin dispositivo de salida de audio.");
        return true;
    }

    [Fact]
    public async Task B01_Inicializa_y_enumera_las_voces_reales_del_sistema()
    {
        await Evidence.RunAsync("B-01 SAPI inicializa y enumera voces", async scope =>
        {
            await using var engine = TryCreate();
            if (engine is null) { SkipWithoutSapi(scope); return; }
            scope.SetProvider(engine.Id);

            Assert.Equal("sapi-windows", engine.Id);
            Assert.Equal("Windows", engine.Platform);
            Assert.False(engine.RequiresInternet);

            var voices = await engine.GetAvailableVoicesAsync();
            Assert.NotEmpty(voices);
            Assert.All(voices, v =>
            {
                Assert.Equal(engine.Id, v.EngineId);
                Assert.Equal("Windows", v.Platform);
                Assert.False(string.IsNullOrWhiteSpace(v.Id));
                Assert.False(string.IsNullOrWhiteSpace(v.Culture));
            });
            Assert.Contains(voices, v => v.IsOffline);

            // Oráculo independiente: System.Speech enumera el mismo catálogo
            // instalado; el motor no puede inventar voces que SAPI no tenga.
            using var oracle = new SpeechSynthesizer();
            var installed = oracle.GetInstalledVoices().Where(v => v.Enabled)
                .Select(v => v.VoiceInfo.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            Assert.All(voices, v => Assert.Contains(v.Id, installed));

            scope.SetVoice(engine.CurrentVoiceId);
            scope.Log("voces", voices.Count);
            scope.Log("offline", voices.Count(v => v.IsOffline));
            scope.Log("voz_actual", engine.CurrentVoiceId);
            scope.Log("culturas", string.Join(",", voices.Select(v => v.Culture).Distinct()));
        });
    }

    [Fact]
    public async Task B02_Selecciona_una_voz_y_la_sintesis_la_utiliza()
    {
        await Evidence.RunAsync("B-02 SAPI selección de voz", async scope =>
        {
            await using var engine = TryCreate();
            if (engine is null) { SkipWithoutSapi(scope); return; }
            scope.SetProvider(engine.Id);

            var voices = (await engine.GetAvailableVoicesAsync()).Where(v => v.IsOffline).ToArray();
            if (voices.Length == 0) { scope.Skip("SAPI sin voces locales (solo voces de nube)."); return; }

            await engine.SelectVoiceAsync(voices[0].Id);
            Assert.Equal(voices[0].Id, engine.CurrentVoiceId);

            var first = await WindowsEnvironment.ReadAllAsync(
                await engine.SynthesizeAsync(new SpeechRequest("Prueba de selección de voz.")));

            if (voices.Length == 1)
            {
                scope.SetVoice(voices[0].Id);
                scope.Skip("Solo hay una voz local instalada: no se puede comparar la síntesis entre voces.");
                return;
            }

            await engine.SelectVoiceAsync(voices[1].Id);
            Assert.Equal(voices[1].Id, engine.CurrentVoiceId);
            var second = await WindowsEnvironment.ReadAllAsync(
                await engine.SynthesizeAsync(new SpeechRequest("Prueba de selección de voz.")));

            Assert.NotEqual(EngineHarnessHashes.Hash(first), EngineHarnessHashes.Hash(second));

            scope.SetVoice(voices[1].Id);
            scope.Log("voz_1", voices[0].Id);
            scope.Log("voz_2", voices[1].Id);
            scope.Log("wav_1_bytes", first.Length);
            scope.Log("wav_2_bytes", second.Length);
        });
    }

    [Fact]
    public async Task B03_Sintetiza_un_WAV_real_con_senal_y_formato_valido()
    {
        await Evidence.RunAsync("B-03 SAPI síntesis real", async scope =>
        {
            await using var engine = TryCreate();
            if (engine is null) { SkipWithoutSapi(scope); return; }
            scope.SetProvider(engine.Id);
            var voice = await WindowsEnvironment.PickOfflineVoiceAsync(engine);
            if (voice is not null) { await engine.SelectVoiceAsync(voice); scope.SetVoice(voice); }

            const string text = "La primera frase abre la lectura. La segunda frase continúa el texto.";
            var sw = Stopwatch.StartNew();
            var wav = await WindowsEnvironment.ReadAllAsync(
                await engine.SynthesizeAsync(new SpeechRequest(text))).WaitAsync(SynthesisGuard);
            sw.Stop();

            var audio = WavSignalAnalyzer.Analyze(wav);
            Assert.Contains(audio.FormatTag, new[] { 1, 3 });
            Assert.True(audio.SampleRate >= 8000, $"Frecuencia inesperada: {audio.SampleRate}.");
            Assert.True(audio.Channels >= 1);
            Assert.True(audio.Duration > TimeSpan.FromMilliseconds(300),
                $"Duración demasiado corta: {audio.Duration}.");
            Assert.True(audio.Metrics.HasSignal, "El WAV sintetizado no contiene señal.");
            Assert.True(audio.Metrics.NonSilentRatio > 0.2,
                $"Proporción con señal inesperadamente baja: {audio.Metrics.NonSilentRatio:F3}.");
            Assert.True(audio.Metrics.MaxInternalSilence < TimeSpan.FromSeconds(3),
                $"Silencio interno anómalo: {audio.Metrics.MaxInternalSilence}.");

            scope.SaveAudio("B-03-sapi-texto-normal", wav);
            scope.Log("texto_caracteres", text.Length);
            scope.Log("wav_bytes", wav.Length);
            scope.Log("duracion_ms", audio.Duration.TotalMilliseconds);
            scope.Log("rate_hz", audio.SampleRate);
            scope.Log("canales", audio.Channels);
            scope.Log("bits", audio.BitsPerSample);
            scope.Log("pico", audio.Metrics.Peak);
            scope.Log("rms", audio.Metrics.Rms);
            scope.Log("ratio_no_silencio", audio.Metrics.NonSilentRatio);
            scope.Log("sintesis_ms", sw.ElapsedMilliseconds);
        });
    }

    [Fact]
    public async Task B04_Velocidad_y_volumen_se_aplican_a_la_sintesis_real()
    {
        await Evidence.RunAsync("B-04 SAPI velocidad y volumen", async scope =>
        {
            await using var engine = TryCreate();
            if (engine is null) { SkipWithoutSapi(scope); return; }
            scope.SetProvider(engine.Id);
            var voice = await WindowsEnvironment.PickOfflineVoiceAsync(engine);
            if (voice is not null) { await engine.SelectVoiceAsync(voice); scope.SetVoice(voice); }

            const string text = "La lectura cambia de velocidad y de volumen en esta prueba concreta.";
            engine.SetRate(0.5);
            var slow = WavSignalAnalyzer.Analyze(await WindowsEnvironment.ReadAllAsync(
                await engine.SynthesizeAsync(new SpeechRequest(text))));
            engine.SetRate(2.0);
            var fast = WavSignalAnalyzer.Analyze(await WindowsEnvironment.ReadAllAsync(
                await engine.SynthesizeAsync(new SpeechRequest(text))));

            // La velocidad lenta debe producir audio claramente más largo que la rápida.
            Assert.True(slow.Duration > fast.Duration * 1.3,
                $"La velocidad no alteró la duración: lenta={slow.Duration}, rápida={fast.Duration}.");

            engine.SetRate(1.0);
            engine.SetVolume(0.2);
            var quiet = WavSignalAnalyzer.Analyze(await WindowsEnvironment.ReadAllAsync(
                await engine.SynthesizeAsync(new SpeechRequest(text))));
            engine.SetVolume(1.0);
            var loud = WavSignalAnalyzer.Analyze(await WindowsEnvironment.ReadAllAsync(
                await engine.SynthesizeAsync(new SpeechRequest(text))));

            Assert.True(loud.Metrics.Peak > quiet.Metrics.Peak,
                $"El volumen no alteró el pico: 0.2={quiet.Metrics.Peak:F3}, 1.0={loud.Metrics.Peak:F3}.");

            scope.Log("duracion_lenta_ms", slow.Duration.TotalMilliseconds);
            scope.Log("duracion_rapida_ms", fast.Duration.TotalMilliseconds);
            scope.Log("pico_volumen_02", quiet.Metrics.Peak);
            scope.Log("pico_volumen_10", loud.Metrics.Peak);
        });
    }

    [Fact]
    public async Task B05_Texto_extenso_se_sintetiza_completo_sin_errores()
    {
        await Evidence.RunAsync("B-05 SAPI texto extenso", async scope =>
        {
            await using var engine = TryCreate();
            if (engine is null) { SkipWithoutSapi(scope); return; }
            scope.SetProvider(engine.Id);
            var voice = await WindowsEnvironment.PickOfflineVoiceAsync(engine);
            if (voice is not null) { await engine.SelectVoiceAsync(voice); scope.SetVoice(voice); }

            var text = string.Join(" ", Enumerable.Repeat(
                "El lector inteligente procesa documentos extensos sin perder ninguna parte del contenido.", 18));
            Assert.True(text.Length > 1200);

            var wav = await WindowsEnvironment.ReadAllAsync(
                await engine.SynthesizeAsync(new SpeechRequest(text))).WaitAsync(SynthesisGuard);
            var audio = WavSignalAnalyzer.Analyze(wav);
            Assert.True(audio.Metrics.HasSignal);
            Assert.True(audio.Duration > TimeSpan.FromSeconds(5),
                $"Un texto de {text.Length} caracteres produjo solo {audio.Duration}.");

            scope.SaveAudio("B-05-sapi-texto-extenso", wav);
            scope.Log("caracteres", text.Length);
            scope.Log("duracion_ms", audio.Duration.TotalMilliseconds);
        });
    }

    [Fact]
    public async Task B06_Cancelacion_aborta_la_sintesis_y_el_motor_sigue_utilizable()
    {
        await Evidence.RunAsync("B-06 SAPI cancelación de síntesis", async scope =>
        {
            await using var engine = TryCreate();
            if (engine is null) { SkipWithoutSapi(scope); return; }
            scope.SetProvider(engine.Id);
            var voice = await WindowsEnvironment.PickOfflineVoiceAsync(engine);
            if (voice is not null) { await engine.SelectVoiceAsync(voice); scope.SetVoice(voice); }

            var longText = string.Join(" ", Enumerable.Repeat(
                "Texto largo para que la cancelación llegue en mitad de la síntesis real.", 40));
            using var cts = new CancellationTokenSource();
            // SAPI no expone progreso observable: la única forma de cancelar
            // «a mitad» sin esperas arbitrarias en bucle es un plazo acotado
            // muy inferior a la duración esperada del texto largo.
            cts.CancelAfter(TimeSpan.FromMilliseconds(300));
            var sw = Stopwatch.StartNew();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                engine.SynthesizeAsync(new SpeechRequest(longText), cts.Token)).WaitAsync(SynthesisGuard);
            sw.Stop();
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60),
                $"La cancelación tardó {sw.Elapsed} en atenderse.");

            // El motor queda reutilizable tras la cancelación.
            var wav = await WindowsEnvironment.ReadAllAsync(
                await engine.SynthesizeAsync(new SpeechRequest("La lectura continúa después de cancelar.")));
            Assert.True(WavSignalAnalyzer.Analyze(wav).Metrics.HasSignal);

            scope.Log("cancelacion_ms", sw.ElapsedMilliseconds);
            scope.Log("recuperacion", "síntesis posterior con señal correcta");
        });
    }

    [Fact]
    public async Task B07_Reproduce_por_el_dispositivo_de_audio_real()
    {
        await Evidence.RunAsync("B-07 SAPI reproducción audible", async scope =>
        {
            await using var engine = TryCreate();
            if (engine is null) { SkipWithoutSapi(scope); return; }
            scope.SetProvider(engine.Id);
            if (SkipWithoutAudio(scope)) return;
            var voice = await WindowsEnvironment.PickOfflineVoiceAsync(engine);
            if (voice is not null) { await engine.SelectVoiceAsync(voice); scope.SetVoice(voice); }

            var sw = Stopwatch.StartNew();
            await engine.SpeakAsync(new SpeechRequest("La primera frase abre la lectura.")).WaitAsync(PlaybackGuard);
            sw.Stop();

            // Una reproducción real ocupa el tiempo del audio; un no-op sería instantáneo.
            Assert.True(sw.Elapsed > TimeSpan.FromMilliseconds(300),
                $"La reproducción terminó en {sw.Elapsed}: no hubo audio real.");

            scope.Log("reproduccion_ms", sw.ElapsedMilliseconds);
            scope.Log("salida_audio", WindowsEnvironment.DescribeAudioOutput());
        });
    }

    [Fact]
    public async Task B08_Stop_corta_la_reproduccion_en_curso()
    {
        await Evidence.RunAsync("B-08 SAPI Stop durante reproducción", async scope =>
        {
            await using var engine = TryCreate();
            if (engine is null) { SkipWithoutSapi(scope); return; }
            scope.SetProvider(engine.Id);
            if (SkipWithoutAudio(scope)) return;
            var voice = await WindowsEnvironment.PickOfflineVoiceAsync(engine);
            if (voice is not null) { await engine.SelectVoiceAsync(voice); scope.SetVoice(voice); }

            var longText = string.Join(" ", Enumerable.Repeat(
                "Frase larga que se reproducirá hasta que la detención la corte.", 25));
            var sw = Stopwatch.StartNew();
            var speak = engine.SpeakAsync(new SpeechRequest(longText));
            // Ventana acotada para que la reproducción haya empezado antes de pedir Stop.
            await Task.Delay(500);
            engine.Stop();
            try { await speak.WaitAsync(TimeSpan.FromSeconds(30)); }
            catch (OperationCanceledException) { /* detención esperada */ }
            sw.Stop();

            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30),
                $"La detención tardó {sw.Elapsed} en surtir efecto.");

            var wav = await WindowsEnvironment.ReadAllAsync(
                await engine.SynthesizeAsync(new SpeechRequest("El motor funciona tras detener.")));
            Assert.True(WavSignalAnalyzer.Analyze(wav).Metrics.HasSignal);

            scope.Log("stop_ms", sw.ElapsedMilliseconds);
            scope.Log("motor_reutilizable", true);
        });
    }

    [Fact]
    public async Task B09_Liberacion_idempotente_y_operaciones_tras_liberar_fallan()
    {
        await Evidence.RunAsync("B-09 SAPI liberación de recursos", async scope =>
        {
            var engine = TryCreate();
            if (engine is null) { SkipWithoutSapi(scope); return; }
            scope.SetProvider(engine.Id);

            await engine.DisposeAsync();
            await engine.DisposeAsync(); // idempotente: no lanza ni libera dos veces

            await Assert.ThrowsAsync<ObjectDisposedException>(() => engine.GetAvailableVoicesAsync());
            await Assert.ThrowsAsync<ObjectDisposedException>(() =>
                engine.SynthesizeAsync(new SpeechRequest("Texto tras liberar.")));

            scope.Log("doble_dispose", "sin excepción");
            scope.Log("operaciones_tras_liberar", "ObjectDisposedException");
        });
    }
}

/// <summary>Hash del WAV completo, independiente de la clase A (no se importa su harness).</summary>
internal static class EngineHarnessHashes
{
    public static string Hash(byte[] bytes) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
}
