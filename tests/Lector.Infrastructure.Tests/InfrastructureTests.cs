using System.IO.Compression;
using System.Text;
using Lector.Core.Abstractions;
using Lector.Core.Audio;
using Lector.Infrastructure.Documents;
using Lector.Infrastructure.Storage;
using Lector.Infrastructure.Voice;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Infrastructure.Tests;

public class InfrastructureTests
{
    [Fact]
    public void Settings_RoundTrip()
    {
        using var store = new LocalStore(Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db"));
        store.SetSetting("Velocidad", 1.5);
        Assert.Equal(1.5, store.GetSetting<double>("Velocidad"));
    }

    [Fact]
    public void Settings_WorkWithSemicolonInDatabasePath()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}-a;b.db");
        try
        {
            using var store = new LocalStore(path);
            store.SetSetting("Velocidad", 1.5);
            Assert.Equal(1.5, store.GetSetting<double>("Velocidad"));
        }
        finally
        {
            // Microsoft.Data.Sqlite mantiene la conexión en su grupo: hay que
            // liberarlo antes de borrar el archivo temporal.
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Dispose_ReleasesPooledConnections()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db");
        try
        {
            using (var store = new LocalStore(path))
                store.SetSetting("clave", 1);

            // Sin ClearAllPools manual: Dispose debe liberar el grupo de esta BD.
            File.Delete(path);
            Assert.False(File.Exists(path));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void SetSettings_IsAtomicWhenOneWriteFails()
    {
        using var store = new LocalStore(TempFile(".db"));

        // La segunda clave no se puede serializar: la transacción debe deshacer
        // también la primera fila, que ya se había insertado.
        Assert.ThrowsAny<Exception>(() =>
            store.SetSettings(("valida", 1), ("rota", new CyclicSetting())));

        Assert.Null(store.GetSetting<int?>("valida"));
    }

    [Fact]
    public void DeleteSettings_RemovesAllKeysInOneTransaction()
    {
        using var store = new LocalStore(TempFile(".db"));
        store.SetSettings(("a", 1), ("b", 2), ("c", 3));

        store.DeleteSettings("a", "b");

        Assert.Null(store.GetSetting<int?>("a"));
        Assert.Null(store.GetSetting<int?>("b"));
        Assert.Equal(3, store.GetSetting<int>("c"));
    }

    [Fact]
    public async Task Store_SupportsConcurrentReadsAndWrites()
    {
        using var store = new LocalStore(TempFile(".db"));

        var writers = Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
        {
            for (var i = 0; i < 10; i++)
            {
                store.SetSetting($"clave-{worker}", i);
                Assert.Equal(i, store.GetSetting<int>($"clave-{worker}"));
            }
        }));

        await Task.WhenAll(writers);

        for (var worker = 0; worker < 8; worker++)
            Assert.Equal(9, store.GetSetting<int>($"clave-{worker}"));
    }

    [Fact]
    public void ImportBudget_AppendLine_ChargesExactlyTheAppendedCharacters()
    {
        var budget = new ImportBudget(100);
        var target = new BudgetStringBuilder(budget);

        target.AppendLine("abc");

        // Salto fijo: el coste no depende de la plataforma donde corra la prueba.
        Assert.Equal("abc\n", target.ToString());
        Assert.Equal(100 - 4, budget.RemainingChars);
    }

    [Fact]
    public void ImportBudget_AppendLine_ExactBudgetIsNotExceeded()
    {
        const string value = "abc";
        var budget = new ImportBudget(value.Length + 1);
        var target = new BudgetStringBuilder(budget);

        target.AppendLine(value);

        Assert.Equal(0, budget.RemainingChars);
    }

