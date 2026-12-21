using Lector.Core.Abstractions;
using Lector.Core.CodeAnalysis;
using Lector.Core.Configuration;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

public class CodeReadingEngineTests
{
    private readonly CodeReadingEngine _engine = new();

    [Fact]
    public void NaturalMode_ExplainsAssignment()
    {
        var result = _engine.Read("total = precio * cantidad");
        Assert.Contains("total", result.Narration);
        Assert.Contains("multiplicado por", result.Narration);
    }

    [Fact]
    public void DeeplyNestedGenericType_DoesNotOverflowTheStack()
    {
        // 5000 niveles de genérico en un solo tipo: la recursión de TypeName
        // debe caparse (32) en vez de desbordar la pila, que es incapturable.
        var type = string.Concat(Enumerable.Repeat("A<", 5000)) + "B" +
                   string.Concat(Enumerable.Repeat(">", 5000));
        var result = _engine.Read($"{type} valor;");

        Assert.False(string.IsNullOrWhiteSpace(result.Narration));
    }

    [Fact]
    public void DeeplyNestedArrayType_DoesNotOverflowTheStack()
    {
        var type = "entero" + string.Concat(Enumerable.Repeat("[]", 5000));
        var result = _engine.Read($"{type} valores;");

        Assert.False(string.IsNullOrWhiteSpace(result.Narration));
    }

    [Fact]
    public void ExplanationMode_DifferentFromNatural()
    {
        var options = new CodeReadingOptions { Mode = CodeReadingMode.Explanation };
        var natural = _engine.Read("total = precio * cantidad");
        var explanation = _engine.Read("total = precio * cantidad", options);
        Assert.NotEqual(natural.Narration, explanation.Narration);
        Assert.Contains("Se almacena", explanation.Narration);
    }

    [Fact]
    public void DetectsPython()
    {
        Assert.Equal("python", _engine.DetectLanguage("def saludar(nombre):\n    print(nombre)"));
    }

    [Fact]
    public void DetectsJavaScriptAndSql()
    {
        Assert.Equal("javascript", _engine.DetectLanguage("const x = 1;\nfunction f() { return x; }"));
        Assert.Equal("sql", _engine.DetectLanguage("SELECT * FROM usuarios"));
    }

    [Theory]
    [InlineData("def saludar(nombre):\n    print(nombre)", "python")]
    [InlineData("using System;\nnamespace Demo { public class A { public void M() { Console.WriteLine(1); } } }", "csharp")]
    [InlineData("public class Main { public static void main(String[] args) { System.out.println(1); } }", "java")]
    [InlineData("const x = 1;\nfunction f() { return x; }", "javascript")]
    [InlineData("interface User { name: string; }\nconst u: User = { name: 'a' };", "typescript")]
    [InlineData("#include <iostream>\nint main() { std::cout << 1; }", "cpp")]
    [InlineData("#include <stdio.h>\nint main() { printf(\"hola\"); return 0; }", "c")]
    [InlineData("<!DOCTYPE html><html><body><p>Hola</p></body></html>", "html")]
    [InlineData("@media (max-width: 600px) { .a { color: red; } }", "css")]
    [InlineData("SELECT id, nombre FROM usuarios WHERE activo = 1", "sql")]
    [InlineData("<?php echo 'hola'; ?>", "php")]
    [InlineData("{\"nombre\": \"Ana\", \"edad\": 16}", "json")]
    [InlineData("<?xml version=\"1.0\"?><root><item>1</item></root>", "xml")]
    [InlineData("#!/bin/bash\nset -e\necho \"hola\"", "bash")]
    public void DetectsSupportedLanguages(string code, string expected)
    {
        var detection = _engine.DetectLanguageDetailed(code);
        Assert.Equal(expected, detection.LanguageId);
        Assert.True(detection.Confidence >= 0.5);
    }

    [Theory]
    [InlineData("script.py", "python")]
    [InlineData("Program.cs", "csharp")]
    [InlineData("app.ts", "typescript")]
    [InlineData("consulta.sql", "sql")]
    [InlineData("run.sh", "bash")]
    [InlineData("index.html", "html")]
    [InlineData("datos.json", "json")]
    public void DetectsLanguageFromFileExtension(string fileName, string expected)
    {
        var detection = _engine.DetectLanguageDetailed(string.Empty, fileName);
        Assert.Equal(expected, detection.LanguageId);
    }

