using Lector.Cli;
using Lector.Core.Configuration;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Cli.Tests;

public class CliCommandLineTests
{
    [Fact]
    public void SplitCommandLine_StripsOnlyWrappingQuotes()
    {
        var tokens = CliCommandLine.SplitCommandLine("leer \"Hola 'mundo'\" 'otro texto'");

        Assert.Equal(new[] { "leer", "Hola 'mundo'", "otro texto" }, tokens);
    }

    [Fact]
    public void SplitCommandLine_KeepsInternalQuotes()
    {
        var tokens = CliCommandLine.SplitCommandLine("leer 'di \"hola\" ahora'");

        Assert.Equal(2, tokens.Count);
        Assert.Equal("di \"hola\" ahora", tokens[1]);
    }

    [Fact]
    public void SplitCommandLine_UnclosedQuoteKeepsWholeToken()
    {
        var tokens = CliCommandLine.SplitCommandLine("leer \"Hola mundo");

        Assert.Equal(new[] { "leer", "Hola mundo" }, tokens);
    }

    [Fact]
    public void ParseOptions_AppliesOptionsAndLeavesCommandTokens()
    {
        var state = new CliState();
        var rest = CliCommandLine.ParseOptions(new[]
        {
            "--voz", "Elvira", "--velocidad", "1.2", "--volumen", "60",
            "--codigo", "--guardar", "salida.txt", "leer", "hola"
        }, state);

        Assert.Equal(new[] { "leer", "hola" }, rest);
        Assert.Equal("Elvira", state.PendingVoice);
        Assert.Equal(1.2, state.Rate);
        Assert.Equal(0.6, state.Volume);
        Assert.True(state.ForceCode);
        Assert.Equal("salida.txt", state.SavePath);
    }

    [Fact]
    public void ParseOptions_AppliesLenguajeAndLeavesCommandTokens()
    {
        var state = new CliState();
        var rest = CliCommandLine.ParseOptions(new[]
        {
            "--lenguaje", "python", "--codigo", "leer", "hola"
        }, state);

        Assert.Equal(new[] { "leer", "hola" }, rest);
        Assert.Equal("python", state.Language);
    }

    [Fact]
    public void ParseOptions_TextoForcesPlainTextAndCodigoClearsIt()
    {
        var state = new CliState();
        CliCommandLine.ParseOptions(new[] { "--texto" }, state);
        Assert.True(state.ForceText);
        Assert.False(state.ForceCode);

        CliCommandLine.ParseOptions(new[] { "--codigo" }, state);
        Assert.True(state.ForceCode);
        Assert.False(state.ForceText);
    }

