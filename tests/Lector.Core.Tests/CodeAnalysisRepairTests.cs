using Lector.Core.Abstractions;
using Lector.Core.CodeAnalysis;
using Lector.Core.Configuration;
using Lector.Core.Reading;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// Pruebas de regresión de la reparación PROMPT04.1. Cada caso reproduce un defecto
/// real observado en el analizador antes de la corrección y verifica el comportamiento
/// requerido por la especificación.
/// </summary>
public class CodeAnalysisRepairTests
{
    private readonly CodeReadingEngine _engine = new();

    // ------------------------------------------------------------------
    // A. Python: cadenas triples, multilínea y comentarios
    // ------------------------------------------------------------------

    [Fact]
    public void PythonTripleQuotedDocString_IsAStringNotAComment()
    {
        const string code = "def calcular():\n    \"\"\"\n    Calcula el resultado de una operación.\n    \"\"\"\n    return 10";

        var withComments = _engine.Read(code, new CodeReadingOptions
        {
            Language = "python",
            ReadComments = true
        });
        var withoutComments = _engine.Read(code, new CodeReadingOptions
        {
            Language = "python",
            ReadComments = false
        });

        Assert.Contains("Calcula el resultado", withComments.Narration);
        Assert.DoesNotContain("Comentario:", withComments.Narration);
        // Una cadena NUNCA debe desaparecer al desactivar los comentarios.
        Assert.Contains("Calcula el resultado", withoutComments.Narration);
    }

    [Fact]
    public void PythonTripleQuotedString_WithEscapedQuotesAndSymbols_KeepsContent()
    {
        const string code = "texto = \"\"\"Línea con \\\"comillas\\\" y + símbolos # no comentario\nsegunda línea\"\"\"";

        var result = _engine.Read(code, new CodeReadingOptions
        {
            Language = "python",
            ReadComments = true
        });

        Assert.Contains("Línea con", result.Narration);
        Assert.Contains("comillas", result.Narration);
        Assert.Contains("segunda línea", result.Narration);
        Assert.DoesNotContain("Comentario:", result.Narration);
    }

    [Fact]
    public void PythonSingleQuotedTripleString_IsNotAComment()
    {
        const string code = "texto = '''primera\nsegunda'''";
        var result = _engine.Read(code, new CodeReadingOptions
        {
            Language = "python",
            ReadComments = false
        });

        Assert.Contains("primera", result.Narration);
        Assert.Contains("segunda", result.Narration);
        Assert.DoesNotContain("Comentario:", result.Narration);
    }

    [Fact]
    public void PythonStringContainingHash_IsNotAComment()
    {
        const string code = "texto = \"# esto no es un comentario\"\n# esto sí es un comentario";
        var result = _engine.Read(code, new CodeReadingOptions
        {
            Language = "python",
            ReadComments = true
        });

        Assert.Contains("# esto no es un comentario", result.Narration);
        Assert.Contains("esto sí es un comentario", result.Narration);
    }

    [Fact]
    public void PythonFunctionClassConditionAndLoop_AreNarrated()
    {
        const string code = """
            class Calculadora:
                def calcular(self, a, b):
                    if a > b:
                        return a
                    for i in range(10):
                        print(i)
            """;
        var result = _engine.Read(code, new CodeReadingOptions { Language = "python" });

        Assert.Contains("Clase Calculadora", result.Narration);
        Assert.Contains("Función calcular", result.Narration);
        Assert.Contains("Si a mayor que b", result.Narration);
        Assert.Contains("Devuelve", result.Narration);
        Assert.Contains("Para cada", result.Narration);
    }

    // ------------------------------------------------------------------
    // B. JavaScript: instrucciones múltiples, flechas y bloques de una línea
    // ------------------------------------------------------------------

