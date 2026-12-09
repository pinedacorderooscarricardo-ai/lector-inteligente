using Lector.Core.Abstractions;
using Lector.Core.Audio;
using Lector.Core.CodeAnalysis;
using Lector.Core.Configuration;
using Lector.Core.Reading;
using Lector.Core.Speech;
using Lector.Core.TextProcessing;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// Cobertura asertada de los huecos que el antiguo NarrationProbeTests solo
/// imprimía (sin asserts): varios métodos por clase, else/elif/while/switch,
/// comentarios de bloque, interpolación, cadenas raw, SQL/CSS/HTML multilínea
/// y los modos de símbolos Literal/Omit en código.
/// </summary>
public class CodeNarrationCoverageTests
{
    private readonly CodeReadingEngine _engine = new();

    private CodeReadingResult Read(string code, string language, CodeReadingMode mode = CodeReadingMode.Natural,
        SymbolMode symbolMode = SymbolMode.Interpret) =>
        _engine.Read(code, new CodeReadingOptions { Language = language, Mode = mode, SymbolMode = symbolMode });

    [Fact]
    public void CSharpClassWithSeveralMethods_NarratesEveryMethod()
    {
        var result = Read("""
            public class Calculadora
            {
                public int Sumar(int a, int b)
                {
                    return a + b;
                }

                public int Restar(int a, int b)
                {
                    return a - b;
                }
            }
            """, "csharp");

        Assert.Contains("Clase Calculadora", result.Narration);
        Assert.Contains("Función Sumar con parámetros a y b, que devuelve entero", result.Narration);
        Assert.Contains("Función Restar con parámetros a y b, que devuelve entero", result.Narration);
        Assert.Contains("Devuelve el valor de a más b", result.Narration);
        Assert.Contains("Devuelve el valor de a menos b", result.Narration);
        Assert.Equal(2, result.Statements.Count(s => s.Kind == "function"));
    }

    [Fact]
    public void CSharpAllmanClass_MembersAreFields()
    {
        var result = Read("""
            public class Persona
            {
                public string Nombre { get; set; }
                public int Edad => _edad;
                private readonly List<int> _valores = new();
            }
            """, "csharp");

        Assert.Contains("Propiedad Nombre de tipo texto, con lectura y escritura", result.Narration);
        Assert.Contains("Propiedad Edad de tipo entero, que devuelve edad", result.Narration);
        Assert.Contains(result.Statements, s => s.Kind == "field" && s.Original.Contains("_valores"));
    }

    [Fact]
    public void ConditionalsElseElifAndElseIf_AreNarrated()
    {
        var python = Read("""
            if a > 0:
                uno()
            elif a == 0:
                dos()
            else:
                tres()
            """, "python");
        Assert.Contains("Si a mayor que", python.Narration);
        Assert.Contains("En caso contrario, si a igual a 0", python.Narration);
        Assert.Contains("En caso contrario", python.Narration);

        var csharp = Read("if (a) { uno(); } else if (b) { dos(); } else { tres(); }", "csharp");
        Assert.Contains("Si a, entonces", csharp.Narration);
        Assert.Contains("En caso contrario, si b", csharp.Narration);
        Assert.Contains("tres", csharp.Narration);
    }

    [Fact]
    public void WhileLoopAndSwitch_AreNarrated()
    {
        var loop = Read("while (activo) { avanzar(); }", "csharp");
        Assert.Contains("Mientras activo", loop.Narration);
        Assert.Contains("avanzar", loop.Narration);

        var sw = Read("""
            switch (x) {
              case 1: uno(); break;
              default: dos(); break;
            }
            """, "csharp");
        Assert.Contains("Selección según x", sw.Narration);
        Assert.Contains("Caso 1", sw.Narration);
        Assert.Contains("Caso por defecto", sw.Narration);
        Assert.Contains("Sale del bloque actual", sw.Narration);
    }

