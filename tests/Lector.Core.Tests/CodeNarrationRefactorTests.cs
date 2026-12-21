using Lector.Core.Abstractions;
using Lector.Core.CodeAnalysis;
using Lector.Core.Configuration;
using Lector.Shared.Enums;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// Caracterización de la narración tras la refactorización de los narradores
/// (PROMPT 4, mitad narradores). Las expectativas se fijaron ejecutándolas
/// contra el código ANTERIOR a la refactorización: describen el comportamiento
/// y la fluidez existentes, que la refactorización debe preservar palabra a
/// palabra. Ninguna expectativa se cambió para «hacer pasar» la refactorización.
/// </summary>
public class CodeNarrationRefactorTests
{
    private readonly CodeReadingEngine _engine = new();

    private CodeReadingResult Read(string code, string language = "csharp",
        SymbolMode symbolMode = SymbolMode.Interpret, ProcessingCulture culture = ProcessingCulture.Spanish) =>
        _engine.Read(code, new CodeReadingOptions
        {
            Language = language,
            SymbolMode = symbolMode,
            Culture = culture
        });

    [Fact]
    public void VariableConTipoEntero_NarracionExplicitaCompleta()
    {
        var result = Read("int total = precio * cantidad;");

        Assert.Contains("Variable total de tipo entero, con valor precio multiplicado por cantidad.", result.Narration);
        Assert.Contains(result.Statements, s => s.Kind == "variable");
    }

    [Fact]
    public void TiposNominalesEspanoles_TextoBooleanoYDecimal()
    {
        var result = Read("string nombre;\nbool activo;\ndouble precio;");

        Assert.Contains("Variable nombre de tipo texto.", result.Narration);
        Assert.Contains("Variable activo de tipo booleano.", result.Narration);
        Assert.Contains("Variable precio de tipo decimal.", result.Narration);
    }

    [Fact]
    public void FuncionConParametroPorDefecto_AnunciaNombreValorYRetorno()
    {
        var result = Read("public int Sumar(int a, int b = 5) { return a + b; }");

        Assert.Contains("Función Sumar con parámetros a y b con valor por defecto 5, que devuelve entero.", result.Narration);
        Assert.Contains("Devuelve el valor de a más b.", result.Narration);
    }

    [Fact]
    public void OperadoresAritmeticos_SeNarranEnOrdenSemanticoSinPartirPalabras()
    {
        var result = Read("x = a + b * c - d / e % f;");

        Assert.Contains("x igual a a más b multiplicado por c menos d dividido entre e módulo f.", result.Narration);
    }

    [Fact]
    public void OperadoresRelacionalesYLogicos_EnCondicion()
    {
        var result = Read("if (a >= 1 && b != 2 || !activo) { }");

        Assert.Contains("Si a mayor o igual que 1 y b distinto de 2 o no activo, entonces.", result.Narration);
    }

    [Fact]
    public void AsignacionCompuesta_DesplazamientoYLogicaSegunVocabularioUnico()
    {
        var shifted = Read("x <<= 2;");
        Assert.Contains("x desplazado a la izquierda y asignado en 2.", shifted.Narration);

        var added = Read("total += precio;");
        Assert.Contains("total incrementado en precio.", added.Narration);
    }

    [Fact]
    public void Incremento_NaturalFrenteAModoLiteral()
    {
        var natural = Read("contador++;");
        Assert.Contains("Incrementa contador en uno.", natural.Narration);

        var literal = Read("contador++;", symbolMode: SymbolMode.Literal);
        Assert.Contains("signo de más doble", literal.Narration);
        Assert.DoesNotContain("Incrementa contador", literal.Narration);
    }

    [Fact]
    public void ExpresionAnidada_LlamadaIndiceYAccesoAMiembros()
    {
        var result = Read("resultado = cliente.Obtener(nombre).Elementos[0] + Calcular(1, 2);");

        // Los delimitadores estructurales no se leen; la coma separa argumentos.
        Assert.Contains("cliente Obtener nombre Elementos 0 más Calcular 1, 2", result.Narration);
        Assert.DoesNotContain("menor que", result.Narration);
    }

    [Fact]
    public void Ternario_SeNarraCondicionYAlternativaSinPerderNingunaRama()
    {
        var result = Read("x = activo ? 1 : 2;");

        Assert.Contains("x igual a activo si es cierto, 1 si no, 2.", result.Narration);
    }

    [Fact]
    public void Unarios_MenosYNoSePronuncianComoOperador()
    {
        var minus = Read("x = -precio;");
        Assert.Contains("x igual a menos precio.", minus.Narration);

        var not = Read("visible = !oculto;");
        Assert.Contains("visible igual a no oculto.", not.Narration);
    }

    [Fact]
    public void Comentarios_PropiosYEnColaRespetanElOrdenDeLectura()
    {
        var result = Read("// suma total\nint x = 1; // valor inicial");

        Assert.Contains("Comentario: suma total.", result.Narration);
        Assert.Contains("Comentario: valor inicial.", result.Narration);

        var commentIndex = result.Narration.IndexOf("Comentario: suma total", StringComparison.Ordinal);
        var variableIndex = result.Narration.IndexOf("Variable x", StringComparison.Ordinal);
        var tailIndex = result.Narration.IndexOf("Comentario: valor inicial", StringComparison.Ordinal);
        Assert.True(commentIndex >= 0 && variableIndex > commentIndex && tailIndex > variableIndex,
            result.Narration);
    }