    [Fact]
    public void MultipleStatementsOnOneLine_AreSeparated()
    {
        const string code = "let edad = 16; let resultado = edad + 5;";
        var result = _engine.Read(code, new CodeReadingOptions { Language = "javascript" });

        Assert.Equal(2, result.Statements.Count(s => s.Kind == "variable"));
        Assert.Contains("edad", result.Narration);
        Assert.Contains("resultado", result.Narration);
    }

    [Fact]
    public void SingleLineBlock_NarratesConditionAndInnerStatement()
    {
        const string code = "if (activo) { ejecutar(); }";
        var result = _engine.Read(code, new CodeReadingOptions { Language = "csharp" });

        Assert.Contains("activo", result.Narration);
        Assert.Contains("ejecutar", result.Narration);
        Assert.Contains(result.Statements, s => s.Kind == "call" && s.Depth == 1);
    }

    [Fact]
    public void JavaScriptArrowFunctionWithInlineBlock_NarratesBody()
    {
        const string code = "const duplicar = (x) => { return x * 2; };";
        var result = _engine.Read(code, new CodeReadingOptions { Language = "javascript" });

        Assert.Contains("duplicar", result.Narration);
        Assert.Contains("Devuelve", result.Narration);
        Assert.Contains("multiplicado por", result.Narration);
    }

    [Fact]
    public void JavaScriptStringWithCommentLikeSymbols_IsNotAComment()
    {
        const string code = "const url = \"http://x/a+b?c#d\"; // comentario real";
        var result = _engine.Read(code, new CodeReadingOptions { Language = "javascript" });

        Assert.Contains("http://x/a+b?c#d", result.Narration);
        Assert.Contains("comentario real", result.Narration);
    }

    // ------------------------------------------------------------------
    // C. C#: bucles completos, métodos, clases y anidamiento
    // ------------------------------------------------------------------

    [Fact]
    public void ForLoop_NarratesAllThreeExpressions()
    {
        const string code = "for (int i = 0; i < 10; i++) { Console.WriteLine(i); }";
        var result = _engine.Read(code, new CodeReadingOptions { Language = "csharp" });

        Assert.Contains("Bucle para", result.Narration);
        Assert.Contains("int i igual a 0", result.Narration);
        Assert.Contains("i menor que 10", result.Narration);
        Assert.Contains("i incrementado en uno", result.Narration);
        Assert.Contains("Console", result.Narration);
    }

    [Fact]
    public void MultiLineMethod_IsRecognizedAsFunction()
    {
        const string code = "public class Demo\n{\n    public void Procesar(int valor)\n    {\n        Console.WriteLine(valor);\n    }\n}";
        var result = _engine.Read(code, new CodeReadingOptions { Language = "csharp" });

        Assert.Contains("Clase Demo", result.Narration);
        Assert.Contains("Función Procesar", result.Narration);
        Assert.Contains("Console", result.Narration);
    }

    [Fact]
    public void NestedBraces_PreserveEveryInnerInstruction()
    {
        const string code = "if (a)\n{\n    for (int i = 0; i < 3; i++)\n    {\n        while (b)\n        {\n            ejecutar();\n        }\n    }\n}";
        var result = _engine.Read(code, new CodeReadingOptions { Language = "csharp" });

        Assert.Contains("ejecutar", result.Narration);
        Assert.Contains("i incrementado en uno", result.Narration);
        Assert.Contains(result.Statements, s => s.Depth >= 3);
        Assert.Contains(result.Notes, n => n.Code == "CODE_NESTED");
    }

    [Fact]
    public void PythonForEachBody_IsNested()
    {
        const string code = "for i in range(3):\n    print(i)";
        var result = _engine.Read(code, new CodeReadingOptions { Language = "python" });

        Assert.Contains("Para cada", result.Narration);
        Assert.Contains("print", result.Narration);
        Assert.Contains(result.Statements, s => s.Depth >= 1);
        Assert.Contains(result.Notes, n => n.Code == "CODE_NESTED");
    }

