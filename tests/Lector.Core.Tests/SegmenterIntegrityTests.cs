using Lector.Core.Speech;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// FASE 5: integridad de la fragmentación lingüística. Para cada texto (corto,
/// extenso, párrafos, números, símbolos, emojis, código, Unicode, multilingüe,
/// RTL, CJK, surrogados y palabras gigantes) y cada límite se comprueba que:
/// ningún fragmento vacío, el texto de cada fragmento coincide exactamente con su
/// rango del original, los rangos no se solapan y están en orden, la concatenación
/// conserva todo el contenido no blanco (sin pérdida, duplicación ni alteración),
/// no se parte una palabra que quepa en el límite, no se parte un par surrogado y
/// los metadatos de párrafo son coherentes. Nada de esto depende de tiempos.
/// </summary>
public class SegmenterIntegrityTests
{
    public static IEnumerable<object[]> Textos() => new[]
    {
        ("corto", "Hola mundo."),
        ("parrafos", "Primer párrafo con varias frases. Segunda frase aquí.\n\n" +
                     "Segundo párrafo, con coma; y cláusula.\n\n\nTercero."),
        ("numeros", "En 2026 hay 1.234,56 euros y -7 grados, 3.14 % más."),
        ("simbolos", "a + b = c; x < y > z; [1, 2] {clave} (par) & @ # ~ |"),
        ("emojis", "Hola 😀 mundo 👍🏽 familia 👨‍👩‍👧‍👦 bandera 🇪🇸 y ❤️."),
        ("codigo", "public static int Sum(int a, int b) {\n    return a + b; // suma\n}\n\n" +
                   "var x = lista.Where(i => i > 0).ToList();"),
        ("unicode", "ÁÉÍÓÚ ñ ü ç · Ωμέγα Ελληνικά · 日本語のテキスト · " +
                    "العربية والعبرية עברית · हिन्दी पाठ · ᏣᎳᎩ"),
        ("surrogados", string.Concat(Enumerable.Repeat("𝄞🎼𠜎", 40))),
        ("palabra_larga", new string('x', 300) + " fin"),
        ("palabra_larga_surrogados", string.Concat(Enumerable.Repeat("𝄞", 120)) + " fin"),
        ("espacios_anchos", string.Join(new string(' ', 30), Enumerable.Repeat("palabra", 20))),
        ("saltos", "linea1\r\nlinea2\nlinea3\r\n\r\nparrafo2\ttab"),
        ("multilingue", "The quick brown fox jumps. El veloz murciélago húngaro. " +
                        "速い茶色の狐。الثعلب البني السريع. השועל החום המהיר."),
        ("solo_signos", "!!! ??? ... ,,, ;;; :::")
    }.Select(caso => new object[] { caso.Item1, caso.Item2 });

    [Theory]
    [MemberData(nameof(Textos))]
    public void Texto_SeConservaIntegroYOrdenadoEnCualquierLimite(string nombre, string texto)
    {
        foreach (var limite in new[] { 40, 60, 120, 900 })
        {
            var segmentos = new LinguisticSegmenter().Segment(texto, limite);
            AssertIntegridad(nombre, texto, limite, segmentos);
        }
    }

    [Fact]
    public void TextoExtensoSinPalabrasGigantes_ConservaParrafosYOrden()
    {
        var parrafos = Enumerable.Range(1, 40)
            .Select(p => $"Párrafo {p}: " + string.Join(' ', Enumerable.Repeat("contenido", 25)) + ".")
            .ToArray();
        var texto = string.Join("\n\n", parrafos);

        var segmentos = new LinguisticSegmenter().Segment(texto, 80);

        AssertIntegridad("extenso", texto, 80, segmentos);
        Assert.Equal(parrafos.Length, segmentos.Max(s => s.ParagraphCount));
    }

    [Fact]
    public void TextoVacioOSoloEspacios_NoProduceFragmentos()
    {
        var segmentador = new LinguisticSegmenter();
        foreach (var texto in new[] { "", " ", "   \n\t  ", "\r\n\r\n" })
            Assert.Empty(segmentador.Segment(texto, 60));
    }

    [Fact]
    public void TextoNulo_EsUnErrorDeArgumento()
    {
        Assert.Throws<ArgumentNullException>(() => new LinguisticSegmenter().Segment(null!, 60));
    }

    [Fact]
    public void LimitePorDebajoDelMinimo_SeAcotaA40SinRomperLaIntegridad()
    {
        var texto = string.Join(' ', Enumerable.Repeat("palabra", 50));
        var segmentos = new LinguisticSegmenter().Segment(texto, 5);

        AssertIntegridad("limite_minimo", texto, 40, segmentos);
        Assert.All(segmentos, s => Assert.True(s.Length <= 40, $"Fragmento de {s.Length} > 40."));
    }

