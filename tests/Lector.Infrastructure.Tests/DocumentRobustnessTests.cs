using System.IO.Compression;
using System.Text;
using Lector.Infrastructure.Documents;
using Xunit;

namespace Lector.Infrastructure.Tests;

/// <summary>
/// Robustez frente a entradas malformadas (FASE 9/10): fuzz determinista con
/// semilla fija, de modo que cualquier fallo se reproduce tal cual. El contrato
/// comprobado es doble: los parsers no se cuelgan y los datos dañados solo se
/// rechazan con <see cref="InvalidDataException"/>, nunca con excepciones
/// inesperadas (índices, desbordes, XML crudo…).
/// </summary>
public class DocumentRobustnessTests
{
    private const int Seed = 20261219;

    // Vocabulario que sí toca las ramas del parser de PDF (objetos, flujos,
    // fuentes, CMaps y operadores de contenido).
    private static readonly string[] PdfVocabulary =
    {
        "obj", " endobj ", "stream", "\r\n", "endstream", "FlateDecode", "<<", ">>",
        "/Font ", "/ToUnicode ", "/F1 ", "/Type0 ", "/ObjStm ", "/N 3 ", "/First 10 ",
        "5 0 R", "[", "]", "(", ")", "<", ">", "Tj", " TJ ", "Tf", "Td", "T*", "'", "\"",
        "0 0", "-200", "beginbfchar", "endbfchar", "beginbfrange", "endbfrange",
        "begincodespacerange", "endcodespacerange", "\\", "\\n", "%comentario\n"
    };

    // Secuencias RTF válidas, límites (valores negativos, enteros enormes) y
    // estructuras incompletas.
    private static readonly string[] RtfVocabulary =
    {
        "{\\rtf1", "}", "{", "\\par", "\\u-1234?", "\\uc2", "\\'93", "\\'", "\\ansicpg932",
        "\\ansi", "\\mac", "\\pc", "\\pca", "\\bin3", "abc", "\\*", "\\fonttbl", "\\pict",
        "\r\n", "\\ud", "\\upr", "\\shptext", "\\emdash", "\\cell", "0123456789",
        "\\u2147483648", "\\bin2147483647", "\\uc-5"
    };

    [Fact]
    public void PdfCMap_FuzzedContent_NeverThrows()
    {
        var random = new Random(Seed);
        for (var i = 0; i < 400; i++)
        {
            var content = BuildJunk(random, PdfVocabulary, random.Next(0, 1500));
            PdfCMap? map = null;
            try
            {
                map = PdfCMap.Parse(content);

                if (map is not null)
                {
                    var bytes = new byte[random.Next(0, 32)];
                    random.NextBytes(bytes);
                    map.Decode(bytes);
                }
            }
            catch (Exception ex)
            {
                Fail(i, ex);
            }
        }
    }

    [Fact]
    public void PdfTextExtractor_FuzzedDocuments_NeverThrowsUnexpectedly()
    {
        var random = new Random(Seed);
        for (var i = 0; i < 150; i++)
        {
            var pdf = BuildPdfJunk(random);
            try
            {
                PdfTextExtractor.Extract(pdf, new ImportBudget());
            }
            catch (InvalidDataException)
            {
                // Rechazo previsto de datos dañados (CMap sin mapa, presupuesto…).
            }
            catch (Exception ex)
            {
                Fail(i, ex);
            }
        }
    }

    [Fact]
    public void RtfTextExtractor_FuzzedDocuments_NeverThrows()
    {
        var random = new Random(Seed);
        for (var i = 0; i < 300; i++)
        {
            var rtf = BuildJunk(random, RtfVocabulary, random.Next(0, 4000));
            try
            {
                var text = RtfTextExtractor.Extract(rtf, new ImportBudget());
                Assert.True(text.Length <= rtf.Length * 2,
                    $"la salida ({text.Length}) no puede crecer sin control sobre la entrada ({rtf.Length})");
            }
            catch (InvalidDataException)
            {
                // Agotar un presupuesto es un rechazo esperado.
            }
            catch (Exception ex)
            {
                Fail(i, ex);
            }
        }
    }