    [Fact]
    public void PythonSingleLineSuite_PreservesInnerStatement()
    {
        const string code = "if activo: ejecutar()";
        var result = _engine.Read(code, new CodeReadingOptions { Language = "python" });

        Assert.Contains("activo", result.Narration);
        Assert.Contains("ejecutar", result.Narration);
        Assert.Contains(result.Statements, s => s.Kind == "call" && s.Depth == 1);
    }

    [Fact]
    public void FunctionCall_IsNotMisclassifiedAsDeclaration()
    {
        const string code = "Console.WriteLine(\"hola\");";
        var result = _engine.Read(code, new CodeReadingOptions { Language = "csharp" });

        Assert.Contains(result.Statements, s => s.Kind == "call");
        Assert.DoesNotContain(result.Statements,
            s => s.Kind == "function" && s.Original.Contains("WriteLine", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------
    // E. Preferencias: todos los componentes usan las mismas opciones
    // ------------------------------------------------------------------

    [Fact]
    public void ForLoop_RespectsSymbolModeAndIdentifierStyle()
    {
        const string code = "for (int indiceActual = 0; indiceActual < 10; indiceActual++) { }";
        var verbatim = _engine.Read(code, new CodeReadingOptions
        {
            Language = "csharp",
            SymbolMode = SymbolMode.Verbatim
        });
        Assert.Contains("<", verbatim.Narration);
        Assert.Contains("++", verbatim.Narration);

        var verbatimIdentifiers = _engine.Read(code, new CodeReadingOptions
        {
            Language = "csharp",
            IdentifierStyle = IdentifierPronunciation.Verbatim
        });
        Assert.Contains("indiceActual", verbatimIdentifiers.Narration);
        Assert.DoesNotContain("índice actual", verbatimIdentifiers.Narration);
    }

    [Fact]
    public void ForLoop_RespectsSymbolExceptionsAndReadStrings()
    {
        const string code = "for (int i = 0; \"secretoXYZ\" == etiqueta; i++) { }";
        var withException = _engine.Read(code, new CodeReadingOptions
        {
            Language = "csharp",
            SymbolExceptions = new HashSet<string>(StringComparer.Ordinal) { "++" }
        });
        Assert.Contains("signo de más", withException.Narration.ToLowerInvariant());

        var withoutStrings = _engine.Read(code, new CodeReadingOptions
        {
            Language = "csharp",
            ReadStrings = false
        });
        Assert.DoesNotContain("secretoXYZ", withoutStrings.Narration);
        Assert.Contains("cadena de texto", withoutStrings.Narration);
    }

    [Fact]
    public void Preferences_AreAppliedInsideNestedStructures()
    {
        const string code = "if (activo) { ejecutar(\"texto\"); }";
        var result = _engine.Read(code, new CodeReadingOptions
        {
            Language = "csharp",
            ReadStrings = false,
            IdentifierStyle = IdentifierPronunciation.Verbatim,
            Culture = ProcessingCulture.English
        });

        Assert.Contains("text string", result.Narration);
        Assert.Contains("ejecutar", result.Narration);
        Assert.DoesNotContain("texto", result.Narration);
    }

    [Fact]
    public void DifferentCultures_ProduceDifferentNarration()
    {
        const string code = "if (activo) { ejecutar(); }";
        var spanish = _engine.Read(code, new CodeReadingOptions
        {
            Language = "csharp",
            Culture = ProcessingCulture.Spanish
        });
        var english = _engine.Read(code, new CodeReadingOptions
        {
            Language = "csharp",
            Culture = ProcessingCulture.English
        });

        Assert.Contains("Si activo", spanish.Narration);
        Assert.Contains("If activo", english.Narration);
    }

    [Fact]
    public void CodeModeOff_KeepsOriginalTextThroughCoordinator()
    {
        var engine = new StubTextProcessor();
        var coordinator = new ReadingCoordinator(engine, _engine, new StubPlayback());
        var prepared = coordinator.Prepare(new ReadingRequest("let x = 1;")
        {
            Kind = ReadingInputKind.PlainText,
            TextOptions = new TextProcessingOptions()
        });

        Assert.False(prepared.WasCode);
        Assert.Contains("let x = 1", prepared.SpokenText);
    }

    [Fact]
    public void CodeModeOn_ProducesNarrationUsableByPlayback()
    {
        var coordinator = new ReadingCoordinator(new StubTextProcessor(), _engine, new StubPlayback());
        var prepared = coordinator.Prepare(new ReadingRequest("let x = 1;")
        {
            Kind = ReadingInputKind.Code,
            CodeOptions = new CodeReadingOptions { Language = "javascript" }
        });

        Assert.True(prepared.WasCode);
        Assert.Contains("Variable x", prepared.SpokenText);
    }

    [Fact]
    public async Task ReadingCoordinator_PlayAsync_ForwardsPreparedTextToInjectedEngine()
    {
        var playback = new StubPlayback();
        var coordinator = new ReadingCoordinator(new StubTextProcessor(), _engine, playback);

        await coordinator.PlayAsync(new ReadingRequest("Hola mundo")
        {
            Kind = ReadingInputKind.PlainText,
            Playback = new PlaybackRequest("texto sin preparar")
        });
        await coordinator.PlayAsync(new ReadingRequest("let x = 1;")
        {
            Kind = ReadingInputKind.Code,
            CodeOptions = new CodeReadingOptions { Language = "javascript" },
            Playback = new PlaybackRequest("texto sin preparar")
        });

        lock (playback.Requests)
        {
            Assert.Equal(2, playback.Requests.Count);
            Assert.Equal("Hola mundo", playback.Requests[0].SpokenText);
            Assert.Contains("Variable x", playback.Requests[1].SpokenText);
            Assert.All(playback.Requests, request =>
                Assert.NotEqual("texto sin preparar", request.SpokenText));
        }
    }

    // ------------------------------------------------------------------
    // D. Integridad: respaldo, código incompleto y mal formado
    // ------------------------------------------------------------------

    [Fact]
    public void UnknownAndIncompleteCode_UsesFallbackWithoutLosingContent()
    {
        var incomplete = _engine.Read("def incompleto( ");
        Assert.False(string.IsNullOrWhiteSpace(incomplete.Narration));

        var broken = _engine.Read("§§§ @@@ ¤¤¤");
        Assert.All(broken.Statements, s => Assert.True(s.WasFallback));
        Assert.All(broken.Statements, s => Assert.StartsWith("Código:", s.Natural));
    }

    [Fact]
    public void SingleLineBlock_DoesNotSilentlyLoseInnerCall()
    {
        const string code = "if (a) { uno(); dos(); }";
        var result = _engine.Read(code, new CodeReadingOptions { Language = "csharp" });
        var originals = string.Join(" ", result.Statements.Select(s => s.Original));

        Assert.Contains("uno()", originals);
        Assert.Contains("dos()", originals);
        Assert.Contains("uno", result.Narration);
        Assert.Contains("dos", result.Narration);
    }

    // ------------------------------------------------------------------
    // F. Lexer: regresiones de comillas triples, regex, números y '#'
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("csharp")]
    [InlineData("java")]
    public void TripleQuotedString_IsOneStringToken(string language)
    {
        var tokens = SourceLexer.Tokenize("var s = \"\"\"Hola mundo\"\"\";", language);
        var strings = tokens.Where(t => t.Kind == CodeTokenKind.String).ToArray();

        Assert.Single(strings);
        Assert.Equal("\"\"\"Hola mundo\"\"\"", strings[0].Text);
    }

    [Fact]
    public void JavaScriptTripleQuotes_ExcludeBackticks()
    {
        var doubles = SourceLexer.Tokenize("const s = \"\"\"Hola\"\"\";", "javascript")
            .Where(t => t.Kind == CodeTokenKind.String).ToArray();
        Assert.Contains(doubles, t => t.Text == "\"\"\"Hola\"\"\"");

        var ticks = SourceLexer.Tokenize("const s = ```Hola```;", "javascript")
            .Where(t => t.Kind == CodeTokenKind.String).ToArray();
        Assert.True(ticks.Length >= 2); // las plantillas no se tratan como triples
    }

    [Fact]
    public void JavaScriptRegex_IsOneStringToken_AndDivisionStillWorks()
    {
        var tokens = SourceLexer.Tokenize("const re = /a[b/]c+/gi; const x = 10 / 2;", "javascript");
        var strings = tokens.Where(t => t.Kind == CodeTokenKind.String).Select(t => t.Text).ToArray();

        Assert.Contains("/a[b/]c+/gi", strings);
        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.Operator && t.Is("/"));
    }

    [Fact]
    public void JavaScriptRegex_AfterReturn_IsNotADivision()
    {
        var tokens = SourceLexer.Tokenize("function f() { return /x/; }", "javascript");
        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.String && t.Is("/x/"));
    }