    [Fact]
    public void BlockComments_AreReadAsComments()
    {
        var csharp = Read("int x = 1; /* suma total */\n/* bloque\n   de varias líneas */\nint y = 2;", "csharp");
        Assert.Contains("suma total", csharp.Narration);
        Assert.Contains("bloque de varias líneas", csharp.Narration);

        var html = Read("<!-- comentario inicial -->\n<p>Hola</p>", "html");
        Assert.Contains("comentario inicial", html.Narration);

        var without = _engine.Read("/* secreto */\nx = 1;", new CodeReadingOptions
        {
            Language = "csharp",
            ReadComments = false
        });
        Assert.DoesNotContain("secreto", without.Narration);
    }

    [Fact]
    public void MultilineSql_KeepsCommasAsPauses()
    {
        var result = Read("""
            SELECT nombre, edad
            FROM usuarios
            WHERE edad > 18
            ORDER BY nombre;
            """, "sql");

        Assert.Contains("SELECT nombre, edad FROM usuarios WHERE edad mayor que 18 ORDER BY nombre", result.Narration);
        Assert.Single(result.Statements);
    }

    [Fact]
    public void SqlProcedureBeginEnd_IsOneStatement()
    {
        var result = Read("CREATE PROCEDURE p AS BEGIN SELECT 1; SELECT 2; END;", "sql");
        Assert.Single(result.Statements, s => s.Kind == "sql");
        Assert.Contains("SELECT 2", result.Narration);
    }

    [Fact]
    public void SqlGoSeparator_SplitsBatches()
    {
        var result = Read("SELECT 1;\nGO\nSELECT 2;", "sql");
        Assert.Equal(2, result.Statements.Count(s => s.Kind == "sql"));
    }

    [Fact]
    public void MultilineHtmlTag_NarratesClassAndIdNaturally()
    {
        var result = Read("""
            <div
              class="caja"
              id="principal">
              Hola mundo
            </div>
            """, "html");

        Assert.Contains("clase caja, identificador principal", result.Narration);
        Assert.Contains("Texto: Hola mundo", result.Narration);
        Assert.Contains("Cierre de etiqueta div", result.Narration);
    }

    [Fact]
    public void SingleLineNestedHtml_KeepsInnerElements()
    {
        var result = Read("<div><p>Hola</p></div>", "html");
        Assert.Contains("etiqueta p", result.Narration);
        Assert.Contains("contenido Hola", result.Narration);
        Assert.Contains("Cierre de etiqueta div", result.Narration);
    }

    [Fact]
    public void CPreprocessorAndMain_AreNarrated()
    {
        var result = Read("""
            #include <stdio.h>
            #define MAX 100
            int main(void) {
                printf("hola");
                return 0;
            }
            """, "c");

        Assert.Contains("Importa <stdio.h>", result.Narration);
        Assert.Contains("Directiva define MAX 100", result.Narration);
        Assert.Contains("Función main, que devuelve entero", result.Narration);
    }

    [Fact]
    public void GenericMethodAndAwait_AreNarrated()
    {
        var generic = Read("public T Obtener<T>(int id) { return default; }", "csharp");
        Assert.Contains("Función Obtener con parámetro id", generic.Narration);
        Assert.Contains(generic.Statements, s => s.Kind == "function");

        var awaited = Read("await cliente.GuardarAsync(datos);", "csharp");
        Assert.Contains(awaited.Statements, s => s.Kind == "await");
        Assert.Contains("datos", awaited.Narration);
    }

    [Fact]
    public void GenericParameterWithNestedGenerics_IsOneParameter()
    {
        var result = Read("public void M(Dictionary<string, List<int>> mapa) { }", "csharp");
        Assert.Single(result.Statements, s => s.Kind == "function");
        // Un solo parámetro: si la coma del genérico separara, se leería
        // «parámetros string, int y mapa».
        Assert.Contains("con parámetro mapa", result.Narration);
        Assert.DoesNotContain("string, int y mapa", result.Narration);
    }

    [Fact]
    public void WhereConstraintWithNew_IsStillAFunction()
    {
        var result = Read("public T Obtener<T>() where T : new() { return default; }", "csharp");
        Assert.Contains(result.Statements, s => s.Kind == "function" && s.Original.Contains("Obtener"));
    }

