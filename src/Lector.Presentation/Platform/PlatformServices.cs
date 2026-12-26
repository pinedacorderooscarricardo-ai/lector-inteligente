namespace Lector.Presentation.Platform;

/// <summary>
/// Portapapeles del sistema. La presentación no conoce MAUI: la aplicación registra
/// la implementación nativa y las pruebas usan un fake síncrono.
/// </summary>
public interface IClipboardService
{
    Task<string?> GetTextAsync();

    Task SetTextAsync(string text);
}

/// <summary>Selector nativo de archivos; devuelve la ruta elegida o <c>null</c> si se cancela.</summary>
public interface IFilePickerService
{
    Task<string?> PickFileAsync();
}

/// <summary>
/// Afinidad de hilo de la interfaz. Separar la comprobación del despacho permite
/// probar el ViewModel sin un bucle de UI real.
/// </summary>
public interface IUiDispatcher
{
    bool IsMainThread { get; }

    void Post(Action action);
}