    [Theory]
    [InlineData("const o = { p: /a[b/]c/gi };", "/a[b/]c/gi")]
    [InlineData("const a = [/x/, /y/];", "/x/")]
    [InlineData("throw /x/;", "/x/")]
    [InlineData("switch (x) { case /y/: break; }", "/y/")]
    [InlineData("const t = typeof /z/;", "/z/")]
    public void JavaScriptRegex_IsRecognizedInExpressionContexts(string source, string expected)
    {
        var tokens = SourceLexer.Tokenize(source, "javascript");

        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.String && t.Is(expected));
    }

    [Fact]
    public void RangeAndHexMinus_AreSeparateTokens()
    {
        var tokens = SourceLexer.Tokenize("var a = 1..10; var b = 0xFE-1;", "csharp");
        var numbers = tokens.Where(t => t.Kind == CodeTokenKind.Number).Select(t => t.Text).ToArray();

        Assert.Contains("1", numbers);
        Assert.Contains("10", numbers);
        Assert.Contains("0xFE", numbers);
        Assert.DoesNotContain(numbers, n => n.Contains('-'));
        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.Operator && t.Is(".."));
        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.Operator && t.Is("-"));
    }

    [Fact]
    public void HashComment_OnlyInProfilesThatDeclareIt()
    {
        var csharp = SourceLexer.Tokenize("var x = 1; # nota", "csharp");
        Assert.DoesNotContain(csharp, t => t.Kind == CodeTokenKind.Comment);

        var ruby = SourceLexer.Tokenize("x = 1 # nota", "ruby");
        Assert.Contains(ruby, t => t.Kind == CodeTokenKind.Comment && t.Text.Contains("nota"));
    }

    // ------------------------------------------------------------------
    // Stubs de integración (sin audio real, sin servicios externos)
    // ------------------------------------------------------------------

    private sealed class StubTextProcessor : ITextProcessor
    {
        public ProcessedText Process(string text, TextProcessingOptions? options = null) =>
            new(text, Array.Empty<ProcessingNote>());
    }

    private sealed class StubPlayback : ISpeechPlaybackEngine
    {
        public List<PlaybackRequest> Requests { get; } = new();
        public PlaybackState State => PlaybackState.Idle;
        public PlaybackStatus CurrentStatus => new(PlaybackState.Idle, 0, 0, 0, null);
        public event EventHandler<PlaybackStatus>? StatusChanged { add { } remove { } }
        public event EventHandler<SpeechError>? ErrorOccurred { add { } remove { } }

        public Task PlayAsync(PlaybackRequest request, CancellationToken ct = default)
        {
            lock (Requests) Requests.Add(request);
            return Task.CompletedTask;
        }
        public Task PauseAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task ResumeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
