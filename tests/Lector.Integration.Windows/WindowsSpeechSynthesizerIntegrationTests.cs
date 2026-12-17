using System.Diagnostics;
using Lector.App.Speech;
using Lector.Core.Abstractions;
using Lector.Integration.Support;
using Lector.Shared.Models;
using Xunit;
using Xunit.Abstractions;

namespace Lector.Integration.Windows;

/// <summary>
/// Integración real del sintetizador Windows de producción de la app
/// (<see cref="WindowsSpeechSynthesizer"/>: WinRT con respaldo SAPI), enlazado
/// desde <c>src/Lector.App/Speech</c> sin modificar. Valida inicialización,
/// catálogo, selección, síntesis a búfer reproducible, captura/restauración de
/// estado y detención. La reproducción audible se prueba en la clase D.
/// </summary>
[Trait("Clase", "B")]
public sealed class WindowsSpeechSynthesizerIntegrationTests
{
    private static readonly TimeSpan SynthesisGuard = TimeSpan.FromMinutes(2);
    private readonly ITestOutputHelper _output;

    public WindowsSpeechSynthesizerIntegrationTests(ITestOutputHelper output) => _output = output;

    private static async Task<WindowsSpeechSynthesizer?> TryCreateAsync(ScenarioScope scope)
    {
        if (!OperatingSystem.IsWindows())
        {
            scope.Skip("El adaptador de Windows solo existe en Windows.");
            return null;
        }

        var synthesizer = new WindowsSpeechSynthesizer();
        try
        {
            await synthesizer.GetAvailableVoicesAsync();
            return synthesizer;
        }
        catch (NotSupportedException ex)
        {
            await synthesizer.DisposeAsync();
            scope.Skip($"Sin motor de voz utilizable en el host: {ex.Message}");
            return null;
        }
    }

    [Fact]
    public async Task B20_Inicializa_y_enumera_voces_del_adaptador_Windows_de_la_app()
    {
        await Evidence.RunAsync("B-20 Windows sintetizador de la app", async scope =>
        {
            await using var synth = await TryCreateAsync(scope);
            if (synth is null) { _output.WriteLine("OMITIDA: sin motor de voz."); return; }
            scope.SetProvider(WindowsSpeechSynthesizer.EngineId);

            var voices = await synth.GetAvailableVoicesAsync();
            if (voices.Count == 0)
            {
                scope.Skip("El host no tiene voces instaladas para el adaptador Windows.");
                return;
            }

            Assert.All(voices, v =>
            {
                Assert.Equal(WindowsSpeechSynthesizer.EngineId, v.EngineId);
                Assert.Equal("Windows", v.Platform);
                Assert.False(string.IsNullOrWhiteSpace(v.Id));
                Assert.True(v.IsOffline, "El adaptador Windows solo declara voces locales.");
            });

            scope.SetVoice(synth.CurrentVoiceId);
            scope.Log("voces", voices.Count);
            scope.Log("culturas", string.Join(",", voices.Select(v => v.Culture).Distinct()));
            scope.Log("voz_actual", synth.CurrentVoiceId);
            scope.Log("requiere_internet", synth.RequiresInternet);
            Assert.False(synth.RequiresInternet);
        });
    }

    [Fact]
    public async Task B21_Sintetiza_un_bufer_WAV_reproducible()
    {
        await Evidence.RunAsync("B-21 Windows síntesis de la app", async scope =>
        {
            await using var synth = await TryCreateAsync(scope);
            if (synth is null) { _output.WriteLine("OMITIDA: sin motor de voz."); return; }
            scope.SetProvider(WindowsSpeechSynthesizer.EngineId);

            var voices = await synth.GetAvailableVoicesAsync();
            if (voices.Count == 0) { scope.Skip("Sin voces instaladas."); return; }
            await synth.SelectVoiceAsync(voices[0].Id);
            scope.SetVoice(voices[0].Id);

            const string text = "La primera frase abre la lectura. La segunda frase continúa el texto.";
            var sw = Stopwatch.StartNew();
            var wav = await WindowsEnvironment.ReadAllAsync(
                await synth.SynthesizeAsync(new SpeechRequest(text))).WaitAsync(SynthesisGuard);
            sw.Stop();

            if (!WavSignalAnalyzer.TryParse(wav, out var parsed, out var error))
            {
                // Hallazgo real, no un fallo de entorno: el búfer del proveedor debe ser reproducible.
                Assert.Fail($"El adaptador Windows devolvió un búfer no interpretable como WAV PCM: {error} " +
                            $"({wav.Length} bytes, cabecera {Convert.ToHexString(wav.AsSpan(0, Math.Min(12, wav.Length)))}).");
            }

            var audio = WavSignalAnalyzer.AnalyzeParsed(parsed!);
            Assert.True(audio.Metrics.HasSignal, "El búfer sintetizado no contiene señal.");
            Assert.True(audio.Duration > TimeSpan.FromMilliseconds(200));
            Assert.True(audio.Metrics.NonSilentRatio > 0.2);

            scope.SaveAudio("B-21-windows-app", wav);
            scope.Log("wav_bytes", wav.Length);
            scope.Log("duracion_ms", audio.Duration.TotalMilliseconds);
            scope.Log("rate_hz", audio.SampleRate);
            scope.Log("canales", audio.Channels);
            scope.Log("sintesis_ms", sw.ElapsedMilliseconds);
        });
    }

