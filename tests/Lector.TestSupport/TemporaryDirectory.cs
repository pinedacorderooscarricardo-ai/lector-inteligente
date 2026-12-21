namespace Lector.TestSupport;

/// <summary>
/// Directorio temporal aislado por prueba. Cada instancia usa un nombre único
/// (nunca comparte estado con otra prueba que se ejecute en paralelo) y se
/// elimina al disponerse; si Windows aún retiene un descriptor, la eliminación
/// se reintenta sin convertir un fallo de limpieza en un fallo de la prueba.
/// </summary>
public sealed class TemporaryDirectory : IDisposable
{
    public TemporaryDirectory(string prefix = "lector")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string name) =>
        System.IO.Path.Combine(Path, name ?? throw new ArgumentNullException(nameof(name)));

    public string WriteFile(string name, byte[] content)
    {
        var path = File(name);
        System.IO.File.WriteAllBytes(path, content);
        return path;
    }

    public string WriteFile(string name, string content) =>
        WriteFile(name, System.Text.Encoding.UTF8.GetBytes(content));

    public void Dispose()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (Directory.Exists(Path))
                    Directory.Delete(Path, recursive: true);
                return;
            }
            catch (IOException)
            {
                // Un descriptor aún abierto por el motor bajo prueba: reintentar.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
