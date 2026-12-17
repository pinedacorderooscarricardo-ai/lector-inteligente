using Lector.Cli;
using Lector.Cli.Commands;
using Lector.Cli.Presentation;
using Xunit;

namespace Lector.Cli.Tests;

/// <summary>
/// El registro es la única fuente de verdad de nombres y alias: resolver no
/// depende de un switch y la ayuda se genera de él.
/// </summary>
public class CliCommandRegistryTests
{
    [Fact]
    public void CreateDefault_ResolvesEveryCommandAndAlias()
    {
        var registry = CliCommandRegistry.CreateDefault();

        Assert.Equal(13, registry.Commands.Count);
        Assert.IsType<ReadCommand>(registry.Resolve("leer"));
        Assert.IsType<ReadCommand>(registry.Resolve("read"));
        Assert.IsType<PrepareCommand>(registry.Resolve("preparar"));
        Assert.IsType<PrepareCommand>(registry.Resolve("prepare"));
        Assert.IsType<FileCommand>(registry.Resolve("archivo"));
        Assert.IsType<FileCommand>(registry.Resolve("importar"));
        Assert.IsType<FileCommand>(registry.Resolve("file"));
        Assert.IsType<VoicesCommand>(registry.Resolve("voces"));
        Assert.IsType<VoiceCommand>(registry.Resolve("voz"));
        Assert.IsType<RateCommand>(registry.Resolve("velocidad"));
        Assert.IsType<VolumeCommand>(registry.Resolve("volumen"));
        Assert.IsType<PauseCommand>(registry.Resolve("pausa"));
        Assert.IsType<ResumeCommand>(registry.Resolve("reanudar"));
        Assert.IsType<StopCommand>(registry.Resolve("detener"));
        Assert.IsType<StatusCommand>(registry.Resolve("estado"));
        Assert.IsType<HelpCommand>(registry.Resolve("ayuda"));
        Assert.IsType<HelpCommand>(registry.Resolve("-h"));
        Assert.IsType<HelpCommand>(registry.Resolve("--help"));
        Assert.IsType<ExitCommand>(registry.Resolve("salir"));
    }

    [Fact]
    public void Resolve_IsCaseInsensitive()
    {
        var registry = CliCommandRegistry.CreateDefault();

        Assert.IsType<ReadCommand>(registry.Resolve("LEER"));
        Assert.IsType<RateCommand>(registry.Resolve("Velocidad"));
    }

    [Fact]
    public void Resolve_Unknown_ReturnsNull()
    {
        var registry = CliCommandRegistry.CreateDefault();

        Assert.Null(registry.Resolve("no-existe"));
        Assert.False(registry.TryResolve("no-existe", out _));
    }

    [Fact]
    public void Constructor_DuplicateAlias_Throws()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            new CliCommandRegistry(new CliCommand[] { new ReadCommand(), new ReadCommand() }));

        Assert.Contains("ya está registrado", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Help_PrintsEveryCommandUsageAndTheStableOptions()
    {
        var console = new FakeConsole();
        var printer = new CliHelpPrinter(console);
        var registry = CliCommandRegistry.CreateDefault();

        printer.Print(registry.Commands);

        foreach (var command in registry.Commands)
            Assert.Contains(command.Usage, console.OutputText, StringComparison.Ordinal);
        Assert.Contains("--lenguaje <id>", console.OutputText, StringComparison.Ordinal);
        Assert.Contains("Códigos de salida:", console.OutputText, StringComparison.Ordinal);
        Assert.Contains("Lector leer \"Hola, 123 worlds", console.OutputText, StringComparison.Ordinal);
    }

    [Fact]
    public void Banner_ShowsInteractiveHint()
    {
        var console = new FakeConsole();
        new CliHelpPrinter(console).PrintBanner();

        Assert.Contains("Lector Inteligente - consola", console.OutputText, StringComparison.Ordinal);
        Assert.Contains("'ayuda'", console.OutputText, StringComparison.Ordinal);
        Assert.Contains("'salir'", console.OutputText, StringComparison.Ordinal);
    }
}
