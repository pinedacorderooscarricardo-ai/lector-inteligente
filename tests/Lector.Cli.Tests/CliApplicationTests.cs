using Lector.Cli.Commands;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Cli.Tests;

/// <summary>
/// Despacho completo desde la entrada del comando hasta el servicio
/// correspondiente, con el registro real y dobles de consola, voces y audio.
/// </summary>
public class CliApplicationTests
{
    [Fact]
    public async Task Dispatch_WithoutCommand_PrintsHelpAndSucceeds()
    {
        var host = new CliTestHost();

        Assert.True(await host.DispatchAsync("--sin-hablar"));
        Assert.Contains("Comandos:", host.Console.OutputText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dispatch_UnknownCommand_FailsAndPrintsHelp()
    {
        var host = new CliTestHost();

        Assert.False(await host.DispatchAsync("noexiste"));
        Assert.Contains("Comando desconocido: 'noexiste'.", host.Console.ErrorText,
            StringComparison.Ordinal);
        Assert.Contains("Comandos:", host.Console.OutputText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dispatch_MissingArgument_FailsWithUsage()
    {
        var host = new CliTestHost();

        Assert.False(await host.DispatchAsync("leer"));
        Assert.Contains("Uso: leer <texto>", host.Console.ErrorText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dispatch_Leer_ReadsThroughTheCoreAndPlaysThePreparedText()
    {
        var host = new CliTestHost();
        host.Playback.CompleteOnPlay();

        Assert.True(await host.DispatchAsync("leer", "Hola", "mundo"));

        var request = Assert.Single(host.Playback.PlayRequests);
        Assert.Contains("Hola", request.SpokenText, StringComparison.Ordinal);
        Assert.Contains("== Texto hablado", host.Console.OutputText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dispatch_Preparar_DoesNotPlay()
    {
        var host = new CliTestHost();

        Assert.True(await host.DispatchAsync("preparar", "Hola"));

        Assert.Empty(host.Playback.PlayRequests);
        Assert.Contains("== Texto hablado", host.Console.OutputText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dispatch_OptionsDoNotLeakToTheNextCommand()
    {
        var host = new CliTestHost();
        var path = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.txt");
        try
        {
            Assert.True(await host.DispatchAsync("--guardar", path, "preparar", "uno"));
            var saved = await File.ReadAllTextAsync(path);

            Assert.True(await host.DispatchAsync("preparar", "dos"));

            Assert.Equal(saved, await File.ReadAllTextAsync(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Dispatch_RateAndVolumePersistBetweenCommands()
    {
        var host = new CliTestHost();
        host.Playback.CompleteOnPlay();

        Assert.True(await host.DispatchAsync("velocidad", "1.5"));
        Assert.True(await host.DispatchAsync("volumen", "40"));
        Assert.Contains("Velocidad: 1.50x", host.Console.OutputText, StringComparison.Ordinal);
        Assert.Contains("Volumen: 40%", host.Console.OutputText, StringComparison.Ordinal);

        Assert.True(await host.DispatchAsync("leer", "hola"));

        var request = Assert.Single(host.Playback.PlayRequests);
        Assert.Equal(1.5, request.Rate, 3);
        Assert.Equal(0.4, request.Volume, 3);
    }

    [Fact]
    public async Task Dispatch_InvalidRateAndVolume_ReportButStaySuccessful()
    {
        var host = new CliTestHost();

        Assert.True(await host.DispatchAsync("velocidad", "9"));
        Assert.True(await host.DispatchAsync("volumen", "200"));

        Assert.Contains("La velocidad debe estar en el rango 0.5 a 2.0.", host.Console.ErrorText,
            StringComparison.Ordinal);
        Assert.Contains("El volumen debe estar en el rango 0 a 100.", host.Console.ErrorText,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dispatch_VoiceOptionSelectsThroughTheCatalog()
    {
        var host = new CliTestHost();
        host.Voices.Voices.Add(CliTestHost.Voice("v1", "Elvira"));

        Assert.True(await host.DispatchAsync("--voz", "Elvira", "preparar", "hola"));

        Assert.Equal(1, host.Voices.SelectCalls);
        Assert.Equal("v1", host.Voices.Selected!.Voice.Id);
        Assert.Contains("Voz seleccionada: Elvira", host.Console.OutputText,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dispatch_VoiceCommandSelectsByName()
    {
        var host = new CliTestHost();
        host.Voices.Voices.Add(CliTestHost.Voice("v1", "Elvira"));

        Assert.True(await host.DispatchAsync("voz", "Elvira"));

        Assert.Equal(1, host.Voices.SelectCalls);
    }

    [Fact]
    public async Task Dispatch_VoicesListsCatalogEntries()
    {
        var host = new CliTestHost();
        host.Voices.Voices.Add(CliTestHost.Voice("v1", "Elvira"));

        Assert.True(await host.DispatchAsync("voces"));

        Assert.Contains("Voces instaladas", host.Console.OutputText, StringComparison.Ordinal);
        Assert.Contains("Elvira", host.Console.OutputText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dispatch_FileImportsAndReadsTheDocument()
    {
        var host = new CliTestHost();
        host.Documents.Document = new ImportedDocument("demo.cs", "demo.cs", "int x = 1;",
            IsCode: true, Format: "code");

        Assert.True(await host.DispatchAsync("--sin-hablar", "archivo", "demo.cs"));

        Assert.EndsWith("demo.cs", host.Documents.LastPath, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Documento: demo.cs", host.Console.OutputText, StringComparison.Ordinal);
        Assert.Empty(host.Playback.PlayRequests);
    }

    [Fact]
    public async Task Dispatch_PauseResumeStop_DelegateToThePlaybackEngine()
    {
        var host = new CliTestHost();
        host.Playback.State = PlaybackState.Playing;

        Assert.True(await host.DispatchAsync("pausa"));
        Assert.Equal(1, host.Playback.PauseCalls);

        host.Playback.State = PlaybackState.Paused;
        Assert.True(await host.DispatchAsync("reanudar"));
        Assert.Equal(1, host.Playback.ResumeCalls);

        Assert.True(await host.DispatchAsync("detener"));
        Assert.Contains("No hay una lectura en curso.", host.Console.OutputText,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dispatch_Status_PrintsPlayerStatus()
    {
        var host = new CliTestHost();

        Assert.True(await host.DispatchAsync("estado"));

        Assert.Contains("Estado: Idle", host.Console.OutputText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dispatch_CommandException_PropagatesToTheCaller()
    {
        var registry = new CliCommandRegistry(new CliCommand[] { new ThrowingCommand() });
        var host = new CliTestHost(registry);

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.DispatchAsync("boom"));
    }

    [Fact]
    public async Task Interactive_ReportsCommandErrorsAndKeepsReading()
    {
        var registry = new CliCommandRegistry(new CliCommand[] { new ThrowingCommand() });
        var host = new CliTestHost(registry);
        host.Console.InputLines.Enqueue("boom");
        host.Console.InputLines.Enqueue("salir");

        await host.Application.RunInteractiveAsync();

        Assert.Contains("Error: La operación no se pudo completar.", host.Console.ErrorText,
            StringComparison.Ordinal);
        Assert.Contains("Lector Inteligente - consola", host.Console.OutputText,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Interactive_ExitAliasEndsTheLoop()
    {
        var host = new CliTestHost();
        host.Console.InputLines.Enqueue("salir");

        await host.Application.RunInteractiveAsync();

        Assert.Equal(1, CountOccurrences(host.Console.OutputText, "Lector> "));
    }

    [Fact]
    public async Task Interactive_EndOfInputEndsTheLoop()
    {
        var host = new CliTestHost();

        await host.Application.RunInteractiveAsync();

        Assert.Equal(1, CountOccurrences(host.Console.OutputText, "Lector> "));
    }

    [Fact]
    public async Task RunAsync_MapsOutcomeToExitCodes()
    {
        var host = new CliTestHost();

        Assert.Equal(CliExitCodes.Success, await host.Application.RunAsync(new[] { "ayuda" }));
        Assert.Equal(CliExitCodes.Failure, await host.Application.RunAsync(new[] { "noexiste" }));
    }

    [Fact]
    public async Task Dispatch_InvalidOptionWithoutCommand_Fails()
    {
        var host = new CliTestHost();

        // Antes: aviso en stderr pero código de salida 0 (indistinguible de una línea válida).
        Assert.False(await host.DispatchAsync("--velocidad", "9"));
        Assert.Contains("--velocidad", host.Console.ErrorText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dispatch_InvalidOptionWithCommand_Fails()
    {
        var host = new CliTestHost();

        // Antes: el comando se ejecutaba y el código de salida era 0 pese al aviso
        // de la opción descartada (solo se comprobaba sin comando).
        Assert.False(await host.DispatchAsync("--velocidad", "9", "preparar", "hola"));
        Assert.Contains("--velocidad", host.Console.ErrorText, StringComparison.Ordinal);
        Assert.Contains("== Texto hablado", host.Console.OutputText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dispatch_UnknownVoice_Fails()
    {
        var host = new CliTestHost();

        Assert.False(await host.DispatchAsync("voz", "NoExiste"));
        Assert.Contains("No se encontró la voz", host.Console.ErrorText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dispatch_VoiceOptionWhilePlaying_DoesNotTouchTheCatalog()
    {
        var host = new CliTestHost();
        host.Voices.Voices.Add(CliTestHost.Voice("v1", "Elvira"));
        host.Playback.State = PlaybackState.Playing;

        Assert.False(await host.DispatchAsync("--voz", "Elvira", "estado"));

        Assert.Equal(0, host.Voices.SelectCalls);
        Assert.Contains("detener", host.Console.ErrorText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Dispatch_VoiceCommandWhilePlaying_DoesNotTouchTheCatalog()
    {
        var host = new CliTestHost();
        host.Voices.Voices.Add(CliTestHost.Voice("v1", "Elvira"));
        host.Playback.State = PlaybackState.Paused;

        Assert.False(await host.DispatchAsync("voz", "Elvira"));

        Assert.Equal(0, host.Voices.SelectCalls);
    }

    [Fact]
    public async Task Dispatch_VoicesWhilePlaying_DoesNotEnumerate()
    {
        var host = new CliTestHost();
        host.Voices.Voices.Add(CliTestHost.Voice("v1", "Elvira"));
        host.Playback.State = PlaybackState.Playing;

        Assert.False(await host.DispatchAsync("voces"));

        Assert.DoesNotContain("Voces instaladas", host.Console.OutputText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dispatch_FileJoinsArgumentsAsThePath()
    {
        var host = new CliTestHost();
        host.Documents.Document = new ImportedDocument("a.txt", "a.txt", "hola",
            IsCode: false, Format: "txt");

        Assert.True(await host.DispatchAsync(
            "--sin-hablar", "archivo", @"C:\mis", @"docs\a.txt"));

        Assert.Equal(@"C:\mis docs\a.txt", host.Documents.LastPath);
    }

    [Fact]
    public async Task Dispatch_SaveToTheSourceDocument_FailsWithoutImporting()
    {
        var host = new CliTestHost();
        var path = Path.Combine(Path.GetTempPath(), "lector-fuente.txt");

        Assert.False(await host.DispatchAsync(
            "--sin-hablar", "--guardar", path, "archivo", path));

        Assert.Null(host.Documents.LastPath);
        Assert.Contains("--guardar", host.Console.ErrorText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Interactive_ExitAfterOptionsEndsTheLoop()
    {
        var host = new CliTestHost();
        host.Console.InputLines.Enqueue("--sin-hablar salir");
        host.Console.InputLines.Enqueue("esto no debe ejecutarse");

        await host.Application.RunInteractiveAsync();

        Assert.Equal(1, CountOccurrences(host.Console.OutputText, "Lector> "));
    }

    [Fact]
    public async Task Dispatch_LeerOnTimeout_FailsAndDoesNotReportCompletion()
    {
        var host = new CliTestHost(playbackTimeout: TimeSpan.FromMilliseconds(100));

        Assert.False(await host.DispatchAsync("leer", "hola"));

        Assert.Equal(CliExitCodes.Failure, await host.Application.RunAsync(new[] { "leer", "hola" }));
        Assert.Contains("[lectura detenida: se superó el tiempo máximo]",
            host.Console.OutputText, StringComparison.Ordinal);
        Assert.DoesNotContain("[lectura terminada]", host.Console.OutputText,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dispatch_FileOnTimeout_Fails()
    {
        var host = new CliTestHost(playbackTimeout: TimeSpan.FromMilliseconds(100));
        host.Documents.Document = new ImportedDocument("demo.txt", "demo.txt", "hola",
            IsCode: false, Format: "txt");

        Assert.False(await host.DispatchAsync("archivo", "demo.txt"));
        Assert.DoesNotContain("[lectura terminada]", host.Console.OutputText,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Interactive_TimeoutShowsNoticeAndAllowsNextCommand()
    {
        var host = new CliTestHost(playbackTimeout: TimeSpan.FromMilliseconds(100));

        Assert.True(await host.Application.DispatchAsync(new[] { "leer", "hola" }, interactive: true));
        await WaitUntilAsync(() => !host.PlaybackService.IsBusy);

        Assert.Contains("[lectura detenida: se superó el tiempo máximo]",
            host.Console.OutputText, StringComparison.Ordinal);
        Assert.True(await host.Application.DispatchAsync(new[] { "estado" }, interactive: true));
        Assert.Contains("Estado:", host.Console.OutputText, StringComparison.Ordinal);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
                Assert.Fail("La condición no se cumplió a tiempo.");
            await Task.Delay(10);
        }
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }

    private sealed class ThrowingCommand : CliCommand
    {
        public ThrowingCommand() : base("boom", "boom", "Comando que falla siempre")
        {
        }

        public override Task<CliCommandOutcome> ExecuteAsync(CliCommandContext context,
            IReadOnlyList<string> arguments) =>
            throw new InvalidOperationException("fallo simulado");
    }
}
