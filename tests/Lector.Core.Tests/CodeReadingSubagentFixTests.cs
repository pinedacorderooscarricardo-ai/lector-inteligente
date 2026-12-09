using Lector.Core.Abstractions;
using Lector.Core.CodeAnalysis;
using Lector.Core.Configuration;
using Lector.Core.Reading;
using Lector.Core.TextProcessing;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// Regresiones de la revisión cruzada posterior a la auditoría de lectura de
/// código: HTML mixto, valores por defecto de parámetros, genéricos en
/// expresiones, ternario, Literal en compuestos, punteros, doc-comments,
/// SQL, docstrings y comportamiento de la segunda pasada del coordinador.
/// </summary>
public class CodeReadingSubagentFixTests
{
    private readonly CodeReadingEngine _engine = new();

    private CodeReadingResult Read(string code, string language,
        SymbolMode symbolMode = SymbolMode.Interpret) =>
        _engine.Read(code, new CodeReadingOptions { Language = language, SymbolMode = symbolMode });

    [Fact]
    public void HtmlMixedContent_KeepsAllTextRuns()
    {
        var result = Read("<p>Hola <b>mundo</b> fin</p>", "html");

        Assert.Contains("Hola", result.Narration);
        Assert.Contains("mundo", result.Narration);
        Assert.Contains("fin", result.Narration);
    }

    [Fact]
    public void HtmlUnclosedTag_KeepsTrailingText()
    {
        var result = Read("<p>Hola sin cierre", "html");

        Assert.Contains("Hola sin cierre", result.Narration);
    }

    [Fact]
    public void ParameterDefaults_AreNarratedNotDropped()
    {
        var result = Read("def conectar(host=\"localhost\", puerto=1433):\n    pass", "python");

        Assert.Contains("con valor por defecto localhost", result.Narration);
        Assert.Contains("1433", result.Narration);
    }

    [Fact]
    public void DestructuredParameters_AllNamesAreNarrated()
    {
        var result = Read("function f({nombre, edad}) { return nombre; }", "javascript");

        Assert.Contains("nombre", result.Narration);
        Assert.Contains("edad", result.Narration);
    }

    [Fact]
    public void GenericCall_IsNotReadAsComparison()
    {
        var result = Read("Obtener<int>(5);", "csharp");

        Assert.Contains("Obtener", result.Narration);
        Assert.DoesNotContain("menor que", result.Narration);
    }

    [Fact]
    public void GenericNewInAssignment_IsNotReadAsComparison()
    {
        var result = Read("var l = new List<int> { 1, 2 };", "csharp");

        Assert.Contains("List", result.Narration);
        Assert.DoesNotContain("menor que", result.Narration);
    }

    [Fact]
    public void Ternary_IsNarratedAsConditionAndAlternative()
    {
        var result = Read("x = activo ? 1 : 2;", "csharp");

        Assert.Contains("si es cierto", result.Narration);
        Assert.Contains("si no", result.Narration);
        Assert.DoesNotContain("o alternativamente", result.Narration);
    }

    [Fact]
    public void LiteralMode_NamesCompoundOperators()
    {
        Assert.Contains("signo de más igual",
            Read("x += 5;", "csharp", SymbolMode.Literal).Narration);
        Assert.Contains("doble asterisco",
            Read("x = a ** b;", "csharp", SymbolMode.Literal).Narration);
    }

    [Fact]
    public void Increment_RespectsLiteralMode()
    {
        Assert.Contains("Incrementa i en uno",
            Read("i++;", "csharp").Narration);
        Assert.Contains("signo de más doble",
            Read("i++;", "csharp", SymbolMode.Literal).Narration);
    }

    [Fact]
    public void SqlDiamondOperator_IsNotEqualComparison()
    {
        var result = Read("SELECT * FROM t WHERE a <> b;", "sql");

        Assert.Contains("distinto de", result.Narration);
        Assert.DoesNotContain("menor que", result.Narration);
    }

    [Fact]
    public void SqlDoubledQuotes_CollapseToSingleQuote()
    {
        var result = Read("SELECT 'O''Brien';", "sql");

        Assert.Contains("O'Brien", result.Narration);
        Assert.DoesNotContain("O''Brien", result.Narration);
    }

    [Fact]
    public void PointerType_IsAnnounced()
    {
        var result = Read("int* p;", "csharp");

        Assert.Contains("puntero", result.Narration);
    }

    [Fact]
    public void DocCommentXmlTags_AreStripped()
    {
        var result = Read("/// <summary>Calcula la suma.</summary>\nint Sumar(int a) { return a; }",
            "csharp");

        Assert.Contains("Calcula la suma", result.Narration);
        Assert.DoesNotContain("summary", result.Narration);
    }

    [Fact]
    public void StandaloneDocstring_IsTextNotCodeFallback()
    {
        var result = Read("\"\"\"Documentación del módulo.\"\"\"\n\nx = 1", "python");

        Assert.Contains("Documentación del módulo", result.Narration);
        Assert.DoesNotContain("Código:", result.Narration);
    }

    [Fact]
    public void CoordinatorSecondPass_SymbolExceptionsDoNotReinterpretStringContent()
    {
        var coordinator = new ReadingCoordinator(new TextProcessor(), _engine, new StubPlayback());
        var prepared = coordinator.Prepare(new ReadingRequest("s = \"a+b\";")
        {
            Kind = ReadingInputKind.Code,
            TextOptions = new TextProcessingOptions
            {
                SymbolExceptions = new HashSet<string> { "+" }
            },
            CodeOptions = new CodeReadingOptions { Language = "csharp" }
        });

        Assert.Contains("a+b", prepared.SpokenText);
        Assert.DoesNotContain("signo de más", prepared.SpokenText);
    }

    [Fact]
    public void CoordinatorForcedLanguage_EntersCodeModeInAuto()
    {
        var coordinator = new ReadingCoordinator(new TextProcessor(), _engine, new StubPlayback());
        var prepared = coordinator.Prepare(new ReadingRequest("hola mundo")
        {
            Kind = ReadingInputKind.Auto,
            CodeOptions = new CodeReadingOptions { Language = "python" }
        });

        Assert.True(prepared.WasCode);
    }

    private sealed class StubPlayback : ISpeechPlaybackEngine
    {
        public PlaybackState State => PlaybackState.Idle;
        public PlaybackStatus CurrentStatus => new(PlaybackState.Idle, 0, 0, 0, null);
        public event EventHandler<PlaybackStatus>? StatusChanged { add { } remove { } }
        public event EventHandler<SpeechError>? ErrorOccurred { add { } remove { } }
        public Task PlayAsync(PlaybackRequest request, CancellationToken ct = default) => Task.CompletedTask;
        public Task PauseAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task ResumeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
