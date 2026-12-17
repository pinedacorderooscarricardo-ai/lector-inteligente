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
    public async Task<string?> PickFileAsync()
    {
        var result = await FilePicker.Default.PickAsync(new PickOptions
        {
            PickerTitle = "Selecciona un documento de texto o código"
        });
        return result?.FullPath;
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