    [Fact]
    public void CppTrailingReturn_UsesFinalType()
    {
        var result = Read("""
            #include <iostream>
            auto Nombre() -> std::string {
                return "Ana";
            }
            """, "cpp");

        Assert.Contains("que devuelve std string", result.Narration);
        Assert.DoesNotContain("devuelve auto", result.Narration);
        Assert.DoesNotContain("::", result.Narration);
    }

    [Fact]
    public void JavaClassAndMain_AreNarrated()
    {
        var result = Read("""
            public class Demo {
                public static void main(String[] args) {
                    System.out.println("hola");
                }
            }
            """, "java");

        Assert.Contains("Clase Demo", result.Narration);
        Assert.Contains("Función main con parámetro args", result.Narration);
        Assert.Contains("Llama a System out println con hola", result.Narration);
    }

    [Fact]
    public void PythonDecoratorAndNestedFunction_AreNarrated()
    {
        var decorator = Read("""
            @app.route("/")
            def inicio():
                return "hola"
            """, "python");
        Assert.Contains("Decorador app route", decorator.Narration);
        Assert.Contains("Función inicio", decorator.Narration);

        var sameLine = Read("@staticmethod def crear():\n    return 1", "python");
        Assert.Contains("Decorador staticmethod", sameLine.Narration);
        Assert.Contains("Función crear", sameLine.Narration);

        var nested = Read("""
            def externa():
                def interna():
                    return 1
                return interna()
            """, "python");
        Assert.Contains("Función externa", nested.Narration);
        Assert.Contains("Función interna", nested.Narration);
        Assert.Contains(nested.Statements, s => s.Kind == "function" && s.Depth >= 1);
    }

    [Fact]
    public void CSharpAttributeOnSameLine_IsNotLost()
    {
        var result = Read("[HttpGet] public string Obtener() { return \"ok\"; }", "csharp");
        Assert.Contains(result.Statements, s => s.Kind == "attribute");
        Assert.Contains(result.Statements, s => s.Kind == "function");
    }

    [Fact]
    public void CssBlockAndFontFace_AreNarrated()
    {
        var block = Read(".boton {\n  color: red;\n  font-size: 14px;\n}", "css");
        Assert.Contains("Selector .boton con las propiedades color: red, font-size: 14px", block.Narration);

        var fontFace = Read("@font-face { font-family: Inter; }", "css");
        Assert.Contains("Declaración font family: Inter", fontFace.Narration);
    }

    [Fact]
    public void TypeScriptInterfaceWithOptionalMember_AreNarrated()
    {
        var result = Read("""
            interface Usuario {
              nombre: string;
              edad?: number;
            }
            """, "typescript");

        Assert.Contains("Interfaz Usuario", result.Narration);
        Assert.Contains("Propiedad nombre de tipo texto", result.Narration);
        Assert.Contains("Propiedad edad opcional", result.Narration);
    }

    [Fact]
    public void ClassBases_AreNarrated()
    {
        var csharp = Read("public class Perro : Animal { }", "csharp");
        Assert.Contains("que hereda de Animal", csharp.Narration);

        var python = Read("class Perro(Animal):\n    pass", "python");
        Assert.Contains("que hereda de Animal", python.Narration);
    }

    [Fact]
    public void ObjectLiteralMultiline_IsOneVariableStatement()
    {
        var result = Read("const o = {\n  a: 1,\n  b: 2\n};", "javascript");
        Assert.Single(result.Statements);
        Assert.Contains(result.Statements, s => s.Kind == "variable");
    }

    [Fact]
    public void TypeScriptObjectTypeAnnotation_IsOneVariableStatement()
    {
        var result = Read("const x: { a: number } = { a: 1 };", "typescript");
        Assert.Single(result.Statements);
        Assert.Contains(result.Statements, s => s.Kind == "variable");
    }

    [Fact]
    public void NestedInlineIf_KeepsInnerCall()
    {
        var result = Read("if (a) if (b) uno();", "csharp");
        Assert.Contains("uno", result.Narration);
        Assert.Contains(result.Statements, s => s.Kind == "call" && s.Depth >= 2);
    }

    [Fact]
    public void DoWhileInlineBody_IsNotLost()
    {
        var result = Read("do uno(); while (a);", "csharp");
        Assert.Contains("uno", result.Narration);
        Assert.Contains("Mientras a", result.Narration);
    }

