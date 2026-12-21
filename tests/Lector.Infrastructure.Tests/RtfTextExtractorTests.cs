using Lector.Infrastructure.Documents;
using Xunit;

namespace Lector.Infrastructure.Tests;

/// <summary>
/// Extracción RTF a través del importador público: texto exacto esperado,
/// páginas de códigos declaradas (<c>\ansicpg</c>, <c>\ansi</c>, <c>\mac</c>,
/// <c>\pc</c>, <c>\pca</c>), multibyte, destinos ignorados, tablas y documentos
/// dañados que deben degradar sin lanzar ni perder el texto legible.
/// </summary>
public class RtfTextExtractorTests
{
    private static async Task<string> ImportRtfAsync(string rtf)
    {
        var path = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.rtf");
        await File.WriteAllTextAsync(path, rtf);
        try
        {
            return (await DocumentImporter.ImportAsync(path)).Content;
        }
        finally { File.Delete(path); }
    }

    private static async Task<string> ImportRtfBytesAsync(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.rtf");
        await File.WriteAllBytesAsync(path, bytes);
        try
        {
            return (await DocumentImporter.ImportAsync(path)).Content;
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task SpanishHexEscapesDecodeUnderDeclaredCp1252()
    {
        var content = await ImportRtfAsync(
            @"{\rtf1\ansi\ansicpg1252 Caf\'e9 ma\'f1ana, \'e1rbol, ping\'fcino}");
        Assert.Equal("Café mañana, árbol, pingüino", content);
    }

    [Fact]
    public async Task Cp1252HighBytesAreNotControlCharacters()
    {
        // Regresión directa: (char)0x93 sería U+0093 (control), no una comilla.
        var content = await ImportRtfAsync(
            @"{\rtf1\ansi\ansicpg1252 \'93Hola\'94 \'85 fin \'80}");
        Assert.Equal("“Hola” … fin €", content);
        Assert.DoesNotContain('\u0093', content);
        Assert.DoesNotContain('\u0085', content);
    }

    [Fact]
    public async Task AnsiWithoutCodePageDefaultsToCp1252()
    {
        var content = await ImportRtfAsync(@"{\rtf1\ansi \'93x\'94}");
        Assert.Equal("“x”", content);
    }

    [Fact]
    public async Task Cp1250ByteDecodesDifferentlyThanCp1252()
    {
        // 0x8C es Ś en Windows-1250 y Œ en Windows-1252: la página manda.
        var content = await ImportRtfAsync(
            @"{\rtf1\ansi\ansicpg1250 \'8c}{\rtf1\ansi\ansicpg1252 \'8c}");
        // El segundo grupo raíz es texto del mismo documento lógico solo si se
        // lee como un único flujo; el extractor es léxico y no exige un único
        // grupo raíz, así que ambos bytes se decodifican con su página.
        Assert.Equal("ŚŒ", content);
    }

    [Fact]
    public async Task CodePageChangeInsideGroupIsRestoredAtCloseBrace()
    {
        var content = await ImportRtfAsync(
            @"{\rtf1\ansi \'8c {\ansicpg1250 \'8c} \'8c}");
        Assert.Equal("Œ Ś Œ", content);
    }

    [Fact]
    public async Task MacPageDecodesMacRoman()
    {
        // 0x86 es Ü en MacRoman (en cp1252 sería una daga †).
        var content = await ImportRtfAsync(@"{\rtf1\mac \'86mlaut}");
        Assert.Equal("Ümlaut", content);
    }

    [Fact]
    public async Task PcPageDecodesCp437()
    {
        // 0x82/0x81 son é/ü en CP437 (controles C1 si se castean a char).
        var content = await ImportRtfAsync(@"{\rtf1\pc caf\'82 \'81}");
        Assert.Equal("café ü", content);
    }

    [Fact]
    public async Task PcaPageDecodesCp850()
    {
        var content = await ImportRtfAsync(@"{\rtf1\pca m\'a0s caf\'82}");
        Assert.Equal("más café", content);
    }

    [Fact]
    public async Task DbcsCodePageDecodesByteSequencesTogether()
    {
        // \'82\'a0 solo tiene sentido como unidad en Shift-JIS (あ).
        var content = await ImportRtfAsync(@"{\rtf1\ansi\ansicpg932 \'82\'a0\'82\'b1}");
        Assert.Equal("あこ", content);
    }

    [Fact]
    public async Task UnknownCodePageFallsBackWithoutThrowing()
    {
        // \'80 discrimina la página de reserva: en Latin-1 es el control
        // U+0080, no el € de cp1252 (si el fallback fuera cp1252 esto falla).
        var content = await ImportRtfAsync(
            @"{\rtf1\ansi\ansicpg999999 caf\'e9\'80}");
        Assert.Equal("café\u0080", content);
    }

    [Fact]
    public async Task UnicodeEscapeWithUcFallbackKeepsOnlyUnicodeChar()
    {
        var content = await ImportRtfAsync(
            @"{\rtf1\ansi\uc1 caf\u233\'e9 y t\u237? fin}");
        Assert.Equal("café y tí fin", content);
    }

    [Fact]
    public async Task DestinationsAndFormattingGroupsDoNotLeakIntoText()
    {
        var content = await ImportRtfAsync(
            @"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0 Arial;}}{\colortbl;\red0\green0\blue0;}{\*\generator Editor 1.0}Hola {\b negrita} fin}");
        Assert.Equal("Hola negrita fin", content);
    }

    [Fact]
    public async Task PictAndIgnorableStarGroupsAreSkipped()
    {
        var content = await ImportRtfAsync(
            @"{\rtf1\ansi antes{\pict\pngblip 89504E47}{\*\bkmkstart id}visible{\*\bkmkend id}despu\'e9s}");
        Assert.Equal("antesvisibledespués", content);
    }

    [Fact]
    public async Task FieldInstructionsAreSkippedButResultIsKept()
    {
        var content = await ImportRtfAsync(
            @"{\rtf1\ansi {\field{\*\fldinst HYPERLINK ""http://ejemplo""}{\fldrslt enlace}}}");
        Assert.Equal("enlace", content);
    }

    [Fact]
    public async Task HeadersAndFootersAreNotBodyText()
    {
        var content = await ImportRtfAsync(
            @"{\rtf1\ansi {\header P\'e1gina 1}cuerpo{\footer pie}{\headerl lateral} final}");
        Assert.Equal("cuerpo final", content);
    }

    [Fact]
    public async Task TableCellsAndRowsBecomeTabAndNewline()
    {
        var content = await ImportRtfAsync(
            @"{\rtf1\ansi uno\cell dos\cell\row tres\cell cuatro\row}");
        Assert.Equal("uno\tdos\ntres\tcuatro", content);
    }

    [Fact]
    public async Task ParagraphLineAndTabControlsBecomeWhitespace()
    {
        var content = await ImportRtfAsync(
            @"{\rtf1\ansi uno\par dos\line tres\tab cuatro}");
        Assert.Equal("uno\ndos\ntres\tcuatro", content);
    }

    [Fact]
    public async Task EscapedBracesAndBackslashAreLiteralText()
    {
        var content = await ImportRtfAsync(@"{\rtf1\ansi \{literal\} \\ fin}");
        Assert.Equal("{literal} \\ fin", content);
    }

    [Fact]
    public async Task NonBreakingSpaceAndHyphenSymbols()
    {
        var content = await ImportRtfAsync(@"{\rtf1\ansi a\~b c\_d e\-f}");
        Assert.Equal("a b c-d ef", content);
    }

    [Fact]
    public async Task UnknownControlWordsAreToleratedAndSkipped()
    {
        var content = await ImportRtfAsync(@"{\rtf1\ansi Hola \foo123 mundo \bar sin valor}");
        Assert.Equal("Hola mundo sin valor", content);
    }

    [Fact]
    public async Task UnbalancedBracesAreTolerated()
    {
        Assert.Equal("Hola anidado", await ImportRtfAsync(@"{\rtf1\ansi Hola {anidado"));
        Assert.Equal("Hola", await ImportRtfAsync(@"}{\rtf1\ansi Hola}}"));
    }

    [Fact]
    public async Task DamagedHexEscapesDoNotInventCharacters()
    {
        Assert.Equal("cafzz fin", await ImportRtfAsync(@"{\rtf1\ansi caf\'zz fin}"));
        Assert.Equal("hola", await ImportRtfAsync(@"{\rtf1\ansi hola\'"));
        Assert.Equal("holae", await ImportRtfAsync(@"{\rtf1\ansi hola\'e"));
    }

    [Fact]
    public async Task RtfWithoutTextIsRejectedExplicitly()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.rtf");
        await File.WriteAllTextAsync(path, @"{\rtf1\ansi\fonttbl}");
        try
        {
            await Assert.ThrowsAsync<InvalidDataException>(
                () => DocumentImporter.ImportAsync(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task RawSingleByteFileDecodesThroughDeclaredPage()
    {
        // Bytes 0x93/0x94 sueltos (no UTF-8 válido): la ruta Latin-1 los conserva
        // y la página declarada (1252) los convierte en comillas tipográficas.
        // Si se dejaran pasar como U+0093/U+0094 de Latin-1, este test falla.
        var bytes = new List<byte>();
        bytes.AddRange(System.Text.Encoding.ASCII.GetBytes(@"{\rtf1\ansi\ansicpg1252 "));
        bytes.Add(0x93);
        bytes.AddRange(System.Text.Encoding.ASCII.GetBytes("Hola"));
        bytes.Add(0x94);
        bytes.AddRange(System.Text.Encoding.ASCII.GetBytes("}"));

        var content = await ImportRtfBytesAsync(bytes.ToArray());
        Assert.Equal("“Hola”", content);
    }

    [Fact]
    public async Task LargeRtfExtractsCompletely()
    {
        var builder = new System.Text.StringBuilder(@"{\rtf1\ansi\ansicpg1252 ");
        for (var i = 0; i < 20_000; i++)
            builder.Append(@"palabra\'e1 ");
        builder.Append('}');

        var content = await ImportRtfAsync(builder.ToString());
        Assert.Equal(20_000 * "palabraá ".Length, content.TrimEnd().Length + 1);
        Assert.StartsWith("palabraá palabraá", content);
        Assert.EndsWith("palabraá", content.TrimEnd());
    }

    [Fact]
    public async Task SkipFallbackTreatsControlWordAsOneCharacter()
    {
        // La reserva es el control word \bullet completo: no debe quedar «ullet».
        var content = await ImportRtfAsync(@"{\rtf1\ansi caf\u233\bullet  fin}");
        Assert.Equal("café fin", content);
    }

    [Fact]
    public async Task SkipFallbackIgnoresRawCrlfWithoutCountingIt()
    {
        var content = await ImportRtfAsync(
            @"{\rtf1\ansi caf\u233" + "\r\n" + @"? fin}");
        Assert.Equal("café fin", content);
    }

    [Fact]
    public async Task BackslashCrlfIsParagraphBreak()
    {
        var content = await ImportRtfAsync(
            @"{\rtf1\ansi uno\" + "\r\n" + @"dos}");
        Assert.Equal("uno\ndos", content);
    }

    [Fact]
    public async Task BinDataIsSkippedWithoutInterpretingBraces()
    {
        // Los datos binarios contienen '{' '}' literales que no deben tocar la
        // pila de grupos ni llegar al texto.
        var content = await ImportRtfAsync(@"{\rtf1\ansi a\bin3 {}xb}");
        Assert.Equal("ab", content);
    }

    [Fact]
    public async Task ShapeTextDestinationIsReadableText()
    {
        var content = await ImportRtfAsync(@"{\rtf1\ansi {\*\shptext texto visible}}");
        Assert.Equal("texto visible", content);
    }

    [Fact]
    public async Task UprGroupReadsUnicodeVersionNotAnsiFallback()
    {
        var content = await ImportRtfAsync(@"{\rtf1\ansi {\upr{?}{\*\ud{\u233?}}}}");
        Assert.Equal("é", content);
    }

    [Fact]
    public async Task NestedCellAndSectionBreaksBecomeSeparators()
    {
        var content = await ImportRtfAsync(@"{\rtf1\ansi uno\nestcell dos\sect tres}");
        Assert.Equal("uno\tdos\ntres", content);
    }

    [Fact]
    public async Task FileAndRevisionTablesAreSkipped()
    {
        var content = await ImportRtfAsync(
            @"{\rtf1\ansi {\filetbl F}cuerpo{\revtbl R} fin}");
        Assert.Equal("cuerpo fin", content);
    }

    [Fact]
    public async Task Utf8LiteralTextIsNotReinterpretedAsCodePageBytes()
    {
        // El archivo se escribe en UTF-8 (literal é): aunque el documento
        // declare cp932, el carácter ya decodificado se conserva.
        var content = await ImportRtfAsync(@"{\rtf1\ansi\ansicpg932 café}");
        Assert.Equal("café", content);
    }

    [Fact]
    public async Task UnicodeEscapeWithUcZeroKeepsFollowingText()
    {
        var content = await ImportRtfAsync(@"{\rtf1\ansi\uc0 caf\u233x}");
        Assert.Equal("caféx", content);
    }

    [Fact]
    public async Task LoneSurrogateIsReplacedNotEmittedRaw()
    {
        var content = await ImportRtfAsync(@"{\rtf1\ansi a\u55296?b}");
        Assert.Equal("a\uFFFDb", content);
    }

    [Fact]
    public async Task OverflowingUnicodeEscapeStillSkipsFallback()
    {
        var content = await ImportRtfAsync(@"{\rtf1\ansi caf\u9999999999? fin}");
        Assert.Equal("caf fin", content);
    }

    [Fact]
    public async Task DeeplyNestedGroupsDoNotExhaustMemory()
    {
        var rtf = @"{\rtf1\ansi " + new string('{', 5000) + "centro" +
                  new string('}', 5000) + "}";
        var content = await ImportRtfAsync(rtf);
        Assert.Equal("centro", content);
    }

    [Fact]
    public async Task OverflowingGroupsRestoreTheirStateWhenClosed()
    {
        // Los grupos más allá del tope no se apilaban: un destino ignorado
        // (\*\fonttbl) abierto en desbordamiento dejaba emit=false para el resto
        // del documento y se perdía el texto posterior.
        var rtf = @"{\rtf1\ansi " + new string('{', 600) + @"{\*\fonttbl oculto}visible" +
                  new string('}', 600) + "}";
        var content = await ImportRtfAsync(rtf);
        Assert.Contains("visible", content);
        Assert.DoesNotContain("oculto", content);
    }

    [Fact]
    public async Task ThousandsOfLeadingParagraphsNormalizeFastAndExact()
    {
        var builder = new System.Text.StringBuilder(@"{\rtf1\ansi");
        for (var i = 0; i < 50_000; i++)
            builder.Append(@"\par");
        // Ojo: «\parfin» sería UNA palabra de control («parfin»); hace falta
        // el espacio delimitador tras el último \par, como emite un Word real.
        builder.Append(" fin}");
        var content = await ImportRtfAsync(builder.ToString());
        Assert.Equal("fin", content);
    }
}