    [Fact]
    public void ProseWithProgrammingWords_IsNotDetectedAsCode()
    {
        const string prose = "Please select the best option from the list and press enter.";
        Assert.Equal("text", _engine.DetectLanguage(prose));
        Assert.False(LanguageDetector.LooksLikeCode(prose));
    }

    [Fact]
    public void ShortCodeWithoutKeywords_IsStillCodeLike()
    {
        Assert.True(LanguageDetector.LooksLikeCode("resultado = ((a + b) * c >= d) && activo;"));
    }

    [Fact]
    public void IdentifierPronunciation_RespectsConfiguration()
    {
        const string code = "nombreUsuario = calcular_total + HTTPResponse;";
        var natural = _engine.Read(code, new CodeReadingOptions { Language = "csharp" });
        Assert.Contains("nombre usuario", natural.Narration);
        Assert.Contains("calcular total", natural.Narration);
        Assert.Contains("HTTP Response", natural.Narration);

        var verbatim = _engine.Read(code, new CodeReadingOptions
        {
            Language = "csharp",
            IdentifierStyle = IdentifierPronunciation.Verbatim
        });
        Assert.Contains("nombreUsuario", verbatim.Narration);
        Assert.Contains("calcular_total", verbatim.Narration);
    }

    [Fact]
    public void SymbolsInsideStringsAndComments_AreNotOperators()
    {
        const string code = "url = \"http://x/a+b\";\n// suma a + b\nresultado = a + b;";
        var result = _engine.Read(code, new CodeReadingOptions { Language = "csharp" });

        Assert.Contains("http://x/a+b", result.Narration);
        Assert.Contains("suma a + b", result.Narration);
        // Solo la última instrucción debe contener el operador hablado.
        Assert.Equal(1, CountOccurrences(result.Narration, "más"));
    }

    [Fact]
    public void ReadCommentsAndStrings_CanBeDisabled()
    {
        var withoutComments = _engine.Read("# secreto\nx = 1", new CodeReadingOptions
        {
            Language = "python",
            ReadComments = false
        });
        Assert.DoesNotContain("secreto", withoutComments.Narration);
        Assert.Contains("x", withoutComments.Narration);

        var withoutStrings = _engine.Read("nombre = \"Ana\"", new CodeReadingOptions
        {
            Language = "python",
            ReadStrings = false
        });
        Assert.DoesNotContain("Ana", withoutStrings.Narration);
        Assert.Contains("cadena de texto", withoutStrings.Narration);
    }

    [Fact]
    public void TechnicalMode_KeepsOriginalSymbols()
    {
        var result = _engine.Read("if (x >= 1) { y = \"a+b\"; }", new CodeReadingOptions
        {
            Language = "csharp",
            Mode = CodeReadingMode.TechnicalFallback
        });

        Assert.Contains(">=", result.Narration);
        Assert.Contains("\"a+b\"", result.Narration);
        Assert.Contains("paréntesis de apertura", result.Narration);
    }

    [Fact]
    public void SymbolExceptions_AreSpokenLiterally()
    {
        var result = _engine.Read("x = a + b;", new CodeReadingOptions
        {
            Language = "csharp",
            SymbolExceptions = new HashSet<string>(StringComparer.Ordinal) { "+" }
        });
        Assert.Contains("signo de más", result.Narration);
    }

    [Fact]
    public void VerbatimMode_KeepsSymbols()
    {
        var result = _engine.Read("x = a + b;", new CodeReadingOptions
        {
            Language = "csharp",
            SymbolMode = SymbolMode.Verbatim
        });
        Assert.Contains(" = ", result.Narration);
        Assert.Contains(" + ", result.Narration);
    }

    [Fact]
    public void HandlesNestedExpressionsAndBlocks()
    {
        var result = _engine.Read("resultado = ((a + b) * c >= d) && activo;",
            new CodeReadingOptions { Language = "csharp" });

        Assert.Contains("resultado", result.Narration);
        Assert.Contains("multiplicado por", result.Narration);
        Assert.Contains("mayor o igual que", result.Narration);
        Assert.Contains("y activo", result.Narration);
    }