    [Fact]
    public async Task B22_Selecciona_voz_valida_y_rechaza_la_inexistente()
    {
        await Evidence.RunAsync("B-22 Windows selección de voz de la app", async scope =>
        {
            await using var synth = await TryCreateAsync(scope);
            if (synth is null) { _output.WriteLine("OMITIDA: sin motor de voz."); return; }
            scope.SetProvider(WindowsSpeechSynthesizer.EngineId);

            var voices = await synth.GetAvailableVoicesAsync();
            if (voices.Count == 0) { scope.Skip("Sin voces instaladas."); return; }

            await synth.SelectVoiceAsync(voices[0].Id);
            Assert.Equal(voices[0].Id, synth.CurrentVoiceId);

            await Assert.ThrowsAsync<NotSupportedException>(() =>
                synth.SelectVoiceAsync("voz-que-no-existe-" + Guid.NewGuid().ToString("N")));

            scope.SetVoice(voices[0].Id);
            scope.Log("voz_seleccionada", voices[0].Id);
            scope.Log("voz_inexistente", "NotSupportedException");
        });
    }

    [Fact]
    public async Task B23_Captura_y_restaura_el_estado_completo()
    {
        await Evidence.RunAsync("B-23 Windows estado del adaptador", async scope =>
        {
            await using var synth = await TryCreateAsync(scope);
            if (synth is null) { _output.WriteLine("OMITIDA: sin motor de voz."); return; }
            scope.SetProvider(WindowsSpeechSynthesizer.EngineId);

            var voices = await synth.GetAvailableVoicesAsync();
            if (voices.Count == 0) { scope.Skip("Sin voces instaladas."); return; }

            await synth.SelectVoiceAsync(voices[0].Id);
            synth.SetRate(1.7);
            synth.SetVolume(0.35);
            synth.SetPitch(1.4);
            var saved = ((ISpeechEngineStateKeeper)synth).CaptureState();

            synth.SetRate(1.0);
            synth.SetVolume(1.0);
            synth.SetPitch(1.0);
            await ((ISpeechEngineStateKeeper)synth).RestoreStateAsync(saved);
            var restored = ((ISpeechEngineStateKeeper)synth).CaptureState();

            Assert.Equal(saved.VoiceId, restored.VoiceId);
            Assert.Equal(saved.Rate, restored.Rate, 3);
            Assert.Equal(saved.Volume, restored.Volume, 3);
            Assert.Equal(saved.Pitch, restored.Pitch, 3);

            scope.SetVoice(restored.VoiceId);
            scope.Log("voz", restored.VoiceId);
            scope.Log("rate", restored.Rate);
            scope.Log("volumen", restored.Volume);
            scope.Log("tono", restored.Pitch);
        });
    }

    [Fact]
    public async Task B24_Stop_cancela_la_sintesis_en_curso_y_el_motor_sigue_utilizable()
    {
        await Evidence.RunAsync("B-24 Windows Stop de la app", async scope =>
        {
            await using var synth = await TryCreateAsync(scope);
            if (synth is null) { _output.WriteLine("OMITIDA: sin motor de voz."); return; }
            scope.SetProvider(WindowsSpeechSynthesizer.EngineId);

            var voices = await synth.GetAvailableVoicesAsync();
            if (voices.Count == 0) { scope.Skip("Sin voces instaladas."); return; }
            await synth.SelectVoiceAsync(voices[0].Id);
            scope.SetVoice(voices[0].Id);

            var longText = string.Join(" ", Enumerable.Repeat(
                "Texto largo para que la detención llegue durante la síntesis nativa.", 40));
            var sw = Stopwatch.StartNew();
            var synthesis = synth.SynthesizeAsync(new SpeechRequest(longText));
            // Ventana acotada: no hay evento de progreso nativo que observar.
            await Task.Delay(200);
            synth.Stop();
            try { await synthesis.WaitAsync(TimeSpan.FromSeconds(60)); }
            catch (OperationCanceledException) { /* detención esperada */ }
            sw.Stop();

            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60), $"La detención tardó {sw.Elapsed}.");

            var wav = await WindowsEnvironment.ReadAllAsync(
                await synth.SynthesizeAsync(new SpeechRequest("La síntesis funciona tras detener.")));
            Assert.True(WavSignalAnalyzer.Analyze(wav).Metrics.HasSignal);

            scope.Log("stop_ms", sw.ElapsedMilliseconds);
            scope.Log("recuperacion", "síntesis posterior correcta");
        });
    }
}
