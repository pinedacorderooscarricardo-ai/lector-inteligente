using System.Runtime.Versioning;
using Lector.Cli;
using Lector.Core.Abstractions;
using Xunit;

namespace Lector.Cli.Tests;

/// <summary>
/// Hecho que solo se ejecuta en Windows: SAPI no existe en otra plataforma. La
/// omisión se decide en el descubrimiento (xUnit 2 no permite omitir desde el
/// cuerpo de la prueba), de modo que el TRX la registra como no ejecutada con
/// motivo en vez de contarla como superada sin haber comprobado nada. En Windows
/// la prueba se ejecuta de verdad: un fallo de SAPI es un fallo, no una omisión
/// silenciosa.
/// </summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
            Skip = "Requiere Windows: SAPI solo existe en Windows.";
    }
}

/// <summary>
/// Estado y ciclo de vida del motor SAPI de la CLI con el motor real. En Windows
/// se ejecuta siempre; fuera de Windows se omite con motivo declarado.
/// </summary>
[SupportedOSPlatform("windows")]
public class SapiSpeechEngineStateTests
{
    [WindowsFact]
    public async Task NewEngine_CapturesNeutralDefaults()
    {
        await using var engine = new SapiSpeechEngine();

        var state = engine.CaptureState();

        // Antes del arreglo, volumen y tono arrancaban en 0.0: capturar el
        // estado antes de verificar una voz y restaurarlo dejaba SAPI mudo.
        Assert.Equal(1.0, state.Rate, 3);
        Assert.Equal(1.0, state.Volume, 3);
        Assert.Equal(1.0, state.Pitch, 3);
    }

    [WindowsFact]
    public async Task RestoreState_NonFiniteValues_FallBackToNeutral()
    {
        await using var engine = new SapiSpeechEngine();

        await engine.RestoreStateAsync(new SpeechEngineState(
            engine.CurrentVoiceId, double.NaN, double.PositiveInfinity, double.NaN));

        var state = engine.CaptureState();
        Assert.Equal(1.0, state.Rate, 3);
        Assert.Equal(1.0, state.Volume, 3);
        Assert.Equal(1.0, state.Pitch, 3);
    }

    [WindowsFact]
    public async Task RestoreState_AfterDispose_ThrowsObjectDisposed()
    {
        var engine = new SapiSpeechEngine();
        await engine.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            engine.RestoreStateAsync(new SpeechEngineState(null, 1.0, 1.0, 1.0)));
    }

    [WindowsFact]
    public async Task GetAvailableVoices_AfterDispose_ThrowsObjectDisposed()
    {
        var engine = new SapiSpeechEngine();
        await engine.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            engine.GetAvailableVoicesAsync());
    }
}
