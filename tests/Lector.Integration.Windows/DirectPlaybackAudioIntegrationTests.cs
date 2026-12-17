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
/// Reproducción directa real (clase D): <see cref="DirectSpeechPlaybackEngine"/>
/// con <see cref="SapiSpeechEngine"/> habla por el dispositivo de audio del
/// sistema. Es el camino de respaldo documentado cuando no hay salida con búfer.
/// Sin endpoint de audio, cada escenario queda omitido.
/// </summary>
[Trait("Clase", "D")]
public sealed class DirectPlaybackAudioIntegrationTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(3);
    private readonly ITestOutputHelper _output;

    public DirectPlaybackAudioIntegrationTests(ITestOutputHelper output) => _output = output;

    private static SapiSpeechEngine? TryCreate()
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

    [Fact]
    public async Task D10_Reproduccion_directa_real_completa_el_fragmento()
    {
        await Evidence.RunAsync("D-10 reproducción directa SAPI", async scope =>
        {
            await using var engine = TryCreate();
            if (engine is null) { scope.Skip("SAPI no disponible."); return; }
            scope.SetProvider(engine.Id);
            if (SkipWithoutAudio(scope)) return;
            var voice = await WindowsEnvironment.PickOfflineVoiceAsync(engine);
            if (voice is not null) { await engine.SelectVoiceAsync(voice); scope.SetVoice(voice); }

            await using var playback = new DirectSpeechPlaybackEngine(engine,
                new LinguisticSegmenter(), new SpeechEngineCoordinator());
            using var status = new StatusRecorder(playback);

            var sw = Stopwatch.StartNew();
            await playback.PlayAsync(new PlaybackRequest("La reproducción directa habla este fragmento.",
                VoiceId: voice, MaxFragmentLength: 90)).WaitAsync(Timeout);
            var generation = playback.CurrentStatus.SessionGeneration;
            var completed = await status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation);
            sw.Stop();

            Assert.Equal(PlaybackState.Completed, completed.State);
            Assert.True(sw.Elapsed > TimeSpan.FromMilliseconds(300),
                $"La reproducción terminó en {sw.Elapsed}: no hubo audio real.");
            Assert.Empty(status.Errors);

            scope.Log("reproduccion_ms", sw.ElapsedMilliseconds);
            scope.Log("estado_final", completed.State);
        });
    }

    [Fact]
    public async Task D11_Stop_corta_la_reproduccion_directa_real()
    {
        await Evidence.RunAsync("D-11 stop de la reproducción directa", async scope =>
        {
            await using var engine = TryCreate();
            if (engine is null) { scope.Skip("SAPI no disponible."); return; }
            scope.SetProvider(engine.Id);
            if (SkipWithoutAudio(scope)) return;
            var voice = await WindowsEnvironment.PickOfflineVoiceAsync(engine);
            if (voice is not null) { await engine.SelectVoiceAsync(voice); scope.SetVoice(voice); }

            await using var playback = new DirectSpeechPlaybackEngine(engine,
                new LinguisticSegmenter(), new SpeechEngineCoordinator());
            using var status = new StatusRecorder(playback);

            var longText = string.Join(" ", Enumerable.Repeat(
                "Frase larga que la detención debe cortar sin bloquear.", 20));
            var sw = Stopwatch.StartNew();
            await playback.PlayAsync(new PlaybackRequest(longText, VoiceId: voice,
                MaxFragmentLength: 400)).WaitAsync(Timeout);
            var generation = playback.CurrentStatus.SessionGeneration;
            // Ventana acotada: se espera a que la reproducción haya empezado.
            await Task.Delay(500);
            await playback.StopAsync().WaitAsync(Timeout);
            var stopped = await status.WaitForTerminalAsync(PlaybackState.Stopped, Timeout, generation);
            sw.Stop();

            Assert.Equal(PlaybackState.Stopped, stopped.State);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60), $"La detención tardó {sw.Elapsed}.");

            scope.Log("stop_ms", sw.ElapsedMilliseconds);
            scope.Log("estado_final", stopped.State);
        });
    }
}