    [Fact]
    public void NamespaceWithAndNew_AreNarrated()
    {
        var ns = Read("namespace MiApp.Negocio { }", "csharp");
        Assert.Contains("Espacio de nombres Mi app Negocio", ns.Narration);

        var withBlock = Read("with open('x') as f:\n    pass", "python");
        Assert.Contains("Con open x como f", withBlock.Narration);

        var created = Read("var p = new Persona(\"Ana\");", "csharp");
        Assert.Contains("con valor nuevo Persona Ana", created.Narration);
    }

    [Fact]
    public void TupleAssignmentAndCallAssignment_DoNotInventVariables()
    {
        var tuple = Read("a, b = 1, 2;", "python");
        Assert.Contains(tuple.Statements, s => s.WasFallback);

        var callAssign = Read("foo(x = 5);", "python");
        Assert.Contains(callAssign.Statements, s => s.Kind == "call");
        Assert.DoesNotContain(callAssign.Statements, s => s.Kind == "assignment");
    }

    [Fact]
    public void ImportModule_KeepsSpaces()
    {
        var result = Read("from collections.abc import OrderedDict", "python");
        Assert.Contains("collections.abc import OrderedDict", result.Narration);
        Assert.DoesNotContain("abcimport", result.Narration);
    }

    [Fact]
    public void IncompleteShapes_StillNarrateContent()
    {
        var brace = Read("if (a) { ejecutar();", "csharp");
        Assert.Contains("ejecutar", brace.Narration);

        var str = Read("x = \"abc", "csharp");
        Assert.Contains("abc", str.Narration);

        var truncatedClass = Read("public class Demo { public void M() {", "csharp");
        Assert.Contains("Clase Demo", truncatedClass.Narration);
    }

    [Fact]
    public void UnicodeInCode_IsPreserved()
    {
        var result = Read("nombre = \"café 😊\";\n// comentario con ñ y ü", "python");
        Assert.Contains("café", result.Narration);
        Assert.Contains("comentario con ñ y ü", result.Narration);
    }

    [Fact]
    public void LiteralSymbolMode_InCode_SpeaksSymbolNames()
    {
        var literal = Read("total = precio + cantidad;", "csharp", symbolMode: SymbolMode.Literal);
        Assert.Contains("signo de más", literal.Narration);
        Assert.Contains("igual", literal.Narration);
        Assert.DoesNotContain("más cantidad", literal.Narration.Replace("signo de más", ""));

        var omit = Read("if (a != b) { }", "csharp", symbolMode: SymbolMode.Omit);
        // Omitir nunca elimina el significado: != sigue siendo desigualdad.
        Assert.Contains("distinto de", omit.Narration);
    }

    [Fact]
    public void TechnicalMode_CommentsAndStatements_AreCoherent()
    {
        var result = _engine.Read("// hola\nif (x >= 1) { y = 2; }", new CodeReadingOptions
        {
            Language = "csharp",
            Mode = CodeReadingMode.TechnicalFallback
        });

        Assert.Contains("hola", result.Narration);
        Assert.Contains(">=", result.Narration);
        // Statements refleja el modo técnico, no la narración natural.
        Assert.All(result.Statements, s => Assert.False(s.Natural.StartsWith("Si ", StringComparison.Ordinal)));
    }

    [Fact]
    public void ForcedLanguageAlias_IsNormalizedAndReportedAsForced()
    {
        var result = _engine.Read("x = 1;", new CodeReadingOptions { Language = "C#" });
        Assert.Equal("csharp", result.DetectedLanguage);
        Assert.Equal(DetectionSource.Forced, result.Detection!.Source);
        Assert.DoesNotContain(result.Notes, n => n.Code == "CODE_UNKNOWN");
    }

    [Fact]
    public void SpecializedAnalyzer_UsedAndFailureFallsBack()
    {
        var engine = new CodeReadingEngine();
        engine.RegisterAnalyzer(new StubStatementAnalyzer());
        var specialized = engine.Read("lo que sea", new CodeReadingOptions { Language = "stubx" });
        Assert.Contains("narración del especialista", specialized.Narration);

        var failing = new CodeReadingEngine();
        failing.RegisterAnalyzer(new ThrowingAnalyzer());
        var fallback = failing.Read("x = 1;", new CodeReadingOptions { Language = "brokenx" });
        Assert.False(string.IsNullOrWhiteSpace(fallback.Narration));
        Assert.Contains(fallback.Notes, n => n.Code == "CODE_ANALYZER_FAILED");
    }