    [Fact]
    public void DecrementAndPreprocessorAreNotComments()
    {
        var include = _engine.Read("#include <stdio.h>\nint main() { return 0; }",
            new CodeReadingOptions { Language = "c" });
        Assert.Contains("Importa <stdio.h>", include.Narration);
        Assert.DoesNotContain("Comentario: include", include.Narration);

        var decrement = _engine.Read("i--;", new CodeReadingOptions { Language = "csharp" });
        // 'i--;' aislado se narra como instrucción de incremento/decremento
        // ("Decrementa i en uno"), no como reserva técnica.
        Assert.Contains("Decrementa i en uno", decrement.Narration);
        Assert.Contains(decrement.Statements, s => s.Kind == "increment");
    }

    [Fact]
    public void ReadsCSharpForLoopAndTypedParameters()
    {
        var loop = _engine.Read("for (int i = 0; i < 10; i++) { Console.WriteLine(i); }",
            new CodeReadingOptions { Language = "csharp" });
        Assert.Contains("Bucle para", loop.Narration);
        Assert.Contains("int i igual a 0", loop.Narration);
        Assert.Contains("i menor que 10", loop.Narration);

        var function = _engine.Read("function f(x: number, y = 1) { return x + y; }",
            new CodeReadingOptions { Language = "typescript" });
        Assert.Contains("Función f con parámetros x y y", function.Narration);
    }

    [Fact]
    public void ReadsFunctionClassConditionAndLoop()
    {
        var code = """
                   class Calculadora:
                       def sumar(self, a, b):
                           if a > b:
                               return a
                           for i in range(10):
                               print(i)
                   """;
        var result = _engine.Read(code, new CodeReadingOptions { Language = "python" });
        Assert.Contains("Clase Calculadora", result.Narration);
        Assert.Contains("Función sumar", result.Narration);
        Assert.Contains("Si", result.Narration);
        Assert.Contains("Para cada", result.Narration);
    }

    [Fact]
    public void ReadsCommentsAsNormalText()
    {
        var result = _engine.Read("# Este es un comentario\n x = 1");
        Assert.Contains("Este es un comentario", result.Narration);
    }

    [Fact]
    public void ReadsJavaCppPhpAndXml()
    {
        var java = _engine.Read("System.out.println(\"hola\");",
            new CodeReadingOptions { Language = "java" });
        Assert.Contains("Llama a System out println con hola", java.Narration);

        var cpp = _engine.Read("#include <iostream>\nstd::cout << \"hola\";",
            new CodeReadingOptions { Language = "cpp" });
        Assert.Contains("Importa <iostream>", cpp.Narration);

        var php = _engine.Read("<?php echo 'hola'; ?>",
            new CodeReadingOptions { Language = "php" });
        Assert.Contains("Llama a echo con hola", php.Narration);

        var phpMultiline = _engine.Read("<?php\necho 'hola';\n?>",
            new CodeReadingOptions { Language = "php" });
        Assert.Contains("Bloque PHP", phpMultiline.Narration);
        Assert.Contains("Llama a echo con hola", phpMultiline.Narration);
        Assert.DoesNotContain("Código: ? >", phpMultiline.Narration);

        var xml = _engine.Read("<root>Hola</root>",
            new CodeReadingOptions { Language = "xml" });
        Assert.Contains("Apertura de etiqueta root", xml.Narration);
        Assert.Contains("contenido Hola", xml.Narration);
        Assert.Contains("Cierre de etiqueta root", xml.Narration);

        var typeScript = _engine.Read("type Usuario = { nombre: string };",
            new CodeReadingOptions { Language = "typescript" });
        Assert.Contains("Tipo Usuario", typeScript.Narration);
    }

    [Fact]
    public void ReadsBashHtmlCssJsonAndSql()
    {
        var bash = _engine.Read("#!/bin/bash\nset -e\necho \"Hola\"",
            new CodeReadingOptions { Language = "bash" });
        Assert.Contains("Intérprete", bash.Narration);
        Assert.Contains("Llama a echo", bash.Narration);
        Assert.Contains("Hola", bash.Narration);

        var html = _engine.Read("<div class=\"principal\">\n<p>Hola</p>\n</div>",
            new CodeReadingOptions { Language = "html" });
        Assert.Contains("Apertura de etiqueta div", html.Narration);
        Assert.Contains("contenido Hola", html.Narration);
        Assert.Contains("Cierre de etiqueta p", html.Narration);

        var css = _engine.Read("@media (max-width: 600px) {\n  .titulo { color: red; }\n}",
            new CodeReadingOptions { Language = "css" });
        Assert.Contains("Regla media", css.Narration);
        Assert.Contains("Selector .titulo", css.Narration);
        Assert.Contains("color", css.Narration);

        var json = _engine.Read("{\"nombre\": \"Ana\", \"edad\": 16}",
            new CodeReadingOptions { Language = "json" });
        Assert.Contains("Datos JSON", json.Narration);
        Assert.Contains("nombre", json.Narration);
        Assert.Contains("Ana", json.Narration);
        Assert.Contains("edad", json.Narration);

        var sql = _engine.Read("SELECT * FROM usuarios WHERE edad >= 18;",
            new CodeReadingOptions { Language = "sql" });
        Assert.Contains("SELECT asterisco FROM usuarios", sql.Narration);
    }

