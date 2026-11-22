using Lector.Core.CodeAnalysis;
using Lector.Core.Configuration;
using Lector.Shared.Enums;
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
    public void HandlesIncompleteCodeWithoutFailing()
    {
        var result = _engine.Read("def incompleto( ");
        Assert.False(string.IsNullOrWhiteSpace(result.Narration));
    }

    [Fact]
    public void NeverExecutesCode()
    {
        // Si el código se ejecutara, esta llamada lanzaría una excepción.
        var result = _engine.Read("throw new Exception('boom');");
        Assert.False(string.IsNullOrWhiteSpace(result.Narration));
    }
}