    [Fact]
    public void RealTextProcessorSecondPass_PreservesCodeStringContent()
    {
        var coordinator = new ReadingCoordinator(new TextProcessor(), _engine, new StubPlaybackEngine());
        var prepared = coordinator.Prepare(new ReadingRequest("url = \"http://x/a+b\";")
        {
            Kind = ReadingInputKind.Code,
            CodeOptions = new CodeReadingOptions { Language = "csharp" }
        });

        Assert.True(prepared.WasCode);
        Assert.Contains("http://x/a+b", prepared.SpokenText);
    }

    // ------------------------------------------------------------------
    // Lexer
    // ------------------------------------------------------------------

    [Fact]
    public void InterpolatedStringWithNestedQuotes_IsOneToken()
    {
        var tokens = SourceLexer.Tokenize("var s = $\"{d[\"k\"]}\";", "csharp");
        var strings = tokens.Where(t => t.Kind == CodeTokenKind.String).ToArray();
        Assert.Single(strings);
        Assert.Equal("$\"{d[\"k\"]}\"", strings[0].Text);
    }

    [Fact]
    public void InterpolatedString_NarratesHoleAsExpression()
    {
        var result = Read("var saludo = $\"Hola {nombre}, tienes {edad + 1} años\";", "csharp");
        Assert.Contains("Hola nombre", result.Narration);
        Assert.Contains("edad más 1", result.Narration);
        Assert.DoesNotContain("{", result.Narration);
    }

    [Fact]
    public void JavaScriptTemplate_NarratesHoleAsExpression()
    {
        var result = Read("const s = `Hola ${nombre} y ${a + b}`;", "javascript");
        Assert.Contains("Hola nombre", result.Narration);
        Assert.Contains("a más b", result.Narration);
        Assert.DoesNotContain("${", result.Narration);
    }

    [Fact]
    public void RawStringRunLength_IsRespected()
    {
        var tokens = SourceLexer.Tokenize("var s = \"\"\"Hola mundo\"\"\";", "csharp");
        var strings = tokens.Where(t => t.Kind == CodeTokenKind.String).ToArray();
        Assert.Single(strings);
        Assert.Equal("\"\"\"Hola mundo\"\"\"", strings[0].Text);

        var four = SourceLexer.Tokenize("var s = \"\"\"\"a \"\"\" b\"\"\"\";", "csharp")
            .Where(t => t.Kind == CodeTokenKind.String).ToArray();
        Assert.Single(four);
    }

