using System.Text;
using Lector.Core.IO;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// Guardado atómico de texto sobre el sistema de archivos real: el destino
/// nunca queda a medias y no se acumulan temporales.
/// </summary>
public class AtomicFileTests
{
    [Fact]
    public async Task WritesNewFileAndReplacesExistingContent()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "salida.txt");

        await AtomicFile.WriteAllTextAsync(path, "primera");
        Assert.Equal("primera", await File.ReadAllTextAsync(path));

        await AtomicFile.WriteAllTextAsync(path, "segunda");
        Assert.Equal("segunda", await File.ReadAllTextAsync(path));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp-*"));
    }

    [Fact]
    public async Task CreatesMissingDirectory()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "sub", "dir", "salida.txt");

        await AtomicFile.WriteAllTextAsync(path, "hola");

        Assert.Equal("hola", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task UsesUtf8WithoutBomByDefault()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "salida.txt");

        await AtomicFile.WriteAllTextAsync(path, "áéí");

        var bytes = await File.ReadAllBytesAsync(path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Equal("áéí", Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public async Task FailedWriteKeepsDestinationUntouchedAndRemovesTemporary()
    {
        using var temp = new TempDirectory();
        // El destino es un directorio: el rename final no puede sustituirlo.
        var directoryAsTarget = Path.Combine(temp.Path, "destino");
        Directory.CreateDirectory(directoryAsTarget);

        await Assert.ThrowsAnyAsync<Exception>(() =>
            AtomicFile.WriteAllTextAsync(directoryAsTarget, "contenido"));

        Assert.True(Directory.Exists(directoryAsTarget));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp-*"));
    }

    [Fact]
    public async Task CancellationLeavesNoTemporaryFile()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "salida.txt");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AtomicFile.WriteAllTextAsync(path, new string('a', 100_000), ct: cts.Token));

        Assert.False(File.Exists(path));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp-*"));
    }

    [Fact]
    public async Task ConcurrentWritersLeaveOneCompleteFile()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "salida.txt");
        var contents = Enumerable.Range(0, 8)
            .Select(i => new string((char)('a' + i), 2_000))
            .ToArray();

        await Task.WhenAll(contents.Select(text => Task.Run(() =>
            AtomicFile.WriteAllTextAsync(path, text))));

        var final = await File.ReadAllTextAsync(path);
        Assert.Contains(final, contents);
        Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp-*"));
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"lector-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
