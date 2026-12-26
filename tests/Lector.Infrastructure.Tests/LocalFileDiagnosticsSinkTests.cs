using System.Text.Json;
using Lector.Core.Abstractions;
using Lector.Infrastructure.Diagnostics;
using Lector.TestSupport;
using Xunit;

namespace Lector.Infrastructure.Tests;

public class LocalFileDiagnosticsSinkTests
{
    private const string DocumentSample = "texto-confidencial-de-un-documento";
    private const string SecretSample = "QUJDREVGR0hJSktMTU5PUFFSU1RVVldYWVphYmNkZWY=";

    [Fact]
    public void DisabledSink_WritesNothingAndDoesNotCreateDirectory()
    {
        using var temp = new TemporaryDirectory("lector-diag-off");
        var directory = temp.File("diagnostics");
        var sink = new LocalFileDiagnosticsSink(directory, enabled: false);

        sink.Log(DiagnosticLevel.Error, "Modulo", "fallo", new IOException("detalle"));

        Assert.False(sink.Enabled);
        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public void EnabledSink_WritesJsonEntryWithAllowedFieldsOnly()
    {
        using var temp = new TemporaryDirectory("lector-diag");
        var sink = new LocalFileDiagnosticsSink(temp.Path, enabled: true);

        sink.Log(DiagnosticLevel.Warning, "ModuloPrueba", "No se pudo abrir el recurso.",
            new InvalidDataException("cabecera no válida"));

        var line = Assert.Single(File.ReadAllLines(Path.Combine(temp.Path, "lector-diagnostics.log")));
        using var json = JsonDocument.Parse(line);
        var root = json.RootElement;
        Assert.True(root.TryGetProperty("ts", out var ts) &&
                    DateTime.TryParse(ts.GetString(), out _));
        Assert.Equal("Warning", root.GetProperty("level").GetString());
        Assert.Equal("ModuloPrueba", root.GetProperty("module").GetString());
        Assert.Equal("No se pudo abrir el recurso.", root.GetProperty("message").GetString());
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("platform").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("version").GetString()));
        var exception = root.GetProperty("exception");
        Assert.Equal(typeof(InvalidDataException).FullName, exception.GetProperty("type").GetString());
        Assert.Equal("cabecera no válida", exception.GetProperty("message").GetString());
        Assert.DoesNotContain(DocumentSample, line, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretSample, line, StringComparison.Ordinal);
    }

    [Fact]
    public void SensitivePathsKeysAndControlCharactersAreRedacted()
    {
        using var temp = new TemporaryDirectory("lector-diag-redact");
        var sink = new LocalFileDiagnosticsSink(temp.Path, enabled: true);
        var hexKey = new string('a', 64);

        sink.Log(DiagnosticLevel.Error, @"C:\Users\ana\private.key",
            $"fallo en C:\\Usuarios\\ana\\secreto.key\tcon {hexKey} y {SecretSample}\r\n" +
            @"UNC \\servidor\recurso\archivo.txt y /home/ana/documento.txt",
            new IOException(@"detalle en C:\Usuarios\ana\base.db y /home/ana/nota.txt"));

        var line = Assert.Single(File.ReadAllLines(Path.Combine(temp.Path, "lector-diagnostics.log")));
        Assert.DoesNotContain("Usuarios", line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("servidor", line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/home/ana", line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secreto.key", line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(hexKey, line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(SecretSample, line, StringComparison.Ordinal);
        Assert.Contains("[ruta]", line, StringComparison.Ordinal);
        Assert.Contains("[dato]", line, StringComparison.Ordinal);

        using var json = JsonDocument.Parse(line);
        Assert.Equal("[ruta]", json.RootElement.GetProperty("module").GetString());
        Assert.DoesNotContain("\t", json.RootElement.GetProperty("message").GetString()!);
    }

    [Fact]
    public void Rotation_KeepsAtMostConfiguredFilesAndEachUnderTheByteLimit()
    {
        using var temp = new TemporaryDirectory("lector-diag-rotate");
        var sink = new LocalFileDiagnosticsSink(temp.Path, enabled: true,
            maxFileBytes: 700, maxFiles: 3);
        var message = new string('x', 200);

        for (var i = 0; i < 30; i++)
            sink.Log(DiagnosticLevel.Information, "Rotacion", $"entrada {i}: {message}");

        var files = Directory.GetFiles(temp.Path, "lector-diagnostics*.log");
        Assert.Equal(3, files.Length);
        Assert.True(File.Exists(Path.Combine(temp.Path, "lector-diagnostics.log")));
        Assert.True(File.Exists(Path.Combine(temp.Path, "lector-diagnostics.1.log")));
        Assert.True(File.Exists(Path.Combine(temp.Path, "lector-diagnostics.2.log")));
        Assert.False(File.Exists(Path.Combine(temp.Path, "lector-diagnostics.3.log")));
        Assert.All(files, file => Assert.InRange(new FileInfo(file).Length, 1, 700));
        Assert.All(files.SelectMany(File.ReadAllLines), line => JsonDocument.Parse(line).Dispose());
    }

    [Fact]
    public void LoggingFailure_IsContainedAndDoesNotThrow()
    {
        using var temp = new TemporaryDirectory("lector-diag-error");
        // La ruta "directorio" es un archivo: no se puede crear la carpeta de logs.
        var notADirectory = temp.WriteFile("no-es-carpeta", "contenido");
        var sink = new LocalFileDiagnosticsSink(notADirectory, enabled: true);

        sink.Log(DiagnosticLevel.Error, "Modulo", "mensaje");

        Assert.Equal("contenido", File.ReadAllText(notADirectory));
    }

    [Fact]
    public void ConcurrentWrites_ProduceCompleteJsonLines()
    {
        using var temp = new TemporaryDirectory("lector-diag-concurrent");
        var sink = new LocalFileDiagnosticsSink(temp.Path, enabled: true);

        Parallel.For(0, 50, i =>
            sink.Log(DiagnosticLevel.Information, "Paralelo", $"evento {i}"));

        var path = Path.Combine(temp.Path, "lector-diagnostics.log");
        var lines = File.ReadAllLines(path);
        Assert.Equal(50, lines.Length);
        Assert.All(lines, line => JsonDocument.Parse(line).Dispose());
    }
}
