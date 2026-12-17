using System.Runtime.Versioning;
using Lector.Cli;
using Lector.Core.Abstractions;
using Xunit;

namespace Lector.Cli.Tests;

/// <summary>
/// Estado y ciclo de vida del motor SAPI de la CLI. Las pruebas requieren Windows
/// y una instalación SAPI real; si el host no la tiene, se omiten devolviendo el
/// control (xUnit 2 no permite omitir dinámicamente desde el cuerpo).
/// </summary>
[SupportedOSPlatform("windows")]
public class SapiSpeechEngineStateTests
{
    private static SapiSpeechEngine? TryCreate()
    {
        if (!OperatingSystem.IsWindows())
            return null;

        try { return new SapiSpeechEngine(); }
        catch (Exception) { return null; }
    }

    [Fact]
    public async Task NewEngine_CapturesNeutralDefaults()
    {
        var engine = TryCreate();
        if (engine is null)
            return;

        await using (engine)
        {
            var state = engine.CaptureState();

            // Antes del arreglo, volumen y tono arrancaban en 0.0: capturar el
            // estado antes de verificar una voz y restaurarlo dejaba SAPI mudo.
            Assert.Equal(1.0, state.Rate, 3);
            Assert.Equal(1.0, state.Volume, 3);
            Assert.Equal(1.0, state.Pitch, 3);
        }
    }

    [Fact]
    public async Task RestoreState_NonFiniteValues_FallBackToNeutral()
    {
        var engine = TryCreate();
        if (engine is null)
            return;

        await using (engine)
        {
            await engine.RestoreStateAsync(new SpeechEngineState(
                engine.CurrentVoiceId, double.NaN, double.PositiveInfinity, double.NaN));

            var state = engine.CaptureState();
            Assert.Equal(1.0, state.Rate, 3);
            Assert.Equal(1.0, state.Volume, 3);
            Assert.Equal(1.0, state.Pitch, 3);
        }
    }

    [Fact]
    public async Task RestoreState_AfterDispose_ThrowsObjectDisposed()
    {
        var engine = TryCreate();
        if (engine is null)
            return;

        await engine.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            engine.RestoreStateAsync(new SpeechEngineState(null, 1.0, 1.0, 1.0)));
    }

    [Fact]
    public async Task GetAvailableVoices_AfterDispose_ThrowsObjectDisposed()
    {
        var engine = TryCreate();
        if (engine is null)
            return;

        await engine.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            engine.GetAvailableVoicesAsync());
    }
}
