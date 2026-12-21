using Lector.Core.Abstractions;
using Lector.Core.CodeAnalysis;
using Lector.Core.Reading;
using Lector.Core.TextProcessing;
using Lector.Infrastructure.Adapters;
using Lector.Infrastructure.Storage;
using Lector.Infrastructure.Voice;

namespace Lector.Infrastructure.Composition;

/// <summary>
/// Construcción del grafo estable compartido por la CLI y la aplicación MAUI. Los
/// motores de voz y la salida de audio son específicos de cada plataforma y se
/// inyectan desde fuera; aquí solo se cablean las piezas comunes para que ambos
/// puntos de composición no vuelvan a divergir.
/// </summary>
public static class LectorComposition
{
    public static ReadingCoordinator CreateReadingCoordinator(ISpeechPlaybackEngine playback)
    {
        ArgumentNullException.ThrowIfNull(playback);
        return new ReadingCoordinator(new TextProcessor(), new CodeReadingEngine(), playback);
    }

    public static VoiceCatalogAdapter CreateVoiceCatalog(LocalStore store, ISpeechEngine? engine = null,
        ISpeechEngineCoordinator? coordinator = null, IDiagnosticsSink? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(store);

        // La misma instancia que usa el reproductor: sin compartirla, la compuerta
        // del catálogo y la de la lectura serían independientes y no coordinarían.
        var catalog = new VoiceCatalogAdapter(new VoiceManager(store, coordinator: coordinator,
            diagnostics: diagnostics));
        if (engine is not null)
            catalog.RegisterEngines(new[] { engine });
        catalog.EnsureHasEngines();
        return catalog;
    }

    /// <summary>Grafo completo de la consola: almacén, voces, lectura e importación.</summary>
    public static LectorServices Create(string databasePath, ISpeechEngine engine,
        ISpeechPlaybackEngine playback, ISpeechEngineCoordinator? coordinator = null,
        IDiagnosticsSink? diagnostics = null, IStorageKeyProvider? keyProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(playback);

        var store = new LocalStore(databasePath, diagnostics, keyProvider);
        try
        {
            var catalog = CreateVoiceCatalog(store, engine, coordinator, diagnostics);
            return new LectorServices(store, catalog, CreateReadingCoordinator(playback),
                new DocumentImportAdapter(diagnostics));
        }
        catch
        {
            // Si la composición falla a mitad, el archivo SQLite no puede quedar abierto.
            store.Dispose();
            throw;
        }
    }
}

/// <summary>Servicios que posee el composition root de la consola.</summary>
public sealed class LectorServices : IDisposable
{
    public LectorServices(LocalStore store, IVoiceCatalog voiceCatalog,
        ReadingCoordinator reading, IDocumentImportService documents)
    {
        Store = store ?? throw new ArgumentNullException(nameof(store));
        VoiceCatalog = voiceCatalog ?? throw new ArgumentNullException(nameof(voiceCatalog));
        Reading = reading ?? throw new ArgumentNullException(nameof(reading));
        Documents = documents ?? throw new ArgumentNullException(nameof(documents));
    }

    public LocalStore Store { get; }
    public IVoiceCatalog VoiceCatalog { get; }
    public ReadingCoordinator Reading { get; }
    public IDocumentImportService Documents { get; }

    public void Dispose() => Store.Dispose();
}