    [Fact]
    public void HandlesIncompleteCodeWithoutFailing()
    {
        var result = _engine.Read("def incompleto( ");
        // Reserva técnica: 'def' se traduce en la lectura («define») y el
        // resto del contenido se conserva sin perder nada.
        Assert.Contains("define incompleto", result.Narration);
    }

    [Fact]
    public void NeverExecutesCode()
    {
        // Si el código se ejecutara, esta llamada lanzaría una excepción.
        var result = _engine.Read("throw new Exception('boom');");
        Assert.Contains("Lanza", result.Narration);
        Assert.Contains("boom", result.Narration);
    }

    [Fact]
    public void UnknownSyntax_UsesTechnicalFallbackWithoutInventingMeaning()
    {
        var result = _engine.Read("§§§ @@@ ¤¤¤");
        Assert.All(result.Statements, s => Assert.True(s.WasFallback));
        Assert.All(result.Statements, s => Assert.StartsWith("Código:", s.Natural));
    }

    [Fact]
    public async Task LongSource_IsReadAsynchronously()
    {
        var code = string.Join("\n", Enumerable.Repeat("x = x + 1;", 2000));
        var result = await _engine.ReadAsync(code, new CodeReadingOptions { Language = "javascript" });

        Assert.Contains("igual a", result.Narration);
        Assert.Equal(2000, result.Narration.Split("igual a", StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public async Task ReadAsync_WithCancelledToken_ThrowsEvenForShortSource()
    {
        // La ruta corta es síncrona: antes ignoraba el token y bloqueaba al llamador.
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _engine.ReadAsync("x = 1;", ct: cts.Token));
    }

    [Fact]
    public void Cache_ReusesResultsAndInvalidatesOnRegistration()
    {
        var engine = new CodeReadingEngine();
        var first = engine.Read("x = 1");
        var second = engine.Read("x = 1");
        Assert.Same(first, second);

        var (hits, misses, entries) = engine.CacheStatistics;
        Assert.Equal(1, hits);
        Assert.Equal(1, misses);
        Assert.Equal(1, entries);

        engine.Read("x = 2", new CodeReadingOptions { Mode = CodeReadingMode.Explanation });
        Assert.Equal(2, engine.CacheStatistics.Entries);

        engine.RegisterAnalyzer(new StubAnalyzer());
        Assert.Equal(0, engine.CacheStatistics.Entries);
    }

    [Fact]
    public void Cache_IsBoundedToCapacity()
    {
        var engine = new CodeReadingEngine();
        for (var i = 0; i < CodeReadingEngine.CacheCapacity + 3; i++)
            engine.Read($"x = {i};");

        Assert.Equal(CodeReadingEngine.CacheCapacity, engine.CacheStatistics.Entries);
    }

    // Regresión: 'with' se clasificaba como SQL y se narraba literalmente.
    [Fact]
    public void PythonWithBlock_IsNotSql()
    {
        var result = _engine.Read("with open('x') as f:\n    pass",
            new CodeReadingOptions { Language = "python" });
        Assert.DoesNotContain(result.Statements, s => s.Kind == "sql");
    }

    [Fact]
    public void SqlWithCte_IsStillSql()
    {
        var result = _engine.Read("WITH cte AS (SELECT 1) SELECT * FROM cte;",
            new CodeReadingOptions { Language = "sql" });
        Assert.Contains(result.Statements, s => s.Kind == "sql");
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }

    private sealed class StubAnalyzer : ICodeAnalyzer
    {
        public string LanguageId => "stub";
        public bool CanAnalyze(string source) => false;
        public IReadOnlyList<CodeStatement> Analyze(string source, CodeReadingOptions options) =>
            Array.Empty<CodeStatement>();
    }
}
