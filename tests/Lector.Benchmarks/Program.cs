using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Lector.Core.Abstractions;
using Lector.Core.CodeAnalysis;
using Lector.Core.Configuration;
using Lector.Core.EmojiProcessing;
using Lector.Core.NumberProcessing;
using Lector.Core.Reading;
using Lector.Core.Speech;
using Lector.Core.SymbolProcessing;
using Lector.Core.TextProcessing;
using Lector.Infrastructure.Documents;
using Lector.Shared.Enums;
using Lector.Shared.Models;

namespace Lector.Benchmarks;

/// <summary>
/// Banco de rendimiento reproducible del procesamiento de lectura. Mide, por
/// operación, el tiempo medio y los bytes asignados (no solo el reloj): una
/// optimización solo se declara mejora si ambos se comparan antes y después con
/// el mismo arnés, la misma máquina y la misma compilación Release.
/// </summary>
internal static class Program
{
    private static readonly List<string> Rows = new();
    private static bool _quick;

    private static int Main(string[] args)
    {
        _quick = args.Contains("--quick");
        var outPath = ValueOf(args, "--out");

        var header = new StringBuilder();
        header.AppendLine($"# Lector Inteligente · banco de rendimiento ({DateTimeOffset.Now:yyyy-MM-dd HH:mm})");
        header.AppendLine();
        header.AppendLine($"- Runtime: {RuntimeInformation.FrameworkDescription}");
        header.AppendLine($"- Sistema: {RuntimeInformation.OSDescription} ({RuntimeInformation.ProcessArchitecture})");
        header.AppendLine($"- Procesadores lógicos: {Environment.ProcessorCount}");
        header.AppendLine($"- GC: {(System.Runtime.GCSettings.IsServerGC ? "servidor" : "estación")}, proceso {(Environment.Is64BitProcess ? "64 bits" : "32 bits")}");
#if DEBUG
        header.AppendLine("- AVISO: compilación Debug; las cifras solo son comparables en Release (`-c Release`).");
#endif
        header.AppendLine();
        header.AppendLine("| Grupo | Prueba | Caracteres | Iteraciones | Media (ms) | Asignado (KB/op) |");
        header.AppendLine("|---|---|---:|---:|---:|---:|");

        var prose2K = Prose(2_000);
        var prose100K = Prose(100_000);
        var prose1M = Prose(1_000_000);
        var numbers100K = NumbersHeavy(100_000);
        var emoji100K = EmojiHeavy(100_000);
        var whitespace100K = WhitespaceHeavy(100_000);
        var code100K = Code(100_000);

        var textOptions = new TextProcessingOptions();
        var verbatimOptions = textOptions with { SymbolMode = SymbolMode.Verbatim };
        var textProcessor = new TextProcessor();
        var emojiProcessor = new EmojiProcessor();
        var numberProcessor = new NumberProcessor();
        var symbolProcessor = new SymbolProcessor();
        var segmenter = new LinguisticSegmenter();

        // ---- Procesamiento completo ----
        Add("Texto", "TextProcessor.Process · 2 KB", prose2K.Length,
            () => textProcessor.Process(prose2K, textOptions), 100);
        Add("Texto", "TextProcessor.Process · 100 KB", prose100K.Length,
            () => textProcessor.Process(prose100K, textOptions), 20);
        Add("Texto", "TextProcessor.Process · 1 MB", prose1M.Length,
            () => textProcessor.Process(prose1M, textOptions), 5);
        Add("Texto", "TextProcessor.Process · 1 MB · símbolos Verbatim", prose1M.Length,
            () => textProcessor.Process(prose1M, verbatimOptions), 5);

        // ---- Etapas individuales sobre 1 MB de prosa ----
        Add("Etapa", "EmojiProcessor · 1 MB", prose1M.Length,
            () => emojiProcessor.Process(prose1M), 5);
        Add("Etapa", "NumberProcessor · 1 MB", prose1M.Length,
            () => numberProcessor.Process(prose1M), 5);
        Add("Etapa", "SymbolProcessor · 1 MB · Interpret", prose1M.Length,
            () => symbolProcessor.Process(prose1M), 5);
        Add("Etapa", "SymbolProcessor · 1 MB · Verbatim", prose1M.Length,
            () => symbolProcessor.Process(prose1M,
                new SymbolProcessingOptions { Mode = SymbolMode.Verbatim }), 5);
        Add("Etapa", "TextNormalization.CollapseWhitespace · 1 MB", prose1M.Length,
            () => TextNormalization.CollapseWhitespace(prose1M), 20);

        // ---- Casos con contenido transformable ----
        Add("Números", "TextProcessor.Process · 100 KB", numbers100K.Length,
            () => textProcessor.Process(numbers100K, textOptions), 10);
        Add("Números", "NumberProcessor · 100 KB", numbers100K.Length,
            () => numberProcessor.Process(numbers100K), 10);
        // Diagnóstico: con Verbatim el regex de tokens sigue recorriendo el texto
        // pero ninguna coincidencia se transforma; separa el coste del escaneo
        // del de la conversión a palabras.
        Add("Números", "NumberProcessor · 100 KB · Verbatim", numbers100K.Length,
            () => numberProcessor.Process(numbers100K,
                new NumberProcessingOptions { Mode = NumberMode.Verbatim }), 10);
        Add("Números", "SpanishNumberConverter.Convert · 1.234.567", 7,
            () => SpanishNumberConverter.Convert(1_234_567), 2_000);
        // Diagnóstico del pipeline completo sobre el mismo texto: cada etapa por
        // separado y en su orden. «tras números» es la salida de NumberProcessor;
        // el «%» de «12,5 %» queda suelto (no va pegado a un dígito) y basta ese
        // único símbolo del catálogo para que SymbolProcessor no pueda usar su
        // ruta rápida.
        Add("Números", "EmojiProcessor · 100 KB", numbers100K.Length,
            () => emojiProcessor.Process(numbers100K), 10);
        var spokenNumbers = numberProcessor.Process(numbers100K);
        Add("Números", "SymbolProcessor · tras números 100 KB", spokenNumbers.Length,
            () => symbolProcessor.Process(spokenNumbers), 3);
        var verbatimTextOptions = textOptions with { SymbolMode = SymbolMode.Verbatim };
        Add("Números", "TextProcessor.Process · 100 KB · símbolos Verbatim", numbers100K.Length,
            () => textProcessor.Process(numbers100K, verbatimTextOptions), 10);
        Add("Emojis", "TextProcessor.Process · 100 KB", emoji100K.Length,
            () => textProcessor.Process(emoji100K, textOptions), 10);
        Add("Emojis", "EmojiProcessor · 100 KB", emoji100K.Length,
            () => emojiProcessor.Process(emoji100K), 10);
        Add("Espacios", "TextProcessor.Process · 100 KB", whitespace100K.Length,
            () => textProcessor.Process(whitespace100K, textOptions), 10);
        Add("Espacios", "TextNormalization.CollapseWhitespace · 100 KB", whitespace100K.Length,
            () => TextNormalization.CollapseWhitespace(whitespace100K), 50);

        // ---- Segmentación ----
        Add("Segmentación", "LinguisticSegmenter.Segment · 1 MB · max 900", prose1M.Length,
            () => segmenter.Segment(prose1M, 900), 5);
        Add("Segmentación", "LinguisticSegmenter.Segment · código 100 KB · max 900", code100K.Length,
            () => segmenter.Segment(code100K, 900), 10);

        // ---- Análisis de código ----
        var codeOptions = new CodeReadingOptions { Culture = ProcessingCulture.Spanish };
        Add("Código", "CodeReadingEngine.Read · 100 KB · sin caché", code100K.Length,
            () => new CodeReadingEngine().Read(code100K, codeOptions), 3);
        var cachedEngine = new CodeReadingEngine();
        cachedEngine.Read(code100K, codeOptions);
        Add("Código", "CodeReadingEngine.Read · 100 KB · acierto de caché", code100K.Length,
            () => cachedEngine.Read(code100K, codeOptions), 30);

        // ---- Detección de lenguaje (coste fijo de cada Prepare en modo automático) ----
        // La muestra está acotada a 32 KB más la cola: el coste no crece con el
        // documento, pero se paga íntegro en cada lectura.
        Add("Detección", "LanguageDetector.DetectDetailed · prosa 100 KB", prose100K.Length,
            () => LanguageDetector.DetectDetailed(prose100K), 10);
        Add("Detección", "LanguageDetector.LooksLikeCode · prosa 100 KB", prose100K.Length,
            () => LanguageDetector.LooksLikeCode(prose100K), 10);

        // ---- Lectura completa (coordinador) ----
        var coordinator = new ReadingCoordinator(textProcessor,
            new CodeReadingEngine(), new NullPlaybackEngine());
        Add("Lectura", "ReadingCoordinator.Prepare · texto 100 KB", prose100K.Length,
            () => coordinator.Prepare(new ReadingRequest(prose100K)), 10);
        Add("Lectura", "ReadingCoordinator.Prepare · código 100 KB", code100K.Length,
            () => coordinator.Prepare(new ReadingRequest(code100K, ReadingInputKind.Code)), 3);

        // ---- Importación de documentos ----
        var temp = Path.Combine(Path.GetTempPath(), $"lector-benchmarks-{Environment.ProcessId}");
        Directory.CreateDirectory(temp);
        try
        {
            var textPath = Path.Combine(temp, "documento.txt");
            File.WriteAllText(textPath, prose1M, new UTF8Encoding(false));
            var docxPath = Path.Combine(temp, "documento.docx");
            CreateDocx(docxPath, prose100K);

            Add("Importación", "DocumentImporter · TXT 1 MB", prose1M.Length,
                () => DocumentImporter.ImportAsync(textPath).GetAwaiter().GetResult(), 5);
            Add("Importación", "DocumentImporter · DOCX 100 KB", prose100K.Length,
                () => DocumentImporter.ImportAsync(docxPath).GetAwaiter().GetResult(), 5);
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch (IOException) { }
        }

        var report = header + string.Join(Environment.NewLine, Rows);
        Console.WriteLine(report);
        if (!string.IsNullOrWhiteSpace(outPath))
            File.WriteAllText(outPath, report, new UTF8Encoding(false));
        return 0;
    }