    [Fact]
    public void SqlDoubledQuote_IsOneString()
    {
        var tokens = SourceLexer.Tokenize("SELECT * FROM t WHERE nombre = 'O''Brien';", "sql");
        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.String && t.Text == "'O''Brien'");
    }

    [Fact]
    public void UnterminatedJsString_ResyncsAtNewline()
    {
        var tokens = SourceLexer.Tokenize("const s = \"abc\nx = 1;", "javascript");
        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.String && t.Text.Contains("abc"));
        Assert.Contains(tokens, t => t.IsWord("x"));
    }

    [Fact]
    public void RegexAfterPostfixIncrement_IsDivision()
    {
        var tokens = SourceLexer.Tokenize("i++ / 2; const re = /x/;", "javascript");
        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.Operator && t.Is("/"));
        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.String && t.Is("/x/"));
    }

    [Fact]
    public void RegexAfterNewlineOperator_IsRegex()
    {
        var tokens = SourceLexer.Tokenize("const re =\n/x+/g;", "javascript");
        Assert.Contains(tokens, t => t.Kind == CodeTokenKind.String && t.Is("/x+/g"));
    }

    [Fact]
    public void NumberSeparators_AreOneNumber()
    {
        var underscore = SourceLexer.Tokenize("var a = 1_000_000;", "csharp")
            .Where(t => t.Kind == CodeTokenKind.Number).Select(t => t.Text).ToArray();
        Assert.Contains("1_000_000", underscore);

        var apostrophe = SourceLexer.Tokenize("int a = 1'000'000;", "cpp")
            .Where(t => t.Kind == CodeTokenKind.Number).Select(t => t.Text).ToArray();
        Assert.Contains("1'000'000", apostrophe);
    }

    [Fact]
    public void StringEscapes_DoNotSpeakBackslashLetters()
    {
        var result = Read("mensaje = \"línea\\nnueva\\ttab\";", "csharp");
        Assert.Contains("línea nueva tab", result.Narration);
        Assert.DoesNotContain("barra", result.Narration);
    }

    [Fact]
    public void VerbatimString_DoubledQuotesCollapse()
    {
        var result = Read("var s = @\"di \"\"hola\"\"\";", "csharp");
        Assert.Contains("di \"hola\"", result.Narration);
    }

    [Fact]
    public void RegexLiteral_NarratesPatternWithoutFlagsGlued()
    {
        var result = Read("const re = /ab+c/gi;", "javascript");
        Assert.Contains("expresión regular ab+c", result.Narration);
        Assert.DoesNotContain("ab+c/gi", result.Narration);
    }

    [Fact]
    public void IdentifierAcronymAfterLowercase_KeepsAcronym()
    {
        var result = Read("x = myHTTPResponse;", "csharp");
        Assert.Contains("my HTTP Response", result.Narration);
    }

    [Fact]
    public void ClampOperators_AreAssignmentStatements()
    {
        var result = Read("x <<= 2;\ny &&= activo;", "csharp");
        Assert.Contains(result.Statements, s => s.Kind == "assignment");
        Assert.Equal(2, result.Statements.Count(s => s.Kind == "assignment"));
    }

    // ------------------------------------------------------------------
    // Detección fragmentaria
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("SELECT 1", "sql")]
    [InlineData("DROP TABLE usuarios", "sql")]
    [InlineData(".boton { }", "css")]
    [InlineData("[1, 2, 3]", "json")]
    public void FragmentDetection(string code, string expected)
    {
        Assert.Equal(expected, _engine.DetectLanguage(code));
    }

    [Fact]
    public void CSharpExpressionBodiedMember_IsNotDetectedAsJavaScript()
    {
        var detected = _engine.DetectLanguage("public int Edad => _edad;");
        Assert.NotEqual("javascript", detected);
    }

    // ------------------------------------------------------------------
    // Stubs
    // ------------------------------------------------------------------

    private sealed class StubStatementAnalyzer : ICodeAnalyzer
    {
        public string LanguageId => "stubx";
        public bool CanAnalyze(string source) => true;
        public IReadOnlyList<CodeStatement> Analyze(string source, CodeReadingOptions options) =>
            new[] { new CodeStatement(1, source, "narración del especialista.", "narración del especialista.", "fallback") };
    }

    private sealed class ThrowingAnalyzer : ICodeAnalyzer
    {
        public string LanguageId => "brokenx";
        public bool CanAnalyze(string source) => true;
        public IReadOnlyList<CodeStatement> Analyze(string source, CodeReadingOptions options) =>
            throw new InvalidOperationException("fallo simulado del especialista");
    }

    private sealed class StubPlaybackEngine : ISpeechPlaybackEngine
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

/// <summary>Pruebas de las correcciones de continuidad: segmentador, prefetch, motor directo e inspector WAV.</summary>
public class SpeechContinuityFixTests
{
    [Fact]
    public void Segmenter_PrefersSentenceBoundaryAtSixtyPercent()
    {
        var segmenter = new LinguisticSegmenter();
        var first = "Una oración completa con varias palabras aquí.";
        var text = first + " " + string.Join(" ", Enumerable.Repeat("palabra", 30));

        var segments = segmenter.Segment(text, 60);

        Assert.True(segments.Count > 1);
        Assert.True(segments[0].Text.EndsWith('.'), $"El primer fragmento debería cerrar la oración: {segments[0].Text}");
        Assert.All(segments, s => Assert.True(s.Text.Length <= 60));
        Assert.Equal(
            text.Replace(" ", ""),
            string.Concat(segments.Select(s => s.Text.Replace(" ", ""))));
    }

