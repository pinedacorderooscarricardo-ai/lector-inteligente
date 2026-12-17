using System.Diagnostics;
using Lector.App.Speech;
using Lector.Cli;
using Lector.Integration.Support;
using Lector.Shared.Models;
using Xunit;
using Xunit.Abstractions;

namespace Lector.Integration.Windows;

/// <summary>
/// Integración real de <see cref="WindowsAudioOutput"/>, la salida de audio de
/// producción de la app en Windows (MediaPlayer). El código es el de
/// <c>src/Lector.App/Speech/WindowsAudioOutput.cs</c>, enlazado sin modificar.
/// Requiere un endpoint de salida de audio físico (clase D): sin él, cada
/// escenario queda omitido con su motivo.
/// </summary>
[Trait("Clase", "D")]
public sealed class WindowsAudioOutputIntegrationTests
{
    private static readonly TimeSpan PlayGuard = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ConditionGuard = TimeSpan.FromSeconds(60);

    private readonly ITestOutputHelper _output;

    public WindowsAudioOutputIntegrationTests(ITestOutputHelper output) => _output = output;

    private static SapiSpeechEngine? TryCreateEngine()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        try { return new SapiSpeechEngine(); }
        catch (Exception) { return null; }
    }

    private bool SkipWithoutAudio(ScenarioScope scope)
    {
        if (WindowsEnvironment.HasAudioOutput)
            return false;
        scope.Skip($"Sin endpoint de salida de audio ({WindowsEnvironment.DescribeAudioOutput()}).");
        _output.WriteLine("OMITIDA: sin dispositivo de salida de audio.");
        return true;
    }

    private bool SkipWithoutSapi(ScenarioScope scope)
    {
        scope.Skip("SAPI no disponible en el host.");
        _output.WriteLine("OMITIDA: SAPI no disponible.");
        return true;
    }

    private static async Task<byte[]> SynthesizeAsync(SapiSpeechEngine engine, string text)
    {
        var voice = await WindowsEnvironment.PickOfflineVoiceAsync(engine);
        if (voice is not null)
            await engine.SelectVoiceAsync(voice);
        return await WindowsEnvironment.ReadAllAsync(
            await engine.SynthesizeAsync(new SpeechRequest(text)));
    }

    [Fact]
    public async Task D01_Reproduce_un_WAV_de_SAPI_hasta_el_final()
    {
        await Evidence.RunAsync("D-01 salida Windows reproduce WAV", async scope =>
        {
            await using var engine = TryCreateEngine();
            if (engine is null) { SkipWithoutSapi(scope); return; }
            scope.SetProvider(engine.Id);
            if (SkipWithoutAudio(scope)) return;

            var wav = await SynthesizeAsync(engine, "La salida de audio de Windows reproduce este fragmento.");
            var analyzed = WavSignalAnalyzer.Analyze(wav);
            Assert.True(analyzed.Metrics.HasSignal);

            await using var output = new WindowsAudioOutput();
            var sw = Stopwatch.StartNew();
            await output.PlayAsync(new MemoryStream(wav)).WaitAsync(PlayGuard);
            sw.Stop();

            Assert.True(sw.Elapsed > TimeSpan.FromMilliseconds(300),
                $"La reproducción terminó en {sw.Elapsed}: no hubo audio real.");
            Assert.True(output.Duration > TimeSpan.Zero);
            Assert.Equal(0, output.PlaybackErrors);

            scope.Log("duracion_wav_ms", analyzed.Duration.TotalMilliseconds);
            scope.Log("reproduccion_ms", sw.ElapsedMilliseconds);
            scope.Log("duracion_reportada_ms", output.Duration.TotalMilliseconds);
            scope.Log("latencia_preparacion_ms", output.LastPrepareDuration.TotalMilliseconds);
            scope.Log("latencia_inicio_ms", output.LastStartLatency.TotalMilliseconds);
            scope.Log("salida_audio", WindowsEnvironment.DescribeAudioOutput());
        });
    }

    [Fact]
    public async Task D02_Pausa_y_reanuda_la_reproduccion_real()
    {
        await Evidence.RunAsync("D-02 pausa y reanudación de la salida Windows", async scope =>
        {
            await using var engine = TryCreateEngine();
            if (engine is null) { SkipWithoutSapi(scope); return; }
            scope.SetProvider(engine.Id);
            if (SkipWithoutAudio(scope)) return;

            var wav = await SynthesizeAsync(engine, string.Join(" ", Enumerable.Repeat(
                "Frase para que la reproducción dure lo suficiente y pueda pausarse.", 4)));
            await using var output = new WindowsAudioOutput();

            var play = output.PlayAsync(new MemoryStream(wav));
            Assert.True(await WindowsEnvironment.WaitUntilAsync(() => output.Position > TimeSpan.Zero,
                ConditionGuard), "La reproducción no avanzó: no hay posición positiva.");
            var positionBefore = output.Position;

            await output.PauseAsync().WaitAsync(ConditionGuard);
            Assert.False(output.IsPlaying);
            var positionPaused = output.Position;
            await Task.Delay(250);
            Assert.Equal(positionPaused, output.Position);

            await output.ResumeAsync().WaitAsync(ConditionGuard);
            Assert.True(await WindowsEnvironment.WaitUntilAsync(() => output.Position > positionPaused,
                ConditionGuard), "La posición no avanzó tras reanudar.");
            await play.WaitAsync(PlayGuard);

            scope.Log("posicion_antes_pausa_ms", positionBefore.TotalMilliseconds);
            scope.Log("posicion_pausa_ms", positionPaused.TotalMilliseconds);
            scope.Log("posicion_final_ms", output.Position.TotalMilliseconds);
            scope.Log("errores_reproductor", output.PlaybackErrors);
            Assert.Equal(0, output.PlaybackErrors);
        });
    }

    [Fact]
    public async Task D03_Stop_corta_la_reproduccion_y_libera_la_espera()
    {
        await Evidence.RunAsync("D-03 stop de la salida Windows", async scope =>
        {
            await using var engine = TryCreateEngine();
            if (engine is null) { SkipWithoutSapi(scope); return; }
            scope.SetProvider(engine.Id);
            if (SkipWithoutAudio(scope)) return;

            var wav = await SynthesizeAsync(engine, string.Join(" ", Enumerable.Repeat(
                "Frase que se cortará con la detención de la salida de audio.", 6)));
            await using var output = new WindowsAudioOutput();

            var play = output.PlayAsync(new MemoryStream(wav));
            Assert.True(await WindowsEnvironment.WaitUntilAsync(() => output.IsPlaying || output.Position > TimeSpan.Zero,
                ConditionGuard), "La reproducción no avanzó antes de detener.");

            var sw = Stopwatch.StartNew();
            await output.StopAsync().WaitAsync(ConditionGuard);
            await play.WaitAsync(ConditionGuard);
            sw.Stop();

            Assert.False(output.IsPlaying);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20), $"La detención tardó {sw.Elapsed}.");
            scope.Log("stop_ms", sw.ElapsedMilliseconds);
        });
    }

    [Fact]
    public async Task D04_PlayAsync_es_asincrono_y_no_bloquea_al_llamador()
    {
        await Evidence.RunAsync("D-04 PlayAsync asíncrono", async scope =>
        {
            await using var engine = TryCreateEngine();
            if (engine is null) { SkipWithoutSapi(scope); return; }
            scope.SetProvider(engine.Id);
            if (SkipWithoutAudio(scope)) return;

            var wav = await SynthesizeAsync(engine, "Fragmento corto para comprobar la asincronía.");
            await using var output = new WindowsAudioOutput();

            var play = output.PlayAsync(new MemoryStream(wav));
            Assert.False(play.IsCompleted, "PlayAsync completó de forma síncrona: no reproduce de verdad.");
            await play.WaitAsync(PlayGuard);

            scope.Log("play_async_sincrono", false);
            scope.Log("duracion_wav_ms", WavSignalAnalyzer.Analyze(wav).Duration.TotalMilliseconds);
        });
    }
}