    [Fact]
    public void ParseOptions_LenguajeWithoutValueDoesNotConsumeNextOption()
    {
        var state = new CliState();
        var errors = new List<string>();
        CliCommandLine.ParseOptions(new[] { "--lenguaje", "--codigo" }, state, errors.Add);

        Assert.Null(state.Language);
        Assert.True(state.ForceCode);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void ParseOptions_OutOfRangeRateAndVolumeFallBackToDefaults()
    {
        // Con valores previos distintos del defecto: un valor inválido debe
        // anunciarse y dejar el defecto, no conservar el anterior en silencio.
        var state = new CliState { Rate = 1.5, Volume = 0.4 };
        CliCommandLine.ParseOptions(new[] { "--velocidad", "9", "--volumen", "200" }, state);

        Assert.Equal(1.0, state.Rate);
        Assert.Equal(1.0, state.Volume);
    }

    [Fact]
    public void ParseOptions_ReportsInvalidValues()
    {
        var errors = new List<string>();
        var state = new CliState();
        CliCommandLine.ParseOptions(
            new[] { "--velocidad", "9", "--volumen", "200", "--cultura", "fr" }, state, errors.Add);

        Assert.Equal(3, errors.Count);
        Assert.Contains(errors, e => e.Contains("--velocidad"));
        Assert.Contains(errors, e => e.Contains("--volumen"));
        Assert.Contains(errors, e => e.Contains("--cultura"));
        Assert.Equal(1.0, state.Rate);
        Assert.Equal(1.0, state.Volume);
        Assert.Equal(ProcessingCulture.Spanish, state.Culture);
    }

    [Fact]
    public void ParseOptions_ReportsMissingValue()
    {
        var errors = new List<string>();
        var state = new CliState();
        CliCommandLine.ParseOptions(new[] { "--voz" }, state, errors.Add);

        Assert.Single(errors);
        Assert.Null(state.PendingVoice);
    }

    [Fact]
    public void ParseOptions_DoesNotConsumeAnOptionAsAnotherOptionsValue()
    {
        var errors = new List<string>();
        var state = new CliState();

        var rest = CliCommandLine.ParseOptions(
            new[] { "--voz", "--codigo", "leer", "hola" }, state, errors.Add);

        Assert.Single(errors);
        Assert.Null(state.PendingVoice);
        Assert.True(state.ForceCode);
        Assert.Equal(new[] { "leer", "hola" }, rest);
    }

    [Fact]
    public void ParseOptions_DoesNotConsumeADashTokenAsValue()
    {
        var errors = new List<string>();
        var state = new CliState();

        // '-h' no está en la lista de opciones conocidas, pero es una opción:
        // antes se intentaba seleccionar la voz "-h".
        var rest = CliCommandLine.ParseOptions(
            new[] { "--voz", "-h", "leer" }, state, errors.Add);

        Assert.Single(errors);
        Assert.Contains("--voz", errors[0]);
        Assert.Null(state.PendingVoice);
        Assert.Equal(new[] { "-h", "leer" }, rest);
    }

    [Fact]
    public void SplitCommandLine_KeepsApostropheInsideToken()
    {
        // En Windows la comilla simple no es delimitador del shell: aparece en
        // rutas y nombres reales (O'Brien, don't.txt) y no debe borrarse.
        var tokens = CliCommandLine.SplitCommandLine(@"archivo C:\Users\O'Brien\mi doc.txt");

        Assert.Equal(3, tokens.Count);
        Assert.Equal(@"C:\Users\O'Brien\mi", tokens[1]);
        Assert.Equal("doc.txt", tokens[2]);
    }

    [Fact]
    public void ParseOptions_ReportsEmptyValue()
    {
        var errors = new List<string>();
        var state = new CliState();

        CliCommandLine.ParseOptions(new[] { "--guardar", "" }, state, errors.Add);

        Assert.Single(errors);
        Assert.Contains("--guardar", errors[0]);
        Assert.Null(state.SavePath);
    }

    [Fact]
    public void ParseOptions_CountsReportedErrors()
    {
        var state = new CliState();

        var rest = CliCommandLine.ParseOptions(
            new[] { "--velocidad", "9", "--sin-hablar" }, state, _ => { }, out var errorCount);

        Assert.Empty(rest);
        Assert.Equal(1, errorCount);
        Assert.False(state.Speak);
        Assert.Equal(1.0, state.Rate);
    }

    [Fact]
    public void NewCommandState_OnlyKeepsVoiceRateAndVolume()
    {
        var previous = new CliState
        {
            VoiceId = "Elvira", Rate = 1.2, Volume = 0.6,
            ForceCode = true, SavePath = "viejo.txt", Speak = false,
            Culture = ProcessingCulture.English, SymbolMode = SymbolMode.Omit
        };

        var current = CliState.From(previous);

        Assert.Equal("Elvira", current.VoiceId);
        Assert.Equal(1.2, current.Rate);
        Assert.Equal(0.6, current.Volume);
        Assert.False(current.ForceCode);
        Assert.Null(current.SavePath);
        Assert.True(current.Speak);
        Assert.Equal(ProcessingCulture.Spanish, current.Culture);
        Assert.Equal(SymbolMode.Interpret, current.SymbolMode);
    }

    [Fact]
    public void Status_WithoutFragments_OmitsTheFraction()
    {
        var status = new PlaybackStatus(PlaybackState.Idle, 0, 0, 0, null);

        Assert.Equal("Estado: Idle", CliStatusFormatter.Format(status));
        Assert.DoesNotContain("1/0", CliStatusFormatter.Format(status));
    }

    [Fact]
    public void Status_WithFragments_ShowsOneBasedFraction()
    {
        var status = new PlaybackStatus(PlaybackState.Playing, 1, 4, 0.25, "texto");

        Assert.Equal("Estado: Playing | fragmento 2/4", CliStatusFormatter.Format(status));
    }
}