    [Fact]
    public void Segmenter_NeverSplitsSurrogatePairs()
    {
        var segmenter = new LinguisticSegmenter();
        var word = string.Concat(Enumerable.Repeat("😊", 100));

        // Límite impar (61): el corte ingenuo caería dentro de un par surrogado.
        var segments = segmenter.Segment(word, 61);

        Assert.Equal(word, string.Concat(segments.Select(s => s.Text)));
        foreach (var segment in segments)
        {
            // Ningún fragmento puede quedar con un surrogado huérfano.
            var runes = segment.Text.EnumerateRunes().ToArray();
            Assert.Equal(segment.Text.Length, runes.Sum(r => r.Utf16SequenceLength));
        }
    }

    [Fact]
    public void AdaptivePrefetch_ResetSeedsRequestedTarget()
    {
        var controller = new AdaptivePrefetchController(2, 1, 8);
        controller.Reset(5);
        Assert.Equal(5, controller.Target);

        controller.RecordPlayback(TimeSpan.FromMilliseconds(100));
        controller.RecordSynthesis(TimeSpan.FromMilliseconds(500));
        controller.Reset();
        // Reset sin argumento vuelve al objetivo sembrado, no al de construcción.
        Assert.Equal(5, controller.Target);
    }

    [Fact]
    public async Task DirectEngine_FailedFragmentIsNotRetriedAndReadingContinues()
    {
        var engine = new FailingOnceEngine { FailuresRemaining = 1 };
        var playback = new DirectSpeechPlaybackEngine(engine);
        var text = string.Join(" ", Enumerable.Range(1, 60).Select(i => $"frag{i}"));

        await playback.PlayAsync(new PlaybackRequest(text, MaxFragmentLength: 60));
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!PlaybackStateMachine.IsTerminal(playback.State) && DateTime.UtcNow < deadline)
            await Task.Delay(10);

        Assert.Equal(PlaybackState.Failed, playback.State);
        // Un intento por fragmento: el primero falló y NO se re-habló (sin
        // duplicar lo ya oído); el resto sí se reprodujo.
        Assert.Equal(1, engine.AttemptsPerText.Values.Min());
        Assert.True(engine.SpokenTexts.Count > 1);
        await playback.DisposeAsync();
    }

    [Fact]
    public void WavInspector_IoErrorReturnsFalseInsteadOfThrowing()
    {
        using var stream = new ThrowingStream();
        Assert.False(WavFormatInspector.TryRead(stream, out _));
    }

    private sealed class ThrowingStream : MemoryStream
    {
        public override int Read(byte[] buffer, int offset, int count) =>
            throw new IOException("fallo simulado de lectura");
    }

#pragma warning disable CS0067
    private sealed class FailingOnceEngine : ISpeechEngine
    {
        private int _attempts;
        public string Id => "failingonce";
        public string DisplayName => "Motor con un fallo";
        public string Platform => "Prueba";
        public bool RequiresInternet => false;
        public string? CurrentVoiceId => null;
        public int FailuresRemaining { get; set; }
        public List<string> SpokenTexts { get; } = new();
        public Dictionary<string, int> AttemptsPerText { get; } = new();

        public Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SpeechVoice>>(Array.Empty<SpeechVoice>());
        public Task SelectVoiceAsync(string voiceId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task SpeakAsync(SpeechRequest request, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _attempts);
            lock (SpokenTexts)
            {
                SpokenTexts.Add(request.Text);
                AttemptsPerText.TryGetValue(request.Text, out var n);
                AttemptsPerText[request.Text] = n + 1;
            }
            if (FailuresRemaining > 0)
            {
                FailuresRemaining--;
                throw new InvalidOperationException("fallo simulado antes de sonar");
            }
            return Task.CompletedTask;
        }
        public void SetRate(double rate) { }
        public void SetVolume(double volume) { }
        public void SetPitch(double pitch) { }
        public void Stop() { }
        public event EventHandler<SpeechProgress>? ProgressChanged;
        public event EventHandler<SpeechError>? ErrorOccurred;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
#pragma warning restore CS0067
}
