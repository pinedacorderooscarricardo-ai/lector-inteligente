using Lector.Presentation.Platform;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Storage;

namespace Lector.App.Platform;

/// <summary>Implementación MAUI del portapapeles para la capa de presentación.</summary>
public sealed class MauiClipboardService : IClipboardService
{
    public Task<string?> GetTextAsync() => Clipboard.Default.GetTextAsync();
}

/// <summary>Selector de archivos nativo; la presentación solo recibe la ruta.</summary>
public sealed class MauiFilePickerService : IFilePickerService
{
    // Copias temporales del selector: MAUI copia el content:// elegido a la caché
    // de la app y no la borra nunca. Se mueven aquí y se barren las antiguas.
    private const string ImportsFolder = "lector-imports";
    private static readonly TimeSpan ImportsMaxAge = TimeSpan.FromDays(1);

    public async Task<string?> PickFileAsync()
    {
        var result = await FilePicker.Default.PickAsync(new PickOptions
        {
            PickerTitle = "Selecciona un documento de texto o código"
        });
        if (result is null)
            return null;

        var path = result.FullPath;
        var cache = FileSystem.CacheDirectory;
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(cache) ||
            !IsUnderDirectory(path, cache))
            return path;

        try
        {
            var imports = Path.Combine(cache, ImportsFolder);
            Directory.CreateDirectory(imports);
            SweepOldImports(imports);

            var target = Path.Combine(imports, $"{Guid.NewGuid():N}{Path.GetExtension(path)}");
            File.Move(path, target, overwrite: false);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Si no se puede mover, la importación sigue funcionando con la ruta
            // original: la limpieza es deseable, no un requisito de lectura.
            return path;
        }
    }

    private static void SweepOldImports(string directory)
    {
        var cutoff = DateTime.UtcNow - ImportsMaxAge;
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                try
                {
                    var info = new FileInfo(file);
                    if (info.LastWriteTimeUtc < cutoff)
                        info.Delete();
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static bool IsUnderDirectory(string path, string directory)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) +
                       Path.DirectorySeparatorChar;
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}

/// <summary>Despacho al hilo de UI de MAUI con la misma semántica que usaba el ViewModel.</summary>
public sealed class MauiUiDispatcher : IUiDispatcher
{
    public bool IsMainThread => MainThread.IsMainThread;

    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (MainThread.IsMainThread)
            action();
        else
            MainThread.BeginInvokeOnMainThread(action);
    }
}