    [Fact]
    public void CadenasInterpoladasYNumerosDecimales_SinLlavesNiBarraN()
    {
        var interpolated = Read("var saludo = $\"Hola {nombre}, tienes {edad + 1} años\";");
        Assert.Contains("Hola nombre, tienes edad más 1 años", interpolated.Narration);
        Assert.DoesNotContain("{", interpolated.Narration);

        var number = Read("double precio = 12.5;");
        Assert.Contains("12.5", number.Narration);
    }

    [Fact]
    public void BucleFor_ConservaLasTresExpresionesEnSuOrden()
    {
        var result = Read("for (i = 0; i < 10; i++) { }");

        Assert.Contains(
            "Bucle para: comienza con i igual a 0; continúa mientras i menor que 10; en cada iteración i incrementado en uno.",
            result.Narration);
    }

    [Fact]
    public void GenericoEnConstructor_NoSeLeeComoComparacion()
    {
        var result = Read("var lista = new List<int> { 1 };");

        Assert.Contains("nuevo List", result.Narration);
        Assert.DoesNotContain("menor que", result.Narration);
    }

    [Fact]
    public void TernarioAnidadoYGenericoAnidado_MantienenLaNarracion()
    {
        var nestedTernary = Read("x = a ? b ? 1 : 2 : 3;");
        Assert.Contains("x igual a a si es cierto", nestedTernary.Narration);

        var nestedGeneric = Read("var x = Obtener<int>(5);");
        Assert.Contains("Obtener", nestedGeneric.Narration);
        Assert.DoesNotContain("menor que", nestedGeneric.Narration);

        // '<' de comparación real sigue narrándose como comparación.
        var comparison = Read("if (a < b) { }");
        Assert.Contains("menor que", comparison.Narration);
    }

    [Fact]
    public void EntradaAdversariaConMuchosSimbolosSinPareja_NoEsCuadratica()
    {
        // Regresión: los pre-escaneos de '?' y '<' recorrían el resto de la
        // expresión por cada símbolo; 100 000 '?' sin ':' eran ~5·10^9 pasos.
        var adversarial = new string('?', 100_000);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var narration = ExpressionNarrator.Narrate(adversarial, ProcessingCulture.Spanish);
        stopwatch.Stop();

        Assert.NotNull(narration);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10),
            $"La narración adversarial tardó {stopwatch.Elapsed}.");
    }

    [Theory]
    [InlineData(SymbolMode.Literal)]
    [InlineData(SymbolMode.Verbatim)]
    public void ModoSimbolosLiteralYVerbatim_SonCoherentesEnAsignacion(SymbolMode mode)
    {
        var result = Read("total = precio + cantidad;", symbolMode: mode);

        if (mode == SymbolMode.Literal)
        {
            Assert.Contains("signo de más", result.Narration);
            Assert.DoesNotContain("precio más cantidad", result.Narration);
        }
        else
        {
            Assert.Contains("precio + cantidad", result.Narration);
        }
    }

    [Fact]
    public void RetornoSinValor_ExplicacionExplicitaYThrow()
    {
        var bare = Read("public void Cerrar() { return; }");
        Assert.Contains(bare.Statements, s => s.Kind == "return" && s.Natural == "Devuelve."
            && s.Explanation == "La función termina sin devolver un valor.");

        var thrown = Read("throw new InvalidOperationException();");
        Assert.Contains("Lanza nuevo Invalid operation exception.", thrown.Narration);
    }

    [Fact]
    public void Ingles_VariableBasicaConVocabularioIngles()
    {
        var result = Read("int total = a + b;", culture: ProcessingCulture.English);

        Assert.Contains("Variable total of type int, with value a plus b.", result.Narration);
    }

    [Fact]
    public void VocabularioUnicoDeOperadores_InterpretadoYLiteral()
    {
        Assert.Equal("más", ExpressionNarrator.OperatorWord("+", ProcessingCulture.Spanish));
        Assert.Equal("and", ExpressionNarrator.OperatorWord("&&", ProcessingCulture.English));
        Assert.Equal("elevado a la potencia de", ExpressionNarrator.OperatorWord("**", ProcessingCulture.Spanish));
        Assert.Equal("o, si no hay valor,", ExpressionNarrator.OperatorWord("??", ProcessingCulture.Spanish));
        Assert.Equal("mayor o igual que", ExpressionNarrator.OperatorWord(">=", ProcessingCulture.Spanish));

        Assert.Equal("signo de más doble", ExpressionNarrator.LiteralOperatorWord("++", ProcessingCulture.Spanish));
        Assert.Contains("más", ExpressionNarrator.LiteralOperatorWord("+", ProcessingCulture.Spanish));

        // API pública histórica sobre texto plano.
        Assert.Equal("a más b", ExpressionNarrator.Narrate("a + b", ProcessingCulture.Spanish));
        Assert.Equal("activo y edad mayor o igual que 18",
            ExpressionNarrator.Narrate("activo && edad >= 18", ProcessingCulture.Spanish));
    }
}
