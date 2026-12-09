using Lector.Core.CodeAnalysis;
using Lector.Core.Configuration;
using Lector.Core.SymbolProcessing;
using Lector.Shared.Enums;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>Pruebas de cobertura de los caracteres y construcciones exigidos en el documento maestro.</summary>
public class RequirementsCoverageTests
{
    private readonly SymbolProcessor _symbols = new();
    private readonly CodeReadingEngine _code = new();

    public static IEnumerable<object[]> LiteralSymbols => new[]
    {
        ('(', "paréntesis de apertura"), (')', "paréntesis de cierre"),
        ('[', "corchete de apertura"), (']', "corchete de cierre"),
        ('{', "llave de apertura"), ('}', "llave de cierre"),
        ('"', "comilla doble"), ('\'', "comilla simple"),
        ('/', "barra"), ('\\', "barra inversa"), ('-', "guion"),
        ('+', "signo de más"), ('*', "asterisco"), ('=', "igual"),
        ('<', "menor que"), ('>', "mayor que"), ('|', "barra vertical"),
        ('@', "arroba"), ('#', "almohadilla"), ('~', "tilde"),
        ('√', "raíz cuadrada"), ('π', "pi"), ('÷', "signo de división"),
        ('×', "signo de multiplicación"), ('±', "más o menos"),
        ('≈', "aproximadamente igual"), ('≠', "distinto de"),
        ('≤', "menor o igual que"), ('≥', "mayor o igual que"),
        ('∞', "infinito"), ('∑', "sumatorio"), ('→', "flecha hacia la derecha"),
        ('←', "flecha hacia la izquierda"), ('–', "guion corto"),
        ('—', "guion largo"), ('…', "puntos suspensivos"),
        ('¿', "signo de interrogación de apertura"),
        ('¡', "signo de exclamación de apertura"),
        ('©', "derechos de autor"), ('®', "marca registrada"),
        ('™', "marca comercial"), ('°', "grado"), ('§', "sección"),
        ('∆', "delta"), ('£', "signo de libra"), ('¥', "signo de yen"),
        ('$', "signo de dólar"), ('¢', "centavo"), ('^', "circunflejo"),
        ('%', "por ciento"), ('`', "acento grave"), ('•', "viñeta"),
        ('✓', "marca de verificación"), ('&', "et")
    }.Select(t => new object[] { t.Item1, t.Item2 });

    [Theory]
    [MemberData(nameof(LiteralSymbols))]
    public void LiteralMode_PronouncesEveryDefinedSymbol(char symbol, string expected)
    {
        var result = _symbols.Process($"a {symbol} b",
            new SymbolProcessingOptions { Mode = SymbolMode.Literal });

        Assert.Contains(expected.ToLowerInvariant(), result.ToLowerInvariant());
    }

    [Theory]
    [InlineData('(', ')')]
    [InlineData('[', ']')]
    [InlineData('{', '}')]
    public void OmitMode_DoesNotJoinWordsAroundPairs(char open, char close)
    {
        var result = _symbols.Process($"uno{open} dos {close}tres",
            new SymbolProcessingOptions { Mode = SymbolMode.Omit });
        Assert.Contains("uno dos tres", result);
        Assert.DoesNotContain("unodos", result);
    }

    [Fact]
    public void PausePunctuation_SurvivesEveryMode()
    {
        foreach (var mode in Enum.GetValues<SymbolMode>())
        {
            var result = _symbols.Process("Hola, mundo.",
                new SymbolProcessingOptions { Mode = mode });
            Assert.Contains(",", result);
            Assert.Contains(".", result);
        }
    }

    [Fact]
    public void ProgrammingOperators_AreNotDestroyedWhenOmitting()
    {
        var result = _symbols.Process("total=a*b-3/c",
            new SymbolProcessingOptions { Mode = SymbolMode.Omit });
        Assert.Contains("multiplicado por", result);
        Assert.Contains("barra", result.ToLowerInvariant());
        // '-3' es un número negativo protegido: no debe convertirse en "menos tres"
        // al omitir símbolos, pero tampoco puede perderse el signo.
        Assert.Contains("-3", result);
    }

    [Fact]
    public void QuotedString_IsPreservedVerbatim()
    {
        const string text = "Imprime \"hola mundo\" ahora";
        var result = _symbols.Process(text, new SymbolProcessingOptions { Mode = SymbolMode.Omit });
        Assert.Contains("\"hola mundo\"", result);
    }

    [Fact]
    public void NegativeDecimalAndIdentifier_SurviveOmitMode()
    {
        var result = _symbols.Process("delta=-3.14 y item_2",
            new SymbolProcessingOptions { Mode = SymbolMode.Omit });
        Assert.Contains("-3.14", result);
        Assert.Contains("item_2", result);
    }

    [Fact]
    public void ReadsMultilineStatementWithoutLosingArguments()
    {
        const string code = "resultado = funcion(\n    a,\n    b\n)";
        var result = _code.Read(code, new CodeReadingOptions { Language = "python" });

        Assert.Contains("resultado", result.Narration);
        // La coma separa argumentos y se conserva como pausa («a, b»).
        Assert.Contains("funcion a, b", result.Narration);
    }

    [Theory]
    [InlineData("const total = 5;", "total")]
    [InlineData("x: int = 3;", "x")]
    [InlineData("int total = 5;", "total")]
    [InlineData("var nombre = \"Ana\";", "nombre")]
    [InlineData("public int total = 5;", "total")]
    [InlineData("private readonly string nombre = \"Ana\";", "nombre")]
    [InlineData("List<int> datos = new();", "datos")]
    [InlineData("int[] valores = new int[3];", "valores")]
    public void DetectsVariableDeclarations(string code, string name)
    {
        var result = _code.Read(code, new CodeReadingOptions { Language = "csharp" });
        Assert.Contains("Variable " + name, result.Narration);
    }

    [Theory]
    [InlineData("i === 0", "estrictamente igual a")]
    [InlineData("a ** b", "elevado a la potencia de")]
    [InlineData("a ?? b", "o, si no hay valor")]
    [InlineData("x?.valor", "acceso seguro a")]
    public void NarratesCompoundOperators(string expression, string expected)
    {
        var result = _code.Read(expression);
        Assert.Contains(expected.ToLowerInvariant(), result.Narration.ToLowerInvariant());
    }

    [Fact]
    public void NestedBlocks_AreReportedInExplanationMode()
    {
        const string code = "if a:\n    if b:\n        return c";
        var result = _code.Read(code, new CodeReadingOptions
        {
            Language = "python",
            Mode = CodeReadingMode.Explanation
        });

        Assert.Contains(result.Notes, n => n.Code == "CODE_NESTED");
        Assert.Contains("Bloque anidado", result.Narration);
    }

    [Fact]
    public void UnknownSyntax_UsesTechnicalFallbackWithoutInventingMeaning()
    {
        var result = _code.Read("§§§ @@@ ¤¤¤");
        Assert.True(result.Statements.All(s => s.WasFallback));
        Assert.All(result.Statements, s => Assert.StartsWith("Código:", s.Natural));
    }
}