    private static void Add(string group, string name, int chars, Func<object?> action, int iterations)
    {
        if (_quick)
            iterations = Math.Max(1, iterations / 4);

        var measurement = Measure(action, iterations);
        Rows.Add($"| {group} | {name} | {chars:N0} | {iterations} | {measurement.MeanMs:0.000} | {measurement.AllocatedKb:0.0} |");
    }

    private readonly record struct Measurement(double MeanMs, double AllocatedKb);

    /// <summary>
    /// Calienta (JIT y cachés internas), fuerza una recogida para partir de un
    /// estado estable y mide tiempo y asignaciones del hilo actual. La asignación
    /// es la del montón gestionado: los buffers nativos no se cuentan.
    /// </summary>
    private static Measurement Measure(Func<object?> action, int iterations)
    {
        var warmup = Math.Max(1, iterations / 5);
        for (var i = 0; i < warmup; i++)
            GC.KeepAlive(action());

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var before = GC.GetAllocatedBytesForCurrentThread();
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < iterations; i++)
            GC.KeepAlive(action());
        clock.Stop();
        var after = GC.GetAllocatedBytesForCurrentThread();

        return new Measurement(
            clock.Elapsed.TotalMilliseconds / iterations,
            (after - before) / 1024.0 / iterations);
    }

    private static string? ValueOf(string[] args, string option)
    {
        var index = Array.IndexOf(args, option);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    // ---- Corpus sintéticos deterministas ----

    private const string BaseParagraph =
        "La lectura en voz alta debe ser fluida y respetar la puntuación, sin dividir palabras ni introducir pausas artificiales. " +
        "El procesamiento lingüístico normaliza el texto, interpreta números y símbolos, y prepara fragmentos para el motor de síntesis. " +
        "Cada etapa conserva las posiciones originales para que la sincronización con el texto mostrado siga siendo exacta. " +
        "Un lector inteligente también interpreta código fuente. Reconoce declaraciones, condiciones y llamadas sin ejecutar jamás el código del usuario.";

    private static string Prose(int chars)
    {
        var sb = new StringBuilder(chars + BaseParagraph.Length * 2);
        while (sb.Length < chars)
            sb.Append(BaseParagraph).Append("\n\n");
        return sb.ToString(0, chars);
    }

    private static string NumbersHeavy(int chars)
    {
        const string sentence =
            "En 2026, el 12,5 % de las 1.000 personas pagó 99,90 euros por 3 libros y 2 revistas. ";
        var sb = new StringBuilder(chars + sentence.Length * 2);
        var index = 0;
        while (sb.Length < chars)
        {
            sb.Append(sentence);
            if (++index % 4 == 0)
                sb.Append(BaseParagraph).Append(' ');
        }
        return sb.ToString(0, chars);
    }

    private static string EmojiHeavy(int chars)
    {
        var emojis = new[] { "😀", "👍", "🔥", "❤️", "🎉", "👨‍👩‍👧‍👦", "🇪🇸" };
        var sb = new StringBuilder(chars + 256);
        var index = 0;
        while (sb.Length < chars)
        {
            sb.Append(BaseParagraph).Append(' ').Append(emojis[index++ % emojis.Length]).Append("\n\n");
        }
        return sb.ToString(0, chars);
    }

    private static string WhitespaceHeavy(int chars)
    {
        var source = Prose(chars);
        var sb = new StringBuilder(source.Length + 256);
        for (var i = 0; i < source.Length && sb.Length < chars; i++)
        {
            if (source[i] == ' ')
                sb.Append((i % 7) switch { 0 => "  ", 1 => "\t", 2 => " \n ", _ => " " });
            else
                sb.Append(source[i]);
        }
        return sb.ToString();
    }

    private static string Code(int chars)
    {
        const string snippet = """
            public sealed class ServicioDeLectura : IDisposable
            {
                private readonly Dictionary<string, int> _cache = new(StringComparer.Ordinal);

                public async Task<int> ProcesarAsync(string texto, CancellationToken ct = default)
                {
                    if (string.IsNullOrWhiteSpace(texto)) return 0;
                    var total = 0;
                    for (var i = 0; i < texto.Length; i++)
                    {
                        if (texto[i] == ' ') total++;
                    }
                    await Task.Yield();
                    return total;
                }

                public void Dispose() => _cache.Clear();
            }

            """;
        var sb = new StringBuilder(chars + snippet.Length * 2);
        while (sb.Length < chars)
            sb.Append(snippet).Append('\n');
        return sb.ToString(0, chars);
    }

    /// <summary>DOCX mínimo real (ZIP + WordprocessingML) para medir la extracción.</summary>
    private static void CreateDocx(string path, string text)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var entry = archive.CreateEntry("word/document.xml", CompressionLevel.Fastest);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                     "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>");
        foreach (var paragraph in text.Split('\n'))
        {
            writer.Write("<w:p><w:r><w:t xml:space=\"preserve\">");
            writer.Write(System.Security.SecurityElement.Escape(paragraph));
            writer.Write("</w:t></w:r></w:p>");
        }
        writer.Write("</w:body></w:document>");
    }

    /// <summary>Reproductor inerte: el coordinador de lectura no lo usa al preparar.</summary>
    private sealed class NullPlaybackEngine : ISpeechPlaybackEngine
    {
        public PlaybackState State => PlaybackState.Idle;

        public PlaybackStatus CurrentStatus =>
            new(PlaybackState.Idle, 0, 0, 0, string.Empty);

        public event EventHandler<PlaybackStatus>? StatusChanged { add { } remove { } }
        public event EventHandler<SpeechError>? ErrorOccurred { add { } remove { } }

        public Task PlayAsync(PlaybackRequest request, CancellationToken ct = default) => Task.CompletedTask;
        public Task PauseAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task ResumeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