    [Fact]
    public async Task DocumentImporter_RejectsEmptyDocuments()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, "   ");
        try
        {
            // Antes solo RTF y PDF rechazaban el vacío: el editor se sobrescribía con "".
            await Assert.ThrowsAsync<InvalidDataException>(() => DocumentImporter.ImportAsync(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Profiles_AreSavedAndListed()
    {
        using var store = new LocalStore(Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db"));
        store.SaveProfile(new VoiceProfile("v1", "Principal", "es-ES", "local", 1.0, 0.8, 1.0));
        var profile = Assert.Single(store.GetProfiles());
        Assert.Equal("Principal", profile.Name);
    }

    [Fact]
    public async Task DocumentImporter_ImportsPlainText()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, "Hola mundo");
        try
        {
            var document = await DocumentImporter.ImportAsync(path);
            Assert.Equal("Hola mundo", document.Content);
            Assert.False(document.IsCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task DocumentImporter_DetectsCode()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.py");
        File.WriteAllText(path, "x = 1");
        try
        {
            Assert.True((await DocumentImporter.ImportAsync(path)).IsCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task DocumentImporter_DetectsBashCode()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.sh");
        File.WriteAllText(path, "#!/bin/bash\necho \"hola\"");
        try
        {
            var document = await DocumentImporter.ImportAsync(path);
            Assert.True(document.IsCode);
            Assert.Contains("echo", document.Content);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task VoiceManager_RejectsRemoteVoicesAsDefault()
    {
        using var store = new LocalStore(Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db"));
        var manager = new VoiceManager(store);
        manager.RegisterEngine(new FakeEngine("remote", requiresInternet: true, isOfflineVoice: false));

        var voices = await manager.GetVoicesAsync();
        Assert.False(voices[0].IsAvailableOffline);
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.SelectDefaultAsync("v-remota"));
    }

    [Fact]
    public async Task DocumentImporter_ExtractsRtfText()
    {
        var path = TempFile(".rtf", @"{\rtf1\ansi\deff0 Hola RTF\par Segunda línea}");
        try
        {
            var document = await DocumentImporter.ImportAsync(path);
            Assert.Contains("Hola RTF", document.Content);
            Assert.Contains("Segunda línea", document.Content);
            Assert.DoesNotContain(@"\rtf", document.Content);
            Assert.Equal("rtf", document.Format);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_DecodesRtfUnicodeEscapes()
    {
        var path = TempFile(".rtf", @"{\rtf1\ansi\deff0 Hola \u225? y \u241? fin}");
        try
        {
            var document = await DocumentImporter.ImportAsync(path);
            Assert.Contains("Hola á y ñ fin", document.Content);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_DecodesRtfSurrogatePairs()
    {
        // D83D DE00 = 😀 expresado como dos unidades UTF-16 con signo.
        var path = TempFile(".rtf", @"{\rtf1\ansi\deff0 Hola \u-10179?\u-8704? fin}");
        try
        {
            var document = await DocumentImporter.ImportAsync(path);
            Assert.Contains("Hola 😀 fin", document.Content);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_SkipsRtfFallbackCharactersAccordingToUc()
    {
        // \uc2 indica que tras \u225 hay dos caracteres de reserva (\'e1 y ?).
        var path = TempFile(".rtf", @"{\rtf1\ansi\uc2 Hola \u225\'e1? fin}");
        try
        {
            var document = await DocumentImporter.ImportAsync(path);
            Assert.Contains("Hola á fin", document.Content);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_SkipsRtfDelimiterAfterUnicodeEscape()
    {
        // El espacio tras \u225 delimita el control word; solo el '?' es reserva.
        var path = TempFile(".rtf", @"{\rtf1\ansi Hola \u225 ? fin}");
        try
        {
            var document = await DocumentImporter.ImportAsync(path);
            Assert.Contains("Hola á fin", document.Content);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_ExtractsDocxText()
    {
        var path = TempFile(".docx");
        try
        {
            CreateZip(path, ("word/document.xml",
                """<?xml version="1.0"?><w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>Hola DOCX</w:t></w:r></w:p></w:body></w:document>"""));

            var document = await DocumentImporter.ImportAsync(path);
            Assert.Equal("Hola DOCX", document.Content.Trim());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_ExtractsEpubTextInSpineOrder()
    {
        var path = TempFile(".epub");
        try
        {
            CreateZip(path,
                ("META-INF/container.xml", """<?xml version="1.0"?><container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/content.opf"/></rootfiles></container>"""),
                ("OEBPS/content.opf", """<?xml version="1.0"?><package xmlns="http://www.idpf.org/2007/opf" version="2.0"><manifest><item id="c1" href="cap1.xhtml" media-type="application/xhtml+xml"/></manifest><spine><itemref idref="c1"/></spine></package>"""),
                ("OEBPS/cap1.xhtml", """<?xml version="1.0"?><html xmlns="http://www.w3.org/1999/xhtml"><body><p>Hola EPUB</p></body></html>"""));

            var document = await DocumentImporter.ImportAsync(path);
            Assert.Contains("Hola EPUB", document.Content);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_DoesNotRepeatSpineEntries()
    {
        var path = TempFile(".epub");
        try
        {
            CreateZip(path,
                ("META-INF/container.xml", """<?xml version="1.0"?><container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/content.opf"/></rootfiles></container>"""),
                ("OEBPS/content.opf", """<?xml version="1.0"?><package xmlns="http://www.idpf.org/2007/opf" version="2.0"><manifest><item id="c1" href="cap1.xhtml" media-type="application/xhtml+xml"/></manifest><spine><itemref idref="c1"/><itemref idref="c1"/><itemref idref="c1"/></spine></package>"""),
                ("OEBPS/cap1.xhtml", """<?xml version="1.0"?><html xmlns="http://www.w3.org/1999/xhtml"><body><p>Hola EPUB</p></body></html>"""));

            var document = await DocumentImporter.ImportAsync(path);

            // Un spine con el mismo itemref repetido no debe re-parsear ni repetir
            // el capítulo: se deduplica antes de cargar cada entrada.
            var first = document.Content.IndexOf("Hola EPUB", StringComparison.Ordinal);
            Assert.True(first >= 0);
            Assert.Equal(first, document.Content.LastIndexOf("Hola EPUB", StringComparison.Ordinal));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_ExtractsSimplePdfText()
    {
        var path = TempFile(".pdf");
        try
        {
            const string pdf = "%PDF-1.4\n1 0 obj << /Type /Catalog >> endobj\n" +
                               "2 0 obj << /Length 48 >> stream\n" +
                               "BT /F1 12 Tf 72 720 Td (Hola PDF) Tj ET\n" +
                               "endstream endobj\ntrailer << /Root 1 0 R >>\n%%EOF\n";
            File.WriteAllText(path, pdf, Encoding.Latin1);

            var document = await DocumentImporter.ImportAsync(path);
            Assert.Contains("Hola PDF", document.Content);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(true)]  // FF FE, Encoding.Unicode
    [InlineData(false)] // FE FF, Encoding.BigEndianUnicode
    public async Task DocumentImporter_ExtractsPdfWithUtf16Bom(bool littleEndian)
    {
        var path = TempFile(".pdf");
        try
        {
            const string content = "BT /F1 12 Tf 72 720 Td (Hola UTF16 BOM) Tj ET";
            var encoding = littleEndian ? Encoding.Unicode : Encoding.BigEndianUnicode;
            var stream = encoding.GetPreamble().Concat(encoding.GetBytes(content)).ToArray();
            var pdf = Encoding.Latin1.GetBytes(
                    "%PDF-1.4\n" +
                    "1 0 obj << /Type /Catalog >> endobj\n" +
                    $"2 0 obj << /Length {stream.Length} >> stream\n")
                .Concat(stream)
                .Concat(Encoding.Latin1.GetBytes(
                    "\nendstream endobj\ntrailer << /Root 1 0 R >>\n%%EOF\n"))
                .ToArray();
            await File.WriteAllBytesAsync(path, pdf);

            var document = await DocumentImporter.ImportAsync(path);

            Assert.Contains("Hola UTF16 BOM", document.Content);
        }
        finally { File.Delete(path); }
    }

    // Regresión de seguridad: un flujo sin ')' cerrado provocaba backtracking
    // cuadrático en el regex del extractor (ReDoS con un PDF pequeño).
    [Fact]
    public async Task DocumentImporter_MalformedPdfStreamDoesNotHang()
    {
        var path = TempFile(".pdf");
        try
        {
            var hostile = new string('(', 30_000);
            var pdf = $"%PDF-1.4\n1 0 obj << /Type /Catalog >> endobj\n" +
                      $"2 0 obj << /Length {hostile.Length} >> stream\n{hostile}\n" +
                      "endstream endobj\ntrailer << /Root 1 0 R >>\n%%EOF\n";
            File.WriteAllText(path, pdf, Encoding.Latin1);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var import = DocumentImporter.ImportAsync(path);
            var finished = await Task.WhenAny(import,
                Task.Delay(Timeout.InfiniteTimeSpan, timeout.Token));
            Assert.Same(import, finished);
            try { await import; }
            catch (InvalidDataException) { /* esperado: el flujo malformado no tiene texto */ }
        }
        finally { File.Delete(path); }
    }

    // Regresión de seguridad: el último 'obj' se buscaba con LastIndexOf por
    // cada 'stream' (cuadrático con muchos flujos y ningún objeto) y el
    // diccionario copiaba todo el prefijo anterior en cada iteración.
    [Fact]
    public async Task DocumentImporter_ManyPdfStreamKeywordsDoesNotHang()
    {
        var path = TempFile(".pdf");
        try
        {
            var pdf = new StringBuilder("%PDF-1.4\n");
            for (var i = 0; i < 200_000; i++)
                pdf.Append("stream");
            pdf.Append("\n%%EOF\n");
            File.WriteAllText(path, pdf.ToString(), Encoding.Latin1);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var import = DocumentImporter.ImportAsync(path);
            var finished = await Task.WhenAny(import,
                Task.Delay(Timeout.InfiniteTimeSpan, timeout.Token));
            Assert.Same(import, finished);
            try { await import; }
            catch (InvalidDataException) { /* esperado: no hay texto extraíble */ }
        }
        finally { File.Delete(path); }
    }

    // Regresión de seguridad: varios flujos FlateDecode grandes (cuyo texto no
    // se emite) consumían CPU y memoria sin tope; ahora la descompresión paga
    // el presupuesto global de la importación.
    [Fact]
    public async Task DocumentImporter_ChargesPdfDecompressionToGlobalBudget()
    {
        var path = TempFile(".pdf");
        try
        {
            var stream = CompressZlib(new byte[4 * 1024 * 1024]);
            using var pdf = new MemoryStream();
            void Write(string text) => pdf.Write(Encoding.Latin1.GetBytes(text));
            Write("%PDF-1.4\n");
            for (var i = 1; i <= 2; i++)
            {
                Write($"{i} 0 obj << /Filter /FlateDecode /Length {stream.Length} >> stream\n");
                pdf.Write(stream);
                Write("\nendstream endobj\n");
            }
            Write("trailer << /Root 1 0 R >>\n%%EOF\n");
            await File.WriteAllBytesAsync(path, pdf.ToArray());

            var ex = await Assert.ThrowsAsync<InvalidDataException>(
                () => DocumentImporter.ImportAsync(path, budget: new ImportBudget(1_000_000)));

            Assert.Contains("presupuesto", ex.Message, StringComparison.Ordinal);
        }
        finally { File.Delete(path); }
    }

    // Regresión de seguridad: el tamaño se comprobaba antes de leer; entre
    // ambas cosas el archivo puede crecer o ser sustituido. El lector acotado
    // corta por bytes leídos, no por el tamaño observado.
    [Fact]
    public async Task ReadBoundedAsync_RejectsFileLargerThanLimit()
    {
        var path = TempFile(".txt", new string('a', 4096));
        try
        {
            var ex = await Assert.ThrowsAsync<InvalidDataException>(
                () => DocumentImporter.ReadBoundedAsync(path, maxBytes: 1024, CancellationToken.None));
            Assert.Contains("1024 bytes", ex.Message, StringComparison.Ordinal);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task ReadBoundedAsync_AcceptsFileExactlyAtTheLimit()
    {
        var path = TempFile(".txt", new string('a', 1024));
        try
        {
            var bytes = await DocumentImporter.ReadBoundedAsync(path, 1024, CancellationToken.None);
            Assert.Equal(1024, bytes.Length);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(".txt")]
    [InlineData(".py")]
    public async Task DocumentImporter_DecodesUtf16LittleEndianWithBom(string extension)
    {
        var path = TempFile(extension);
        try
        {
            await File.WriteAllTextAsync(path, "Hola ñandú", Encoding.Unicode);
            var document = await DocumentImporter.ImportAsync(path);
            Assert.Equal("Hola ñandú", document.Content);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_DecodesUtf16BigEndianWithBom()
    {
        var path = TempFile(".txt");
        try
        {
            await File.WriteAllTextAsync(path, "Hola ñandú", Encoding.BigEndianUnicode);
            var document = await DocumentImporter.ImportAsync(path);
            Assert.Equal("Hola ñandú", document.Content);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_ExtractsEpubWithDoctypeAndNamedEntity()
    {
        var path = TempFile(".epub");
        try
        {
            CreateEpub(path, """
                <?xml version="1.0"?>
                <!DOCTYPE html PUBLIC "-//W3C//DTD XHTML 1.1//EN" "http://www.w3.org/TR/xhtml11/DTD/xhtml11.dtd">
                <html xmlns="http://www.w3.org/1999/xhtml"><body><p>Hola&nbsp;EPUB</p></body></html>
                """);

            var document = await DocumentImporter.ImportAsync(path);

            Assert.Contains("Hola", document.Content);
            Assert.Contains("EPUB", document.Content);
            Assert.DoesNotContain("nbsp", document.Content);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_SeparatesNestedEpubBlocks()
    {
        var path = TempFile(".epub");
        try
        {
            CreateEpub(path, """
                <?xml version="1.0"?>
                <html xmlns="http://www.w3.org/1999/xhtml"><body>
                  <ul><li><p>Primero</p><p>Segundo</p></li></ul>
                </body></html>
                """);

            var document = await DocumentImporter.ImportAsync(path);
            var lines = document.Content.Split('\n',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            Assert.Contains("Primero", lines);
            Assert.Contains("Segundo", lines);
            Assert.DoesNotContain("PrimeroSegundo", document.Content);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_RejectsExcessivelyNestedEpub()
    {
        var path = TempFile(".epub");
        try
        {
            var xhtml = new StringBuilder("<?xml version=\"1.0\"?>" +
                "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>");
            for (var i = 0; i < 200; i++) xhtml.Append("<ul><li>");
            xhtml.Append("Profundo");
            for (var i = 0; i < 200; i++) xhtml.Append("</li></ul>");
            xhtml.Append("</body></html>");
            CreateEpub(path, xhtml.ToString());

            var ex = await Assert.ThrowsAsync<InvalidDataException>(() => DocumentImporter.ImportAsync(path));
            Assert.Contains("anidación", ex.Message);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_EnforcesGlobalBudgetAcrossEpubEntries()
    {
        var path = TempFile(".epub");
        try
        {
            CreateZip(path,
                ("META-INF/container.xml",
                    """<?xml version="1.0"?><container xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/content.opf"/></rootfiles></container>"""),
                ("OEBPS/content.opf",
                    """<?xml version="1.0"?><package xmlns="http://www.idpf.org/2007/opf" version="2.0"><manifest><item id="c1" href="cap1.xhtml"/><item id="c2" href="cap2.xhtml"/></manifest><spine><itemref idref="c1"/><itemref idref="c2"/></spine></package>"""),
                ("OEBPS/cap1.xhtml", """<?xml version="1.0"?><html xmlns="http://www.w3.org/1999/xhtml"><body><p>AAAA</p></body></html>"""),
                ("OEBPS/cap2.xhtml", """<?xml version="1.0"?><html xmlns="http://www.w3.org/1999/xhtml"><body><p>BBBB</p></body></html>"""));

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                DocumentImporter.ImportAsync(path, budget: new ImportBudget(6)));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task ImportBudget_ConcurrentChargesAndCrossExtractorExhaustion()
    {
        var expectedMessage = Assert.Throws<InvalidDataException>(() => new ImportBudget(1).Charge(2)).Message;

        // (a) Varios hilos compiten por el mismo presupuesto. Solo se conceden
        //     cargas mientras quepa presupuesto y RemainingChars nunca es negativo.
        const int workers = 12;
        const int attemptsPerWorker = 40;
        const int charge = 7;
        var maxChars = workers * attemptsPerWorker * charge / 3;
        var budget = new ImportBudget(maxChars);
        var granted = 0;
        var rejected = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = Enumerable.Range(0, workers)
            .Select(_ => Task.Factory.StartNew(() =>
            {
                gate.Task.GetAwaiter().GetResult();
                for (var i = 0; i < attemptsPerWorker; i++)
                {
                    try
                    {
                        budget.Charge(charge);
                        Assert.True(budget.RemainingChars >= 0);
                        Interlocked.Increment(ref granted);
                    }
                    catch (InvalidDataException ex)
                    {
                        Assert.Equal(expectedMessage, ex.Message);
                        Interlocked.Increment(ref rejected);
                    }
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default))
            .ToArray();

        gate.SetResult();
        await Task.WhenAll(tasks);

        Assert.Equal(workers * attemptsPerWorker, granted + rejected);
        Assert.Equal((long)(maxChars - granted * charge), budget.RemainingChars);
        Assert.True(granted * charge <= maxChars);
        Assert.True(rejected > 0);

        // (b) El agotamiento se comporta igual en TXT, RTF, PDF y DOCX (ZIP):
        //     la misma excepción con el mismo mensaje estable. El caso EPUB ya
        //     está cubierto por DocumentImporter_EnforcesGlobalBudgetAcrossEpubEntries.
        var paths = new List<string>();
        try
        {
            paths.Add(TempFile(".txt", "ABCDEFGHIJ"));
            paths.Add(TempFile(".rtf", @"{\rtf1\ansi\deff0 ABCDEFGHIJ}"));

            var pdf = TempFile(".pdf");
            paths.Add(pdf);
            const string pdfBody = "BT /F1 12 Tf 72 720 Td (Hola PDF) Tj ET";
            File.WriteAllText(pdf,
                "%PDF-1.4\n1 0 obj << /Type /Catalog >> endobj\n" +
                $"2 0 obj << /Length {Encoding.Latin1.GetByteCount(pdfBody)} >> stream\n{pdfBody}\n" +
                "endstream endobj\ntrailer << /Root 1 0 R >>\n%%EOF\n", Encoding.Latin1);

            var docx = TempFile(".docx");
            paths.Add(docx);
            CreateZip(docx, ("word/document.xml",
                """<?xml version="1.0"?><w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>Hola DOCX</w:t></w:r></w:p></w:body></w:document>"""));

            foreach (var path in paths)
            {
                var error = await Assert.ThrowsAsync<InvalidDataException>(
                    () => DocumentImporter.ImportAsync(path, budget: new ImportBudget(4)));
                Assert.Equal(expectedMessage, error.Message);
                Assert.Contains("presupuesto", error.Message, StringComparison.Ordinal);
            }
        }
        finally
        {
            foreach (var path in paths)
                if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void TempAudioFileStream_CleanupStale_RemovesOnlyOldFilesWithPrefix()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"lector-stale-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var oldMatching = Path.Combine(directory, "lector-audio-viejo.wav");
            var freshMatching = Path.Combine(directory, "lector-audio-reciente.wav");
            var oldOtherPrefix = Path.Combine(directory, "otro-viejo.wav");
            File.WriteAllBytes(oldMatching, new byte[] { 1 });
            File.WriteAllBytes(freshMatching, new byte[] { 2 });
            File.WriteAllBytes(oldOtherPrefix, new byte[] { 3 });

            var cutoff = DateTime.UtcNow.AddMinutes(-1);
            File.SetLastWriteTimeUtc(oldMatching, cutoff.AddMinutes(-1));
            File.SetLastWriteTimeUtc(oldOtherPrefix, cutoff.AddMinutes(-1));

            var removed = TempAudioFileStream.CleanupStale(directory, "lector-audio-", TimeSpan.FromMinutes(1));

            Assert.Equal(1, removed);
            Assert.False(File.Exists(oldMatching));
            Assert.True(File.Exists(freshMatching));
            Assert.True(File.Exists(oldOtherPrefix));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DocumentImporter_ExtractsPdfWithStandardFontWithoutToUnicode()
    {
        var path = TempFile(".pdf");
        try
        {
            const string body = "BT /F1 12 Tf 72 720 Td (Hola PDF estandar) Tj ET";
            var pdf = "%PDF-1.4\n" +
                      "1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n" +
                      "2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n" +
                      "3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] " +
                      "/Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >> endobj\n" +
                      $"4 0 obj << /Length {Encoding.Latin1.GetByteCount(body)} >> stream\n{body}\n" +
                      "endstream endobj\n" +
                      "5 0 obj << /Type /Font /Subtype /Type1 /BaseFont /Helvetica " +
                      "/Encoding /WinAnsiEncoding >> endobj\n" +
                      "trailer << /Root 1 0 R >>\n%%EOF\n";
            File.WriteAllText(path, pdf, Encoding.Latin1);

            var document = await DocumentImporter.ImportAsync(path);

            Assert.Contains("Hola PDF estandar", document.Content);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_RejectsIdentityHWithoutUnicodeMap()
    {
        var path = TempFile(".pdf");
        try
        {
            const string body = "BT /F1 12 Tf 72 720 Td (Hola) Tj ET";
            var pdf = "%PDF-1.4\n" +
                      "1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n" +
                      "2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n" +
                      "3 0 obj << /Type /Page /Parent 2 0 R /Resources << /Font << /F1 5 0 R >> >> " +
                      "/Contents 4 0 R >> endobj\n" +
                      $"4 0 obj << /Length {Encoding.Latin1.GetByteCount(body)} >> stream\n{body}\n" +
                      "endstream endobj\n" +
                      "5 0 obj << /Type /Font /Subtype /Type0 /BaseFont /Foo /Encoding /Identity-H >> endobj\n" +
                      "trailer << /Root 1 0 R >>\n%%EOF\n";
            File.WriteAllText(path, pdf, Encoding.Latin1);

            var error = await Assert.ThrowsAsync<InvalidDataException>(
                () => DocumentImporter.ImportAsync(path));

            Assert.Contains("mapa Unicode", error.Message);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_RejectsType0WithEmptyToUnicodeMap()
    {
        var path = TempFile(".pdf");
        try
        {
            const string body = "BT /F1 12 Tf 72 720 Td (Hola) Tj ET";
            var pdf = "%PDF-1.4\n" +
                      "1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n" +
                      "2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n" +
                      "3 0 obj << /Type /Page /Parent 2 0 R /Resources << /Font << /F1 5 0 R >> >> " +
                      "/Contents 4 0 R >> endobj\n" +
                      $"4 0 obj << /Length {Encoding.Latin1.GetByteCount(body)} >> stream\n{body}\n" +
                      "endstream endobj\n" +
                      "5 0 obj << /Type /Font /Subtype /Type0 /BaseFont /Foo " +
                      "/Encoding /UniJIS-UCS2-H /ToUnicode 6 0 R >> endobj\n" +
                      "6 0 obj << /Length 0 >> stream\nendstream endobj\n" +
                      "trailer << /Root 1 0 R >>\n%%EOF\n";
            File.WriteAllText(path, pdf, Encoding.Latin1);

            var error = await Assert.ThrowsAsync<InvalidDataException>(
                () => DocumentImporter.ImportAsync(path));

            Assert.Contains("Type0", error.Message);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_ExtractsType0PdfWithToUnicodeMap()
    {
        var path = TempFile(".pdf");
        try
        {
            const string body = "BT /F1 12 Tf 72 720 Td <0048006F006C0061> Tj ET";
            var cmap = BuildCmap(
                "1 beginbfchar\n<0048> <0048>\nendbfchar\n" +
                "1 beginbfrange\n<0061> <007A> <0061>\nendbfrange\n");
            var pdf = "%PDF-1.4\n" +
                      "1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n" +
                      "2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n" +
                      "3 0 obj << /Type /Page /Parent 2 0 R /Resources << /Font << /F1 5 0 R >> >> " +
                      "/Contents 4 0 R >> endobj\n" +
                      $"4 0 obj << /Length {Encoding.Latin1.GetByteCount(body)} >> stream\n{body}\n" +
                      "endstream endobj\n" +
                      "5 0 obj << /Type /Font /Subtype /Type0 /BaseFont /Foo " +
                      "/Encoding /Identity-H /ToUnicode 6 0 R >> endobj\n" +
                      $"6 0 obj << /Length {Encoding.Latin1.GetByteCount(cmap)} >> stream\n{cmap}\n" +
                      "endstream endobj\n" +
                      "trailer << /Root 1 0 R >>\n%%EOF\n";
            File.WriteAllText(path, pdf, Encoding.Latin1);

            var document = await DocumentImporter.ImportAsync(path);

            Assert.Contains("Hola", document.Content);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_ExtractsType0PdfWithCompressedToUnicodeMap()
    {
        var path = TempFile(".pdf");
        try
        {
            const string body = "BT /F1 12 Tf 72 720 Td <0048006F006C0061> Tj ET";
            var cmap = BuildCmap(
                "2 beginbfchar\n<0048> <0048>\n<006C> <006C>\nendbfchar\n" +
                "1 beginbfrange\n<006F> <0070> [<006F> <0070>]\nendbfrange\n" +
                "1 beginbfchar\n<0061> <0061>\nendbfchar\n");

            byte[] compressed;
            using (var output = new MemoryStream())
            {
                using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize,
                           leaveOpen: true))
                {
                    var bytes = Encoding.Latin1.GetBytes(cmap);
                    zlib.Write(bytes, 0, bytes.Length);
                }
                compressed = output.ToArray();
            }

            using var pdf = new MemoryStream();
            void Write(string value) => pdf.Write(Encoding.Latin1.GetBytes(value));
            Write("%PDF-1.4\n" +
                  "1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n" +
                  "2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n" +
                  "3 0 obj << /Type /Page /Parent 2 0 R /Resources << /Font << /F1 5 0 R >> >> " +
                  "/Contents 4 0 R >> endobj\n" +
                  $"4 0 obj << /Length {Encoding.Latin1.GetByteCount(body)} >> stream\n{body}\n" +
                  "endstream endobj\n" +
                  "5 0 obj << /Type /Font /Subtype /Type0 /BaseFont /Foo " +
                  "/Encoding /Identity-H /ToUnicode 6 0 R >> endobj\n" +
                  $"6 0 obj << /Length {compressed.Length} /Filter /FlateDecode >> stream\n");
            pdf.Write(compressed);
            Write("\nendstream endobj\n" +
                  "trailer << /Root 1 0 R >>\n%%EOF\n");
            File.WriteAllBytes(path, pdf.ToArray());

            var document = await DocumentImporter.ImportAsync(path);

            Assert.Contains("Hola", document.Content);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_ExtractsType0PdfWithOneByteCMapCodes()
    {
        var path = TempFile(".pdf");
        try
        {
            const string body = "BT /F1 12 Tf 72 720 Td <486F6C61> Tj ET";
            var cmap = BuildCmap(
                "1 beginbfchar\n<48> <0048>\nendbfchar\n" +
                "1 beginbfrange\n<61> <7A> <0061>\nendbfrange\n",
                codespace: "<00> <FF>");
            var pdf = "%PDF-1.4\n" +
                      "1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n" +
                      "2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n" +
                      "3 0 obj << /Type /Page /Parent 2 0 R /Resources << /Font << /F1 5 0 R >> >> " +
                      "/Contents 4 0 R >> endobj\n" +
                      $"4 0 obj << /Length {Encoding.Latin1.GetByteCount(body)} >> stream\n{body}\n" +
                      "endstream endobj\n" +
                      "5 0 obj << /Type /Font /Subtype /Type0 /BaseFont /Foo " +
                      "/Encoding /Identity-H /ToUnicode 6 0 R >> endobj\n" +
                      $"6 0 obj << /Length {Encoding.Latin1.GetByteCount(cmap)} >> stream\n{cmap}\n" +
                      "endstream endobj\n" +
                      "trailer << /Root 1 0 R >>\n%%EOF\n";
            File.WriteAllText(path, pdf, Encoding.Latin1);

            var document = await DocumentImporter.ImportAsync(path);

            Assert.Contains("Hola", document.Content);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_UsesSelectedType0FontMap()
    {
        var path = TempFile(".pdf");
        try
        {
            const string body = "BT /F2 12 Tf 72 720 Td <0041> Tj ET";
            var cmapUno = BuildCmap("1 beginbfchar\n<0041> <0055>\nendbfchar\n");
            var cmapDos = BuildCmap("1 beginbfchar\n<0041> <0044>\nendbfchar\n");
            var pdf = "%PDF-1.4\n" +
                      "1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n" +
                      "2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n" +
                      "3 0 obj << /Type /Page /Parent 2 0 R /Resources << /Font << " +
                      "/F1 5 0 R /F2 6 0 R >> >> /Contents 4 0 R >> endobj\n" +
                      $"4 0 obj << /Length {Encoding.Latin1.GetByteCount(body)} >> stream\n{body}\n" +
                      "endstream endobj\n" +
                      "5 0 obj << /Type /Font /Subtype /Type0 /BaseFont /Foo " +
                      "/Encoding /Identity-H /ToUnicode 7 0 R >> endobj\n" +
                      "6 0 obj << /Type /Font /Subtype /Type0 /BaseFont /Bar " +
                      "/Encoding /Identity-H /ToUnicode 8 0 R >> endobj\n" +
                      $"7 0 obj << /Length {Encoding.Latin1.GetByteCount(cmapUno)} >> stream\n{cmapUno}\n" +
                      "endstream endobj\n" +
                      $"8 0 obj << /Length {Encoding.Latin1.GetByteCount(cmapDos)} >> stream\n{cmapDos}\n" +
                      "endstream endobj\n" +
                      "trailer << /Root 1 0 R >>\n%%EOF\n";
            File.WriteAllText(path, pdf, Encoding.Latin1);

            var document = await DocumentImporter.ImportAsync(path);

            Assert.Contains("D", document.Content);
            Assert.DoesNotContain("U", document.Content);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_PdfOnlyNarratesTextShownByTextOperators()
    {
        var path = TempFile(".pdf");
        try
        {
            // I-06: comentarios e imágenes en línea no aportan texto, y una cadena
            // que es operando de otro operador (m) tampoco se muestra.
            const string body =
                "% (comentario no narrado) Tj\n" +
                "q BI /W 2 /H 2 /BPC 8 /CS /G ID \n(basura de imagen) Tj\n EI Q\n" +
                "BT /F1 12 Tf 72 720 Td (suelta) 0 0 m (Hola real) Tj ET\n" +
                "BT /F1 12 Tf 72 700 Td [(Ar) -100 (ray)] TJ ET";
            var pdf = "%PDF-1.4\n" +
                      "1 0 obj << /Type /Catalog >> endobj\n" +
                      $"2 0 obj << /Length {Encoding.Latin1.GetByteCount(body)} >> stream\n{body}\n" +
                      "endstream endobj\ntrailer << /Root 1 0 R >>\n%%EOF\n";
            File.WriteAllText(path, pdf, Encoding.Latin1);

            var document = await DocumentImporter.ImportAsync(path);

            Assert.Contains("Hola real", document.Content);
            Assert.Contains("Array", document.Content);
            Assert.DoesNotContain("comentario", document.Content);
            Assert.DoesNotContain("basura", document.Content);
            Assert.DoesNotContain("suelta", document.Content);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_PdfUsesEachPageFontResources()
    {
        var path = TempFile(".pdf");
        try
        {
            // I-05: dos páginas reutilizan el nombre /F1 para fuentes distintas (la 1
            // estándar, la 2 Type0 con /ToUnicode). Con un mapa global por nombre, el
            // texto de la página 1 se decodificaba con el CMap de la 2 y desaparecía.
            const string bodyOne = "BT /F1 12 Tf 72 720 Td (Texto pagina uno) Tj ET";
            const string bodyTwo = "BT /F1 12 Tf 72 720 Td <0048> Tj ET";
            var cmap = BuildCmap("1 beginbfchar\n<0048> <0048>\nendbfchar\n");
            var pdf = "%PDF-1.4\n" +
                      "1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n" +
                      "2 0 obj << /Type /Pages /Kids [3 0 R 5 0 R] /Count 2 >> endobj\n" +
                      "3 0 obj << /Type /Page /Parent 2 0 R /Resources << /Font << /F1 7 0 R >> >> " +
                      "/Contents 4 0 R >> endobj\n" +
                      $"4 0 obj << /Length {Encoding.Latin1.GetByteCount(bodyOne)} >> stream\n{bodyOne}\n" +
                      "endstream endobj\n" +
                      "5 0 obj << /Type /Page /Parent 2 0 R /Resources << /Font << /F1 8 0 R >> >> " +
                      "/Contents 6 0 R >> endobj\n" +
                      $"6 0 obj << /Length {Encoding.Latin1.GetByteCount(bodyTwo)} >> stream\n{bodyTwo}\n" +
                      "endstream endobj\n" +
                      "7 0 obj << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> endobj\n" +
                      "8 0 obj << /Type /Font /Subtype /Type0 /BaseFont /Foo /Encoding /Identity-H " +
                      "/ToUnicode 9 0 R >> endobj\n" +
                      $"9 0 obj << /Length {Encoding.Latin1.GetByteCount(cmap)} >> stream\n{cmap}\n" +
                      "endstream endobj\n" +
                      "trailer << /Root 1 0 R >>\n%%EOF\n";
            File.WriteAllText(path, pdf, Encoding.Latin1);

            var document = await DocumentImporter.ImportAsync(path);

            Assert.Contains("Texto pagina uno", document.Content);
            Assert.Contains("H", document.Content);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_ExtractsType0FontInsideObjectStream()
    {
        var path = TempFile(".pdf");
        try
        {
            const string body = "BT /F1 12 Tf 72 720 Td <0048006F006C0061> Tj ET";
            var cmap = BuildCmap(
                "1 beginbfchar\n<0048> <0048>\nendbfchar\n" +
                "1 beginbfrange\n<0061> <007A> <0061>\nendbfrange\n");
            const string font = "<< /Type /Font /Subtype /Type0 /BaseFont /Foo " +
                                "/Encoding /Identity-H /ToUnicode 7 0 R >>";
            const string header = "5 0\n";
            var objectStream = header + font;
            var pdf = "%PDF-1.4\n" +
                      "1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n" +
                      "2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n" +
                      "3 0 obj << /Type /Page /Parent 2 0 R /Resources << /Font << /F1 5 0 R >> >> " +
                      "/Contents 4 0 R >> endobj\n" +
                      $"4 0 obj << /Length {Encoding.Latin1.GetByteCount(body)} >> stream\n{body}\n" +
                      "endstream endobj\n" +
                      $"7 0 obj << /Length {Encoding.Latin1.GetByteCount(cmap)} >> stream\n{cmap}\n" +
                      "endstream endobj\n" +
                      "8 0 obj << /Type /ObjStm /N 1 " +
                      $"/First {header.Length} /Length {objectStream.Length} >> stream\n" +
                      $"{objectStream}\nendstream endobj\n" +
                      "trailer << /Root 1 0 R >>\n%%EOF\n";
            File.WriteAllText(path, pdf, Encoding.Latin1);

            var document = await DocumentImporter.ImportAsync(path);

            Assert.Contains("Hola", document.Content);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task DocumentImporter_RejectsType0WithWideCMapCodes()
    {
        var path = TempFile(".pdf");
        try
        {
            const string body = "BT /F1 12 Tf 72 720 Td <000041> Tj ET";
            var cmap = BuildCmap(
                "1 beginbfchar\n<000041> <0041>\nendbfchar\n",
                codespace: "<000000> <FFFFFF>");
            var pdf = "%PDF-1.4\n" +
                      "1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n" +
                      "2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n" +
                      "3 0 obj << /Type /Page /Parent 2 0 R /Resources << /Font << /F1 5 0 R >> >> " +
                      "/Contents 4 0 R >> endobj\n" +
                      $"4 0 obj << /Length {Encoding.Latin1.GetByteCount(body)} >> stream\n{body}\n" +
                      "endstream endobj\n" +
                      "5 0 obj << /Type /Font /Subtype /Type0 /BaseFont /Foo " +
                      "/Encoding /Identity-H /ToUnicode 6 0 R >> endobj\n" +
                      $"6 0 obj << /Length {Encoding.Latin1.GetByteCount(cmap)} >> stream\n{cmap}\n" +
                      "endstream endobj\n" +
                      "trailer << /Root 1 0 R >>\n%%EOF\n";
            File.WriteAllText(path, pdf, Encoding.Latin1);

            var error = await Assert.ThrowsAsync<InvalidDataException>(
                () => DocumentImporter.ImportAsync(path));

            Assert.Contains("mapa Unicode", error.Message);
        }
        finally { File.Delete(path); }
    }

    private static string BuildCmap(string sections,
        string codespace = "<0000> <FFFF>") =>
        "/CIDInit /ProcSet findresource begin\n" +
        "12 dict begin\n" +
        "begincmap\n" +
        "/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n" +
        "/CMapName /Adobe-Identity-UCS def\n" +
        "/CMapType 2 def\n" +
        "1 begincodespacerange\n" +
        $"{codespace}\n" +
        "endcodespacerange\n" +
        sections +
        "endcmap\n" +
        "CMapName currentdict /CMap defineresource pop\n" +
        "end\n" +
        "end\n";

    [Fact]
    public async Task DocumentImporter_DoesNotModifyOriginalFile()
    {
        var path = TempFile(".txt", "contenido original");
        try
        {
            await DocumentImporter.ImportAsync(path);
            Assert.Equal("contenido original", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task VoiceManager_MarksOfflineOnlyAfterSuccessfulSynthesis()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);

        manager.RegisterEngine(new FakeEngine("remote", requiresInternet: true, isOfflineVoice: true, works: true));
        manager.RegisterEngine(new FakeEngine("broken", requiresInternet: false, isOfflineVoice: true, works: false));
        manager.RegisterEngine(new FakeEngine("local", requiresInternet: false, isOfflineVoice: true, works: true));

        var voices = await manager.GetVoicesAsync();
        Assert.False(voices.First(v => v.EngineId == "remote").IsAvailableOffline);
        Assert.False(voices.First(v => v.EngineId == "broken").IsAvailableOffline);
        Assert.True(voices.First(v => v.EngineId == "local").IsAvailableOffline);
    }

    [Fact]
    public async Task VoiceManager_OnlineNameHint_ExcludesOfflineStatusWithoutProbing()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        var voice = new SpeechVoice("online-voz", "Microsoft Zira Online", "es-ES",
            "Microsoft Zira Online", IsOffline: false, EngineId: "local", Platform: "Prueba",
            IsInstalled: true, IsDownloaded: true, NameIndicatesOnline: true);
        var engine = new FakeEngine("local", requiresInternet: false, isOfflineVoice: true,
            works: true, voices: new[] { voice });
        manager.RegisterEngine(engine);

        var available = Assert.Single(await manager.GetVoicesAsync());

        // El nombre «Online» es solo una pista: puede excluir la voz del modo sin
        // conexión, pero no equivale a una capacidad declarada por la plataforma ni
        // sustituye la certificación como local (que exige síntesis real).
        Assert.Equal(0, engine.SynthesisCalls);
        Assert.False(available.IsAvailableOffline);
        Assert.Equal(VoiceAvailabilityState.RequiresInternet, available.State);
        Assert.Null(available.RequiresInternet);
        Assert.True(available.Voice.NameIndicatesOnline);
    }

    [Fact]
    public async Task VoiceManager_WithoutOnlineNameHint_RequiresSuccessfulSynthesisForOffline()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        var voice = new SpeechVoice("voz-local", "Voz instalada", "es-ES",
            "Voz instalada", IsOffline: true, EngineId: "local", Platform: "Prueba",
            IsInstalled: true, IsDownloaded: true, NameIndicatesOnline: false);
        var engine = new FakeEngine("local", requiresInternet: false, isOfflineVoice: true,
            works: true, voices: new[] { voice });
        manager.RegisterEngine(engine);

        var available = Assert.Single(await manager.GetVoicesAsync());

        Assert.Equal(1, engine.SynthesisCalls);
        Assert.True(available.IsAvailableOffline);
        Assert.Equal(VoiceAvailabilityState.VerifiedOffline, available.State);
        Assert.Null(available.RequiresInternet);
    }

    [Fact]
    public async Task VoiceManager_FailedSynthesisProbe_IsNeverMarkedOffline()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        var voice = new SpeechVoice("voz-rota", "Voz sin síntesis", "es-ES",
            "Voz sin síntesis", IsOffline: true, EngineId: "local", Platform: "Prueba",
            IsInstalled: true, IsDownloaded: true, NameIndicatesOnline: false);
        var engine = new FakeEngine("local", requiresInternet: false, isOfflineVoice: true,
            works: false, voices: new[] { voice });
        manager.RegisterEngine(engine);

        var available = Assert.Single(await manager.GetVoicesAsync());

        Assert.Equal(1, engine.SynthesisCalls);
        Assert.False(available.IsAvailableOffline);
        Assert.Equal(VoiceAvailabilityState.VerificationFailed, available.State);
        Assert.NotNull(available.VerificationError);
    }

    [Fact]
    public async Task VoiceManager_ProbeRestoresPreviousVoice()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        var engine = new FakeEngine("local", requiresInternet: false, isOfflineVoice: true, works: true);
        manager.RegisterEngine(engine);
        await engine.SelectVoiceAsync("voz-del-usuario");

        var voices = await manager.GetVoicesAsync();

        Assert.True(Assert.Single(voices).IsAvailableOffline);
        Assert.Equal("voz-del-usuario", engine.CurrentVoiceId);
        Assert.Contains("voz-del-usuario", engine.SelectedVoices);
    }

    [Fact]
    public async Task VoiceManager_DirectOfflineCheckRestoresPreviousVoice()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        var engine = new FakeEngine("local", requiresInternet: false, isOfflineVoice: true, works: true);
        manager.RegisterEngine(engine);
        await engine.SelectVoiceAsync("voz-del-usuario");

        var voice = new SpeechVoice("otra", "Otra", "es-ES", "Otra voz", true, EngineId: "local");
        var verified = await manager.IsAvailableOfflineAsync(voice, engine);

        Assert.True(verified);
        Assert.Equal("voz-del-usuario", engine.CurrentVoiceId);
    }

    [Fact]
    public async Task VoiceManager_DeduplicatesAndSurvivesEngineFailure()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        var errors = new List<string>();
        manager.ErrorOccurred += (_, e) => errors.Add(e.Message);
        manager.RegisterEngine(new FakeEngine("roto", false, true, duplicateVoice: true,
            failEnumeration: true));
        manager.RegisterEngine(new FakeEngine("local", false, true, duplicateVoice: true));

        var voices = await manager.GetVoicesAsync();

        Assert.Single(voices);
        Assert.Contains(errors, m => m.Contains("roto", StringComparison.Ordinal));
    }

    [Fact]
    public async Task VoiceManager_ActiveProfileRoundTrip()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        manager.RegisterEngine(new FakeEngine("local", false, true));
        // La voz por defecto del fake es «v-local»: el perfil solo se aplica si
        // su voz existe hoy en el catálogo del motor.
        manager.SaveProfile(new VoiceProfile("p1", "Principal", "v-local", "local", 1.2, 0.7, 1.1));
        await manager.ApplyProfileAsync(manager.GetProfiles().Single());

        Assert.Equal("p1", manager.GetActiveProfile()?.Id);
        Assert.Equal("v-local", manager.DefaultVoiceId);
        Assert.Equal("local", manager.DefaultEngineId);
    }

    [Fact]
    public async Task VoiceManager_ApplyProfileAppliesVoiceAndParametersToEngine()
    {
        using var store = new LocalStore(TempFile(".db"));
        var engine = new FakeEngine("local", false, true,
            voices: new[]
            {
                new SpeechVoice("voz-elegida", "Elegida", "es-ES", "Elegida", true,
                    EngineId: "local", IsInstalled: true, IsDownloaded: true, RequiresInternet: false)
            });
        var manager = new VoiceManager(store);
        manager.RegisterEngine(engine);
        var profile = new VoiceProfile("p1", "Principal", "voz-elegida", "local", 1.4, 0.6, 1.2);
        manager.SaveProfile(profile);

        await manager.ApplyProfileAsync(profile);

        // El defecto anterior: solo se guardaba el id y el motor no cambiaba.
        Assert.Equal("voz-elegida", engine.CurrentVoiceId);
        Assert.Equal(1.4, engine.Rate);
        Assert.Equal(0.6, engine.Volume);
        Assert.Equal(1.2, engine.Pitch);
        Assert.Equal("voz-elegida", manager.DefaultVoiceId);
        Assert.Contains("voz-elegida", engine.SelectedVoices);
    }

    [Fact]
    public async Task VoiceManager_ApplyProfileUnknownEngineThrowsWithoutPersisting()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        manager.SaveProfile(new VoiceProfile("p1", "Principal", "voz", "motor-ausente", 1.0, 1.0, 1.0));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            manager.ApplyProfileAsync(manager.GetProfiles().Single()));

        Assert.Null(manager.GetActiveProfile());
        Assert.Null(manager.DefaultVoiceId);
    }

    [Fact]
    public async Task VoiceManager_ApplyProfileInvalidDataIsRejected()
    {
        using var store = new LocalStore(TempFile(".db"));
        var engine = new FakeEngine("local", false, true);
        var manager = new VoiceManager(store);
        manager.RegisterEngine(engine);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            manager.ApplyProfileAsync(new VoiceProfile("p1", "Principal", "voz", "local", 9.0, 1.0, 1.0)));

        Assert.Null(engine.CurrentVoiceId);
        Assert.Null(manager.GetActiveProfile());
    }

    [Fact]
    public async Task VoiceManager_ApplyProfileWithMissingVoiceThrowsWithoutPersisting()
    {
        using var store = new LocalStore(TempFile(".db"));
        var engine = new FakeEngine("local", false, true);
        var manager = new VoiceManager(store);
        manager.RegisterEngine(engine);
        var profile = new VoiceProfile("p1", "Principal", "voz-que-no-existe", "local", 1.0, 1.0, 1.0);
        manager.SaveProfile(profile);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            manager.ApplyProfileAsync(profile));

        // Ni el motor ni el almacén deben quedar tocados por una voz ausente.
        Assert.Null(engine.CurrentVoiceId);
        Assert.Null(manager.GetActiveProfile());
        Assert.Null(manager.DefaultVoiceId);
    }

    [Fact]
    public async Task VoiceManager_ApplyProfileWithUnverifiedVoiceThrowsWithoutPersisting()
    {
        using var store = new LocalStore(TempFile(".db"));
        var engine = new FakeEngine("local", false, false,
            voices: new[]
            {
                new SpeechVoice("voz-red", "Red", "es-ES", "Red", false,
                    EngineId: "local", IsInstalled: true, IsDownloaded: false, RequiresInternet: true)
            });
        var manager = new VoiceManager(store);
        manager.RegisterEngine(engine);
        var profile = new VoiceProfile("p1", "Principal", "voz-red", "local", 1.0, 1.0, 1.0);
        manager.SaveProfile(profile);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            manager.ApplyProfileAsync(profile));

        Assert.Null(engine.CurrentVoiceId);
        Assert.Null(manager.GetActiveProfile());
        Assert.Null(manager.DefaultVoiceId);
    }

    [Fact]
    public async Task VoiceManager_ProbeTimeoutIsUnknownNotVerificationFailed()
    {
        using var store = new LocalStore(TempFile(".db"));
        var engine = new FakeEngine("local", false, true,
            synthesisDelay: TimeSpan.FromSeconds(5));
        var manager = new VoiceManager(store) { ProbeTimeout = TimeSpan.FromMilliseconds(100) };
        manager.RegisterEngine(engine);

        var voices = await manager.GetVoicesAsync();

        var voice = Assert.Single(voices);
        Assert.Equal(VoiceAvailabilityState.Unknown, voice.State);
        Assert.False(voice.IsAvailableOffline);
    }

    [Theory]
    [InlineData(double.NaN, 1.0, 1.0)]
    [InlineData(1.0, double.NaN, 1.0)]
    [InlineData(1.0, 1.0, double.NaN)]
    public void VoiceManager_SaveProfileRejectsNonFiniteParameters(double rate, double volume, double pitch)
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);

        Assert.Throws<ArgumentException>(() =>
            manager.SaveProfile(new VoiceProfile("p1", "Principal", "voz", "local", rate, volume, pitch)));
        Assert.Empty(manager.GetProfiles());
    }

    [Fact]
    public void LocalStore_CorruptDatabaseIsQuarantinedAndRecreated()
    {
        var path = TempFile(".db");
        var directory = Path.GetDirectoryName(path)!;
        var name = Path.GetFileName(path);
        try
        {
            File.WriteAllText(path, "esto no es una base de datos SQLite en absoluto");

            using var store = new LocalStore(path);
            store.SetSetting("clave", 42);

            Assert.Equal(42, store.GetSetting<int>("clave"));
            Assert.NotEmpty(Directory.GetFiles(directory, name + ".corrupt-*"));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(path)) File.Delete(path);
            foreach (var quarantined in Directory.GetFiles(directory, name + ".corrupt-*"))
                File.Delete(quarantined);
        }
    }

    [Fact]
    public void LocalStore_SchemaVersionIsStampedAndReopenPreservesData()
    {
        var path = TempFile(".db");
        try
        {
            using (var store = new LocalStore(path))
            {
                store.SetSetting("clave", "valor");
                store.SaveProfile(new VoiceProfile("p1", "Principal", "v-local", "local", 1.0, 1.0, 1.0));
            }

            using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA user_version;";
                Assert.Equal(LocalStore.CurrentSchemaVersion, Convert.ToInt32(command.ExecuteScalar()));
            }

            // Reabrir ejecuta el versionado otra vez: debe ser idempotente.
            using var reopened = new LocalStore(path);
            Assert.Equal("valor", reopened.GetSetting<string>("clave"));
            Assert.Single(reopened.GetProfiles());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void LocalStore_GetProfilesSkipsCorruptRows()
    {
        var path = TempFile(".db");
        try
        {
            using (var store = new LocalStore(path))
            {
                store.SaveProfile(new VoiceProfile("p1", "Principal", "v-local", "local", 1.0, 1.0, 1.0));

                using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}");
                connection.Open();
                using var command = connection.CreateCommand();
                // Rate no numérico en una columna REAL: SQLite lo guarda como
                // texto (y GetDouble devolvería 0 en silencio): esa fila debe
                // descartarse sin afectar a las demás.
                command.CommandText =
                    "INSERT INTO VoiceProfiles(Id, Name, VoiceId, EngineId, Rate, Volume, Pitch) " +
                    "VALUES('bad', 'Malo', 'v', 'local', 'no-es-un-numero', 1.0, 1.0);";
                command.ExecuteNonQuery();
            }

            var sink = new RecordingSink();
            using var reopened = new LocalStore(path, sink);
            var profiles = reopened.GetProfiles();
            Assert.Single(profiles);
            Assert.Equal("p1", profiles[0].Id);
            Assert.Contains(sink.Entries,
                e => e.Level == DiagnosticLevel.Warning && e.Message.Contains("descartada"));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task DocumentImporter_CancellationDuringExtractionStopsWork()
    {
        // Cancelación a mitad de la extracción RTF (no antes de empezar): el
        // token debe llegar al bucle del extractor y detener el trabajo, no
        // solo cancelar la espera del llamador.
        var path = TempFile(".rtf");
        try
        {
            await File.WriteAllTextAsync(path,
                "{\\rtf1\\ansi " + new string('a', 20_000_000) + "}");

            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                DocumentImporter.ImportAsync(path, cts.Token));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void LocalStore_GetProfilesSkipsOutOfRangeRows()
    {
        var path = TempFile(".db");
        try
        {
            using (var store = new LocalStore(path))
            {
                store.SaveProfile(new VoiceProfile("p1", "Principal", "v-local", "local", 1.0, 1.0, 1.0));

                using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}");
                connection.Open();
                using var command = connection.CreateCommand();
                // Rate=999 es un double válido pero inaplicable: debe descartarse
                // igual que una fila con tipos corruptos.
                command.CommandText =
                    "INSERT INTO VoiceProfiles(Id, Name, VoiceId, EngineId, Rate, Volume, Pitch) " +
                    "VALUES('bad', 'Malo', 'v', 'local', 999.0, 1.0, 1.0);";
                command.ExecuteNonQuery();
            }

            using var reopened = new LocalStore(path);
            var profiles = reopened.GetProfiles();
            Assert.Single(profiles);
            Assert.Equal("p1", profiles[0].Id);

            // El perfil inválido no se puede duplicar porque nunca se ofrece.
            using var managerStore = new LocalStore(path);
            Assert.Null(new VoiceManager(managerStore).DuplicateProfile("bad"));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void VoiceManager_SaveProfileRejectsIncompleteData()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);

        Assert.Throws<ArgumentException>(() =>
            manager.SaveProfile(new VoiceProfile("p1", "Principal", "", "local", 1.0, 1.0, 1.0)));
        Assert.Empty(manager.GetProfiles());
    }

    [Fact]
    public void VoiceManager_DeleteProfileRemovesItAndClearsActive()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        manager.SaveProfile(new VoiceProfile("p1", "Principal", "voz", "local", 1.0, 1.0, 1.0));
        manager.SaveProfile(new VoiceProfile("p2", "Secundario", "voz2", "local", 1.0, 1.0, 1.0));
        store.SetSetting("ActiveProfileId", "p1");

        Assert.True(manager.DeleteProfile("p1"));
        Assert.False(manager.DeleteProfile("p1"));

        Assert.Single(manager.GetProfiles());
        Assert.Null(manager.GetActiveProfile());
    }

    [Fact]
    public void VoiceManager_DuplicateProfileCreatesIndependentCopy()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        manager.SaveProfile(new VoiceProfile("p1", "Principal", "voz", "local", 1.2, 0.8, 1.1));

        var copy = manager.DuplicateProfile("p1");

        Assert.NotNull(copy);
        Assert.NotEqual("p1", copy!.Id);
        Assert.Equal("Principal (copia)", copy.Name);
        Assert.Equal("voz", copy.VoiceId);
        Assert.Equal(2, manager.GetProfiles().Count);
        Assert.Null(manager.DuplicateProfile("inexistente"));
    }

    [Fact]
    public void VoiceManager_ProfilesSurviveStoreReopen()
    {
        var path = TempFile(".db");
        using (var store = new LocalStore(path))
        {
            new VoiceManager(store).SaveProfile(
                new VoiceProfile("p1", "Principal", "voz", "local", 1.1, 0.9, 1.0));
        }

        using var reopened = new LocalStore(path);
        var profile = Assert.Single(new VoiceManager(reopened).GetProfiles());
        Assert.Equal("Principal", profile.Name);
        Assert.Equal(1.1, profile.Rate);
    }

    // ---- PROMPT 02: registro, descubrimiento, verificación y selección ----

    [Fact]
    public void RegisterEngine_IsIdempotentAndEnsuresEngines()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        Assert.False(manager.HasEngines);
        Assert.Equal(0, manager.EngineCount);

        var engine = new FakeEngine("local", false, true);
        Assert.True(manager.RegisterEngine(engine));
        Assert.False(manager.RegisterEngine(engine));
        Assert.Single(manager.RegisteredEngineIds);
        manager.EnsureHasEngines();
    }

    [Fact]
    public void EnsureHasEngines_WithoutEngines_ReportsAndThrows()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        var errors = new List<string>();
        manager.ErrorOccurred += (_, e) => errors.Add(e.Message);

        var error = Assert.Throws<NotSupportedException>(() => manager.EnsureHasEngines());
        Assert.Contains("No hay motores", error.Message, StringComparison.Ordinal);
        Assert.Contains(errors, m => m.Contains("No hay motores", StringComparison.Ordinal));
    }

    [Fact]
    public void RegisterEngines_SkipsInvalidEngineAndRegistersValidOnes()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        var errors = new List<string>();
        manager.ErrorOccurred += (_, e) => errors.Add(e.Message);

        var registered = manager.RegisterEngines(new ISpeechEngine[] { null!, new FakeEngine("local", false, true) });

        Assert.Equal(1, registered);
        Assert.True(manager.HasEngines);
        Assert.Contains(errors, m => m.Contains("No se pudo registrar", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RegisterEngine_ReplacingInstanceInvalidatesVerificationCache()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        var first = new FakeEngine("local", false, true);
        manager.RegisterEngine(first);
        await manager.GetVoicesAsync();
        Assert.Equal(1, first.SynthesisCalls);

        var second = new FakeEngine("local", false, true);
        manager.RegisterEngine(second);
        await manager.GetVoicesAsync();

        // La nueva instancia debe verificar sus propias voces: no hereda el caché.
        Assert.Equal(1, second.SynthesisCalls);
        Assert.Equal(1, second.EnumerationCalls);
    }

    [Fact]
    public async Task GetVoicesAsync_DeduplicatesSameVoiceAcrossEngines()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        var voice = new SpeechVoice("comun", "Común", "es-ES", "Común", true, EngineId: "a");
        manager.RegisterEngine(new FakeEngine("a", false, true, voices: new[] { voice }));
        manager.RegisterEngine(new FakeEngine("b", false, true, voices: new[] { voice with { EngineId = "b" } }));

        var voices = await manager.GetVoicesAsync();

        Assert.Single(voices);
        Assert.Equal("comun", voices[0].Voice.Id);
    }

    [Fact]
    public async Task GetVoicesAsync_ExposesPlatformStateAndMetadata()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        manager.RegisterEngine(new FakeEngine("local", false, true));

        var voice = Assert.Single(await manager.GetVoicesAsync());

        Assert.Equal("Prueba", voice.Platform);
        Assert.Equal(VoiceAvailabilityState.VerifiedOffline, voice.State);
        Assert.Equal(true, voice.IsInstalled);
        Assert.Equal(true, voice.IsDownloaded);
        Assert.Equal(false, voice.RequiresInternet);
        Assert.True(voice.IsAvailableOffline);
    }

    [Fact]
    public async Task GetVoicesAsync_NoEngines_ReportsErrorAndReturnsEmpty()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        var errors = new List<string>();
        manager.ErrorOccurred += (_, e) => errors.Add(e.Message);

        var voices = await manager.GetVoicesAsync();

        Assert.Empty(voices);
        Assert.Contains(errors, m => m.Contains("No hay motores", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SelectDefaultAsync_AppliesAndPersistsSelection()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        var engine = new FakeEngine("local", false, true);
        manager.RegisterEngine(engine);
        await manager.GetVoicesAsync();

        await manager.SelectDefaultAsync("v-local");

        Assert.Equal("v-local", engine.CurrentVoiceId);
        Assert.Equal("v-local", manager.DefaultVoiceId);
        Assert.Equal("v-local", store.GetSetting<string>("DefaultVoiceId"));
        Assert.Equal("local", store.GetSetting<string>("DefaultEngineId"));
    }

    [Fact]
    public async Task SelectionPersistsAcrossManagerInstances()
    {
        var path = TempFile(".db");
        using var store = new LocalStore(path);
        var manager = new VoiceManager(store);
        manager.RegisterEngine(new FakeEngine("local", false, true));
        await manager.GetVoicesAsync();
        await manager.SelectDefaultAsync("v-local");

        using var reopened = new LocalStore(path);
        Assert.Equal("v-local", new VoiceManager(reopened).DefaultVoiceId);
    }

    [Fact]
    public async Task VerificationCache_ExpiresWithInjectedClock()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store, clock);
        var engine = new FakeEngine("local", false, true);
        manager.RegisterEngine(engine);
        var voice = new SpeechVoice("x", "X", "es-ES", "X", true, EngineId: "local");

        Assert.True(await manager.IsAvailableOfflineAsync(voice, engine));
        clock.Advance(TimeSpan.FromMinutes(9));
        Assert.True(await manager.IsAvailableOfflineAsync(voice, engine));
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.True(await manager.IsAvailableOfflineAsync(voice, engine));

        // La tercera llamada cae fuera del TTL de 10 minutos y vuelve a sintetizar.
        Assert.Equal(2, engine.SynthesisCalls);
    }

    [Fact]
    public async Task VoiceManager_SerializesOverlappingProbesForSameEngine()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        var engine = new FakeEngine("local", false, true,
            synthesisDelay: TimeSpan.FromMilliseconds(120));
        manager.RegisterEngine(engine);
        var voice = new SpeechVoice("x", "X", "es-ES", "X", true, EngineId: "local");

        var results = await Task.WhenAll(
            manager.IsAvailableOfflineAsync(voice, engine),
            manager.IsAvailableOfflineAsync(voice, engine));

        Assert.All(results, result => Assert.True(result));
        Assert.Equal(1, engine.MaxConcurrentSynthesis);
        // La segunda espera a la primera y reutiliza su resultado cacheado.
        Assert.Equal(1, engine.SynthesisCalls);
    }

    [Fact]
    public async Task SelectVoice_WaitsForOngoingVerification()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        var engine = new FakeEngine("local", false, true,
            synthesisDelay: TimeSpan.FromMilliseconds(150));
        manager.RegisterEngine(engine);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.OnSynthesisStarted = () => started.TrySetResult();
        var other = new SpeechVoice("otra", "Otra", "es-ES", "Otra", true, EngineId: "local");
        var availability = new VoiceAvailability(other, "local", true, "Prueba",
            VoiceAvailabilityState.VerifiedOffline, null, true, true, false);

        var voicesTask = manager.GetVoicesAsync();
        await started.Task;
        await manager.SelectAvailableAsync(availability, requireVerified: true, persist: false);

        var voices = await voicesTask;
        Assert.True(Assert.Single(voices).IsAvailableOffline);
        // La selección se aplica después de la prueba y de restaurar su estado;
        // sin la compuerta, la restauración posterior pisaría la voz elegida.
        Assert.Equal("otra", engine.CurrentVoiceId);
    }

    [Fact]
    public async Task SelectDefaultAsync_UnknownVoice_ThrowsInformativeError()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        manager.RegisterEngine(new FakeEngine("local", false, true));
        await manager.GetVoicesAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => manager.SelectDefaultAsync("voz-inexistente"));
        Assert.Contains("ya no está disponible", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SelectAvailableAsync_RemoteVoiceInOfflineMode_Throws()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        manager.RegisterEngine(new FakeEngine("remote", true, false));
        var remote = Assert.Single(await manager.GetVoicesAsync());

        Assert.Equal(VoiceAvailabilityState.RequiresInternet, remote.State);
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.SelectAvailableAsync(remote));
    }

    [Fact]
    public async Task Probe_CallerCancellation_Propagates()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        var engine = new FakeEngine("local", false, true);
        manager.RegisterEngine(engine);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var voice = new SpeechVoice("x", "X", "es-ES", "X", true, EngineId: "local");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => manager.IsAvailableOfflineAsync(voice, engine, cts.Token));
        Assert.Equal(0, engine.SynthesisCalls);
    }

    [Fact]
    public async Task Probe_Timeout_ReportsErrorAndIsNotCached()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store) { ProbeTimeout = TimeSpan.FromMilliseconds(40) };
        var engine = new FakeEngine("local", false, true);
        // La síntesis queda retenida hasta que la cancele el tiempo límite: con un
        // retardo fijo de 600 ms, una sobrecarga del host podía retrasar el
        // temporizador de 40 ms lo suficiente para que la síntesis terminase antes
        // y la prueba acusase un falso positivo (el audio de prueba no vacío se
        // considera plausible). La compuerta solo se libera por cancelación.
        engine.SynthesisGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.RegisterEngine(engine);
        var errors = new List<string>();
        manager.ErrorOccurred += (_, e) => errors.Add(e.Message);
        var voice = new SpeechVoice("x", "X", "es-ES", "X", true, EngineId: "local");

        Assert.False(await manager.IsAvailableOfflineAsync(voice, engine));
        Assert.False(await manager.IsAvailableOfflineAsync(voice, engine));

        Assert.Contains(errors, m => m.Contains("Tiempo de espera", StringComparison.Ordinal));
        Assert.Equal(2, engine.SynthesisCalls);
    }

    [Fact]
    public async Task Probe_SynthesisFailure_ReportsErrorAndIsNotCached()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        var engine = new FakeEngine("local", false, true,
            synthesisError: new InvalidOperationException("fallo de síntesis"));
        manager.RegisterEngine(engine);
        var errors = new List<string>();
        manager.ErrorOccurred += (_, e) => errors.Add(e.Message);
        var voice = new SpeechVoice("x", "X", "es-ES", "X", true, EngineId: "local");

        Assert.False(await manager.IsAvailableOfflineAsync(voice, engine));
        Assert.False(await manager.IsAvailableOfflineAsync(voice, engine));

        Assert.Contains(errors, m => m.Contains("No se pudo verificar la voz 'x'", StringComparison.Ordinal));
        Assert.DoesNotContain(errors, m => m.Contains("fallo de síntesis", StringComparison.Ordinal));
        Assert.Equal(2, engine.SynthesisCalls);
    }

    [Fact]
    public async Task Probe_InvalidAudio_IsNotMarkedOffline()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        manager.RegisterEngine(new FakeEngine("local", false, true, audioBytes: new byte[32]));

        var voice = Assert.Single(await manager.GetVoicesAsync());

        Assert.False(voice.IsAvailableOffline);
        Assert.Equal(VoiceAvailabilityState.VerificationFailed, voice.State);
        Assert.Contains("audio válido", voice.VerificationError!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Probe_ValidWav_IsMarkedOffline()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        manager.RegisterEngine(new FakeEngine("local", false, true, audioBytes: ValidWav()));

        var voice = Assert.Single(await manager.GetVoicesAsync());

        Assert.True(voice.IsAvailableOffline);
        Assert.Equal(VoiceAvailabilityState.VerifiedOffline, voice.State);
    }

    [Fact]
    public async Task Probe_RestoresFullEngineState()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        var engine = new FakeEngine("local", false, true);
        engine.SetRate(1.4);
        engine.SetVolume(0.6);
        engine.SetPitch(1.3);
        await engine.SelectVoiceAsync("voz-original");
        manager.RegisterEngine(engine);

        await manager.GetVoicesAsync();

        Assert.Equal("voz-original", engine.CurrentVoiceId);
        Assert.Equal(1.4, engine.Rate);
        Assert.Equal(0.6, engine.Volume);
        Assert.Equal(1.3, engine.Pitch);
        Assert.NotEmpty(engine.RestoredStates);
    }

    [Fact]
    public async Task Probe_WithoutStateKeeper_RestoresPreviousVoice()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        var inner = new FakeEngine("local", false, true);
        await inner.SelectVoiceAsync("voz-original");
        manager.RegisterEngine(new NoStateKeeperEngine(inner));

        var voices = await manager.GetVoicesAsync();

        Assert.True(Assert.Single(voices).IsAvailableOffline);
        Assert.Equal("voz-original", inner.CurrentVoiceId);
    }

    [Fact]
    public async Task GetVoicesAsync_EngineInitializationFailure_DoesNotAbortOthers()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        var errors = new List<string>();
        manager.ErrorOccurred += (_, e) => errors.Add(e.Message);
        manager.RegisterEngine(new FakeEngine("roto", false, true, failEnumeration: true));
        manager.RegisterEngine(new FakeEngine("local", false, true));

        var voices = await manager.GetVoicesAsync();

        Assert.Single(voices);
        Assert.Equal("local", voices[0].EngineId);
        Assert.Contains(errors, m => m.Contains("roto", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SelectDefaultAsync_ChangeVoice_UpdatesPersistedSelection()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        var engine = new FakeEngine("local", false, true, voices: new[]
        {
            new SpeechVoice("v1", "Uno", "es-ES", "Uno", true, EngineId: "local"),
            new SpeechVoice("v2", "Dos", "es-ES", "Dos", true, EngineId: "local")
        });
        manager.RegisterEngine(engine);
        await manager.GetVoicesAsync();

        await manager.SelectDefaultAsync("v1");
        await manager.SelectDefaultAsync("v2");

        Assert.Equal("v2", manager.DefaultVoiceId);
        Assert.Equal("v2", engine.CurrentVoiceId);
        Assert.Equal("v2", store.GetSetting<string>("DefaultVoiceId"));
    }

    [Fact]
    public async Task ClearDefaultVoice_RemovesPersistedSelection()
    {
        using var store = new LocalStore(TempFile(".db"));
        var manager = new VoiceManager(store);
        manager.RegisterEngine(new FakeEngine("local", false, true));
        await manager.GetVoicesAsync();
        await manager.SelectDefaultAsync("v-local");

        manager.ClearDefaultVoice();

        Assert.Null(manager.DefaultVoiceId);
        Assert.Null(store.GetSetting<string>("DefaultVoiceId"));
        Assert.Null(store.GetSetting<string>("DefaultEngineId"));
    }

    private static byte[] ValidWav(int samples = 16)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        var dataSize = samples * 2;
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataSize);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(8000);
        writer.Write(8000 * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataSize);
        for (var i = 0; i < samples; i++)
            writer.Write((short)(i % 2 == 0 ? 1000 : -1000));
        writer.Flush();
        return stream.ToArray();
    }

    private static byte[] CompressZlib(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
            zlib.Write(data);
        return output.ToArray();
    }

    private static string TempFile(string extension, string? content = null)
    {
        var path = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}{extension}");
        if (content is not null)
            File.WriteAllText(path, content);
        return path;
    }

    private static void CreateZip(string path, params (string Name, string Content)[] entries)
    {
        using var stream = File.Create(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var entry = zip.CreateEntry(name);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(content);
        }
    }

    private static void CreateEpub(string path, string xhtml) =>
        CreateZip(path,
            ("META-INF/container.xml",
                """<?xml version="1.0"?><container xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/content.opf"/></rootfiles></container>"""),
            ("OEBPS/content.opf",
                """<?xml version="1.0"?><package xmlns="http://www.idpf.org/2007/opf" version="2.0"><manifest><item id="c1" href="cap1.xhtml" media-type="application/xhtml+xml"/></manifest><spine><itemref idref="c1"/></spine></package>"""),
            ("OEBPS/cap1.xhtml", xhtml));

    private sealed class CyclicSetting
    {
        public CyclicSetting Self => this;
    }

    private sealed class RecordingSink : IDiagnosticsSink
    {
        public List<(DiagnosticLevel Level, string Category, string Message)> Entries { get; } = new();

        public void Log(DiagnosticLevel level, string category, string message, Exception? exception = null)
        {
            lock (Entries) Entries.Add((level, category, message));
        }
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public FakeTimeProvider(DateTimeOffset utcNow) => _utcNow = utcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow += delta;
    }

#pragma warning disable CS0067 // eventos exigidos por ISpeechEngine y no consumidos en la prueba
    private sealed class FakeEngine : ISpeechEngine, ISpeechEngineStateKeeper
    {
        private readonly bool _isOfflineVoice;
        private readonly bool _works;
        private readonly bool _duplicateVoice;
        private readonly bool _failEnumeration;
        private readonly IReadOnlyList<SpeechVoice>? _voices;
        private readonly Exception? _synthesisError;
        private readonly TimeSpan _synthesisDelay;
        private readonly byte[] _audioBytes;
        private int _activeSynthesis;

        public FakeEngine(string id, bool requiresInternet, bool isOfflineVoice, bool works = true,
            bool duplicateVoice = false, bool failEnumeration = false,
            IReadOnlyList<SpeechVoice>? voices = null, Exception? synthesisError = null,
            TimeSpan? synthesisDelay = null, byte[]? audioBytes = null)
        {
            Id = id;
            RequiresInternet = requiresInternet;
            _isOfflineVoice = isOfflineVoice;
            _works = works;
            _duplicateVoice = duplicateVoice;
            _failEnumeration = failEnumeration;
            _voices = voices;
            _synthesisError = synthesisError;
            _synthesisDelay = synthesisDelay ?? TimeSpan.Zero;
            _audioBytes = audioBytes ?? new byte[] { 1, 2, 3 };
        }

        public string Id { get; }
        public string DisplayName => Id;
        public string Platform => "Prueba";
        public bool RequiresInternet { get; }
        public string? CurrentVoiceId { get; private set; }
        public double Rate { get; private set; } = 1.0;
        public double Volume { get; private set; } = 1.0;
        public double Pitch { get; private set; } = 1.0;
        public int SynthesisCalls { get; private set; }
        public int MaxConcurrentSynthesis { get; private set; }
        public int EnumerationCalls { get; private set; }
        public List<string> SelectedVoices { get; } = new();
        public List<SpeechEngineState> RestoredStates { get; } = new();
        public Action? OnSynthesisStarted { get; set; }

        /// <summary>Si se fija, la síntesis espera a esta señal respetando el token (solo la cancelación la libera).</summary>
        public TaskCompletionSource? SynthesisGate { get; set; }

        public Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default)
        {
            EnumerationCalls++;
            if (_failEnumeration)
                throw new InvalidOperationException("El motor no se pudo inicializar.");
            var voice = new SpeechVoice($"v-{Id}", "Voz", "es-ES", "Voz de prueba", _isOfflineVoice,
                EngineId: Id, Platform: "Prueba", IsInstalled: true,
                IsDownloaded: _isOfflineVoice, RequiresInternet: !_isOfflineVoice);
            var list = _voices ?? new[] { voice };
            if (_duplicateVoice)
                list = list.Concat(list).ToArray();
            return Task.FromResult(list);
        }

        public Task SelectVoiceAsync(string voiceId, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            CurrentVoiceId = voiceId;
            SelectedVoices.Add(voiceId);
            return Task.CompletedTask;
        }

        public async Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            SynthesisCalls++;
            var active = Interlocked.Increment(ref _activeSynthesis);
            MaxConcurrentSynthesis = Math.Max(MaxConcurrentSynthesis, active);
            OnSynthesisStarted?.Invoke();
            try
            {
                if (_synthesisError is not null)
                    throw _synthesisError;
                if (SynthesisGate is not null)
                    await SynthesisGate.Task.WaitAsync(ct).ConfigureAwait(false);
                else if (_synthesisDelay > TimeSpan.Zero)
                    await Task.Delay(_synthesisDelay, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                return new MemoryStream(_works ? _audioBytes : Array.Empty<byte>());
            }
            finally
            {
                Interlocked.Decrement(ref _activeSynthesis);
            }
        }

        public Task SpeakAsync(SpeechRequest request, CancellationToken ct = default) => Task.CompletedTask;
        public void SetRate(double rate) => Rate = Math.Clamp(rate, 0.1, 5.0);
        public void SetVolume(double volume) => Volume = Math.Clamp(volume, 0, 1);
        public void SetPitch(double pitch) => Pitch = Math.Clamp(pitch, 0, 2);
        public void Stop() { }

        public SpeechEngineState CaptureState() => new(CurrentVoiceId, Rate, Volume, Pitch);

        public Task RestoreStateAsync(SpeechEngineState state, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            RestoredStates.Add(state);
            CurrentVoiceId = state.VoiceId;
            Rate = state.Rate;
            Volume = state.Volume;
            Pitch = state.Pitch;
            return Task.CompletedTask;
        }

        public event EventHandler<SpeechProgress>? ProgressChanged;
        public event EventHandler<SpeechError>? ErrorOccurred;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>Motor sin ISpeechEngineStateKeeper: ejerce la ruta de compatibilidad.</summary>
    private sealed class NoStateKeeperEngine : ISpeechEngine
    {
        private readonly FakeEngine _inner;
        public NoStateKeeperEngine(FakeEngine inner) => _inner = inner;
        public string Id => _inner.Id;
        public string DisplayName => _inner.DisplayName;
        public string Platform => _inner.Platform;
        public bool RequiresInternet => _inner.RequiresInternet;
        public string? CurrentVoiceId => _inner.CurrentVoiceId;
        public Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default) =>
            _inner.GetAvailableVoicesAsync(ct);
        public Task SelectVoiceAsync(string voiceId, CancellationToken ct = default) =>
            _inner.SelectVoiceAsync(voiceId, ct);
        public Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default) =>
            _inner.SynthesizeAsync(request, ct);
        public Task SpeakAsync(SpeechRequest request, CancellationToken ct = default) =>
            _inner.SpeakAsync(request, ct);
        public void SetRate(double rate) => _inner.SetRate(rate);
        public void SetVolume(double volume) => _inner.SetVolume(volume);
        public void SetPitch(double pitch) => _inner.SetPitch(pitch);
        public void Stop() => _inner.Stop();
        public event EventHandler<SpeechProgress>? ProgressChanged;
        public event EventHandler<SpeechError>? ErrorOccurred;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
#pragma warning restore CS0067
}