    [Theory]
    [InlineData("{\\rtf1\\bin2147483647 X}")]
    [InlineData("{\\rtf1\\u1234?\\bin2147483647 X}")]
    [InlineData("{\\rtf1\\bin2147483647\\bin2147483647 X}")]
    public void Rtf_EnormousBinarySkip_DoesNotOverflow(string rtf)
    {
        // Regresión S-01: index + N desbordaba a negativo y el bucle indexaba
        // fuera de rango. El salto se acota al final del documento.
        var text = RtfTextExtractor.Extract(rtf, new ImportBudget());

        Assert.DoesNotContain("X", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DocumentImporter_FuzzedFiles_OnlyRejectWithInvalidData()
    {
        var random = new Random(Seed);
        var extensions = new[] { ".txt", ".md", ".cs", ".pdf", ".docx", ".epub", ".rtf" };
        var directory = Path.Combine(Path.GetTempPath(), $"lector-fuzz-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            for (var i = 0; i < 140; i++)
            {
                var extension = extensions[i % extensions.Length];
                var path = Path.Combine(directory, $"caso-{i}{extension}");
                var bytes = new byte[random.Next(0, 4096)];
                random.NextBytes(bytes);
                // Inicio plausible para forzar al parser a entrar, no solo a
                // rechazar por la cabecera.
                if (extension == ".pdf" && bytes.Length >= 8)
                    Encoding.ASCII.GetBytes("%PDF-1.4").CopyTo(bytes, 0);
                if (extension is ".docx" or ".epub" && bytes.Length >= 4)
                    new byte[] { 0x50, 0x4B, 0x03, 0x04 }.CopyTo(bytes, 0);

                await File.WriteAllBytesAsync(path, bytes);
                try
                {
                    await DocumentImporter.ImportAsync(path);
                }
                catch (InvalidDataException)
                {
                    // Formato dañado: el mensaje al usuario ya es estable.
                }
                catch (Exception ex)
                {
                    Assert.Fail($"semilla {Seed}, caso {i} ({extension}): {ex}");
                }
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DocumentImporter_TinyBudget_RejectsAsBudgetExceeded()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(path, new string('a', 500));
        try
        {
            var ex = await Assert.ThrowsAsync<InvalidDataException>(
                () => DocumentImporter.ImportAsync(path, budget: new ImportBudget(32)));
            Assert.True(ImportBudget.IsExceeded(ex));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task DocumentImporter_CancelledToken_ThrowsOperationCanceled()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(path, new string('a', 2_000));
        try
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => DocumentImporter.ImportAsync(path, cts.Token));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void Fail(int iteration, Exception ex) =>
        Assert.Fail($"semilla {Seed}, iteración {iteration}: {ex}");

    private static string BuildJunk(Random random, string[] vocabulary, int length)
    {
        var sb = new StringBuilder(length + 64);
        while (sb.Length < length)
        {
            if (random.Next(4) == 0)
                sb.Append((char)random.Next(0, 0x100)); // bytes crudos Latin-1/control
            else
                sb.Append(vocabulary[random.Next(vocabulary.Length)]);
        }
        return sb.Length == length ? sb.ToString() : sb.ToString(0, Math.Min(sb.Length, length));
    }

    private static byte[] BuildPdfJunk(Random random)
    {
        var junk = BuildJunk(random, PdfVocabulary, random.Next(0, 3000));
        if (random.Next(2) != 0)
            return Encoding.Latin1.GetBytes(junk);

        // Flujo FlateDecode real con contenido aleatorio: ejercita Inflate y el
        // presupuesto, no solo el escaneo del diccionario.
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            var payload = Encoding.Latin1.GetBytes(
                BuildJunk(random, PdfVocabulary, random.Next(0, 500)));
            zlib.Write(payload);
        }
        var prefix = $"1 0 obj << /Length {output.Length} /Filter /FlateDecode >> stream\n";
        return Encoding.Latin1.GetBytes(prefix + Encoding.Latin1.GetString(output.ToArray()) +
                                       "\nendstream endobj\n" + junk);
    }
}