    [Fact]
    public void LimiteMaximo_NoFragmentaDeMas()
    {
        var texto = "Una sola frase corta. Y otra.";
        var segmentos = new LinguisticSegmenter().Segment(texto, int.MaxValue);

        Assert.Single(segmentos);
        Assert.Equal(texto.Trim(), segmentos[0].Text);
    }

    private static void AssertIntegridad(string nombre, string texto, int limite,
        IReadOnlyList<Lector.Core.Abstractions.TextSegment> segmentos)
    {
        var caso = $"caso='{nombre}', limite={limite}";
        Assert.True(segmentos.Count > 0, $"{caso}: un texto no blanco debe producir fragmentos.");

        for (var i = 0; i < segmentos.Count; i++)
        {
            var s = segmentos[i];
            Assert.False(string.IsNullOrWhiteSpace(s.Text), $"{caso}, fragmento {i}: vacío o solo espacios.");
            Assert.Equal(i, s.FragmentIndex);
            Assert.Equal(segmentos.Count, s.FragmentCount);
            Assert.Equal(s.Text.Length, s.Length);
            Assert.InRange(s.StartIndex, 0, texto.Length - 1);
            Assert.True(s.StartIndex + s.Length <= texto.Length,
                $"{caso}, fragmento {i}: rango [{s.StartIndex},{s.StartIndex + s.Length}) fuera del texto.");
            Assert.Equal(texto.Substring(s.StartIndex, s.Length), s.Text);
            Assert.True(s.Length <= limite, $"{caso}, fragmento {i}: {s.Length} supera el límite {limite}.");

            // Ningún fragmento empieza con la mitad de un par surrogado ni termina
            // con la mitad alta: el corte no puede dejar caracteres inválidos.
            Assert.False(char.IsLowSurrogate(s.Text[0]),
                $"{caso}, fragmento {i}: empieza con un surrogate bajo.");
            Assert.False(char.IsHighSurrogate(s.Text[^1]),
                $"{caso}, fragmento {i}: termina con un surrogate alto.");

            Assert.True(s.ParagraphCount >= 1, $"{caso}, fragmento {i}: ParagraphCount debe ser >= 1.");
            Assert.InRange(s.ParagraphIndex, 0, s.ParagraphCount - 1);
        }

        for (var i = 1; i < segmentos.Count; i++)
        {
            var anterior = segmentos[i - 1];
            var actual = segmentos[i];
            Assert.True(actual.StartIndex >= anterior.StartIndex + anterior.Length,
                $"{caso}, fragmentos {i - 1}/{i}: rangos solapados o fuera de orden.");
            Assert.True(actual.ParagraphIndex >= anterior.ParagraphIndex,
                $"{caso}, fragmentos {i - 1}/{i}: el párrafo retrocede.");

            // Solo se admite un corte contiguo (sin espacios entre medias) cuando la
            // palabra entera no cabe en el límite: nunca se parte una palabra normal.
            if (actual.StartIndex == anterior.StartIndex + anterior.Length)
            {
                var inicio = actual.StartIndex;
                var fin = inicio;
                while (inicio > 0 && !char.IsWhiteSpace(texto[inicio - 1])) inicio--;
                while (fin < texto.Length && !char.IsWhiteSpace(texto[fin])) fin++;
                Assert.True(fin - inicio > limite,
                    $"{caso}, fragmentos {i - 1}/{i}: se partió una palabra de {fin - inicio} " +
                    $"caracteres con límite {limite}.");
            }
        }

        // Todos los ordinales de párrafo declarados existen y son contiguos.
        var parrafos = segmentos.Select(s => s.ParagraphIndex).Distinct().Order().ToArray();
        Assert.Equal(Enumerable.Range(0, segmentos.Max(s => s.ParagraphCount)), parrafos);

        // Ningún carácter no blanco se pierde, duplica ni altera (y el orden se conserva
        // porque la comprobación compara la concatenación en orden).
        Assert.Equal(SinEspacios(texto), SinEspacios(string.Concat(segmentos.Select(s => s.Text))));

        // Repetible: mismo texto y límite, misma segmentación.
        var otra = new LinguisticSegmenter().Segment(texto, limite);
        Assert.Equal(segmentos.Select(s => (s.Text, s.StartIndex, s.Length, s.ParagraphIndex, s.ParagraphCount)),
            otra.Select(s => (s.Text, s.StartIndex, s.Length, s.ParagraphIndex, s.ParagraphCount)));
    }

    private static string SinEspacios(string valor) =>
        new(valor.Where(c => !char.IsWhiteSpace(c)).ToArray());
}
