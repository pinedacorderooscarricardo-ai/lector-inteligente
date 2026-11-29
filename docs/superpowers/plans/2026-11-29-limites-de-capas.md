# Corrección de límites de capas (ADR-0001) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** que `MainViewModel` y la CLI consuman solo contratos de `Lector.Core.Abstractions`, cumpliendo ADR-0001:31 y aplicando la verificación offline de voces también en consola.

**Architecture:** tres contratos de aplicación en Core (`IPreferencesStore`, `IVoiceCatalog`, `IDocumentImportService`), tres adaptadores delgados en Infrastructure, y dos records (`ImportedDocument`, `VoiceAvailability`) movidos a Shared para que Core pueda exponer los contratos sin depender de Infrastructure. Los composition roots (MAUI y CLI) construyen los adaptadores; el ViewModel ya no nombra tipos concretos de Infrastructure.

**Tech Stack:** C# / .NET 10 (`net10.0`), xUnit 2.8.2, SQLite local (`Microsoft.Data.Sqlite`), PowerShell `scripts/verificar.ps1`.

**Restricción de entorno:** trabajar sobre el árbol de trabajo existente; no confirmar ni sobrescribir los 44 cambios del usuario. MAUI/Android no se puede compilar aquí (sin workloads ni JDK): el VM se valida por inspección + guard estático.

---

## Mapa de archivos

| Archivo | Responsabilidad |
|---|---|
| `src/Lector.Shared/Models/ImportedDocument.cs` (crear) | record movido desde `DocumentImporter.cs` |
| `src/Lector.Shared/Models/VoiceAvailability.cs` (crear) | record movido desde `VoiceManager.cs:410-420` |
| `src/Lector.Core/Abstractions/ApplicationServices.cs` (crear) | tres contratos de aplicación |
| `src/Lector.Infrastructure/Adapters/PreferencesStoreAdapter.cs` (crear) | `IPreferencesStore` sobre `LocalStore` |
| `src/Lector.Infrastructure/Adapters/VoiceCatalogAdapter.cs` (crear) | `IVoiceCatalog` sobre `VoiceManager` |
| `src/Lector.Infrastructure/Adapters/DocumentImportAdapter.cs` (crear) | `IDocumentImportService` sobre `DocumentImporter` |
| `src/Lector.Infrastructure/Voice/VoiceManager.cs` (modificar) | quitar el record; `persist` al final de `SelectAvailableAsync` |
| `src/Lector.Infrastructure/Documents/DocumentImporter.cs` (modificar) | quitar el record; añadir `using Lector.Shared.Models;` |
| `src/Lector.App/ViewModels/MainViewModel.cs` (modificar) | inyectar contratos, persistencia asíncrona |
| `src/Lector.App/MauiProgram.cs` (modificar) | registrar adaptadores |
| `src/Lector.Cli/Program.cs` (modificar) | catálogo compartido; `CliState` sigue siendo dueño de la persistencia |
| `scripts/verificar.ps1` (modificar) | guard de capas de la UI |
| `tests/Lector.Core.Tests/LayerBoundariesTests.cs` (crear) | guards de ensamblado y propiedad de contratos |
| `tests/Lector.Infrastructure.Tests/AdapterTests.cs` (crear) | pruebas de los adaptadores y del flag `persist` |

---

### Task 1: Mover los records a Shared.Models

**Files:**
- Create: `src/Lector.Shared/Models/ImportedDocument.cs`
- Create: `src/Lector.Shared/Models/VoiceAvailability.cs`
- Modify: `src/Lector.Infrastructure/Documents/DocumentImporter.cs:142-144`
- Modify: `src/Lector.Infrastructure/Voice/VoiceManager.cs:410-420`
- Test: `tests/Lector.Core.Tests/LayerBoundariesTests.cs`

- [ ] **Step 1: escribir el test que falla**

`tests/Lector.Core.Tests/LayerBoundariesTests.cs`:

```csharp
using Lector.Core.Reading;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

public class LayerBoundariesTests
{
    [Fact]
    public void SharedModels_AreOwnedBySharedAssembly()
    {
        var shared = typeof(SpeechVoice).Assembly;

        Assert.Equal(shared, typeof(ImportedDocument).Assembly);
        Assert.Equal(shared, typeof(VoiceAvailability).Assembly);
    }
}
```

- [ ] **Step 2: ejecutar para verificar que falla**

```powershell
$env:PATH = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"
dotnet test tests/Lector.Core.Tests/Lector.Core.Tests.csproj --nologo -v q
```
Esperado: error de compilación `The type or namespace name 'ImportedDocument' does not exist in the namespace 'Lector.Shared.Models'`.

- [ ] **Step 3: crear los records en Shared**

`src/Lector.Shared/Models/ImportedDocument.cs`:

```csharp
namespace Lector.Shared.Models;

/// <summary>Documento importado. <c>Format</c> identifica el extractor utilizado.</summary>
public sealed record ImportedDocument(string Path, string Title, string Content, bool IsCode,
    string Format = "text");
```

`src/Lector.Shared/Models/VoiceAvailability.cs`:

```csharp
using Lector.Shared.Enums;

namespace Lector.Shared.Models;

/// <summary>Voz observable con todo lo que la plataforma pudo informar y el estado verificado.</summary>
public sealed record VoiceAvailability(
    SpeechVoice Voice,
    string EngineId,
    bool IsAvailableOffline,
    string Platform = "",
    VoiceAvailabilityState State = VoiceAvailabilityState.Unknown,
    string? VerificationError = null,
    bool? IsInstalled = null,
    bool? IsDownloaded = null,
    bool? RequiresInternet = null);
```

- [ ] **Step 4: quitar los records de su ubicación anterior**

En `src/Lector.Infrastructure/Documents/DocumentImporter.cs`: eliminar el bloque del record al final del archivo (líneas 142-144) y añadir `using Lector.Shared.Models;` arriba.

En `src/Lector.Infrastructure/Voice/VoiceManager.cs`: eliminar el bloque `/// <summary>Voz observable...` y el record (líneas 410-420). `VoiceManager.cs` ya tiene `using Lector.Shared.Models;` en la línea 7.

- [ ] **Step 5: ejecutar para verificar que pasa**

```powershell
dotnet test tests/Lector.Core.Tests/Lector.Core.Tests.csproj --nologo -v q
dotnet build src/Lector.Infrastructure/Lector.Infrastructure.csproj --nologo -m:1
```
Esperado: `EXIT=0` en ambos.

- [ ] **Step 6: commit**

```powershell
git add -- src/Lector.Shared/Models/ImportedDocument.cs src/Lector.Shared/Models/VoiceAvailability.cs tests/Lector.Core.Tests/LayerBoundariesTests.cs
git commit -m "refactor: mover ImportedDocument y VoiceAvailability a Shared.Models"
# DocumentImporter.cs y VoiceManager.cs tienen cambios previos del usuario: NO se confirman.
```

---

### Task 2: Contratos de aplicación en Core.Abstractions

**Files:**
- Create: `src/Lector.Core/Abstractions/ApplicationServices.cs`
- Modify: `tests/Lector.Core.Tests/LayerBoundariesTests.cs`

- [ ] **Step 1: ampliar el guard con los contratos**

Añadir a `LayerBoundariesTests`:

```csharp
using Lector.Core.Abstractions;

    [Fact]
    public void Core_OwnsApplicationContractsAndReferencesNoUpperLayers()
    {
        var core = typeof(ReadingCoordinator).Assembly;
        var forbidden = new[] { "Lector.Infrastructure", "Microsoft.Maui", "System.Speech", "Windows", "Android" };

        Assert.Equal(core, typeof(IPreferencesStore).Assembly);
        Assert.Equal(core, typeof(IVoiceCatalog).Assembly);
        Assert.Equal(core, typeof(IDocumentImportService).Assembly);
        Assert.DoesNotContain(core.GetReferencedAssemblies(),
            a => forbidden.Any(f => a.Name!.StartsWith(f, StringComparison.Ordinal)));
    }
```

- [ ] **Step 2: ejecutar para verificar que falla**

```powershell
dotnet test tests/Lector.Core.Tests/Lector.Core.Tests.csproj --nologo -v q
```
Esperado: error de compilación por `IPreferencesStore`, `IVoiceCatalog` e `IDocumentImportService` inexistentes.

- [ ] **Step 3: crear los contratos**

`src/Lector.Core/Abstractions/ApplicationServices.cs`:

```csharp
using Lector.Shared.Models;

namespace Lector.Core.Abstractions;

/// <summary>Preferencias persistidas del lector. La escritura nunca bloquea la interfaz.</summary>
public interface IPreferencesStore
{
    T? Get<T>(string key);
    Task SetAsync<T>(string key, T value, CancellationToken ct = default);
}

/// <summary>Catálogo de voces locales, con verificación real y registro de motores.</summary>
public interface IVoiceCatalog
{
    event EventHandler<SpeechError>? ErrorOccurred;
    string? DefaultVoiceId { get; }

    int RegisterEngines(IEnumerable<ISpeechEngine> engines);
    void EnsureHasEngines();
    Task<IReadOnlyList<VoiceAvailability>> GetVoicesAsync(CancellationToken ct = default);
    Task SelectAvailableAsync(VoiceAvailability voice, bool requireVerified, bool persist,
        CancellationToken ct = default);
    void InvalidateVerification();
    void ClearDefaultVoice();
}

/// <summary>Importación de documentos desde la capa de aplicación.</summary>
public interface IDocumentImportService
{
    bool IsSupported(string path);
    Task<ImportedDocument> ImportAsync(string path, CancellationToken ct = default);
}
```

- [ ] **Step 4: ejecutar para verificar que pasa**

```powershell
dotnet test tests/Lector.Core.Tests/Lector.Core.Tests.csproj --nologo -v q
```
Esperado: `EXIT=0`, 259/259 (257原有 + 2 nuevos).

- [ ] **Step 5: commit**

```powershell
git add -- src/Lector.Core/Abstractions/ApplicationServices.cs tests/Lector.Core.Tests/LayerBoundariesTests.cs
git commit -m "feat: contratos de aplicacion para preferencias, voces y documentos"
```

---

### Task 3: flag `persist` en `VoiceManager.SelectAvailableAsync`

**Files:**
- Modify: `src/Lector.Infrastructure/Voice/VoiceManager.cs:325-347`
- Test: `tests/Lector.Infrastructure.Tests/AdapterTests.cs`

- [ ] **Step 1: escribir el test que falla**

`tests/Lector.Infrastructure.Tests/AdapterTests.cs` (parte 1):

```csharp
using Lector.Core.Abstractions;
using Lector.Infrastructure.Adapters;
using Lector.Infrastructure.Documents;
using Lector.Infrastructure.Storage;
using Lector.Infrastructure.Voice;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Infrastructure.Tests;

public class AdapterTests
{
    [Fact]
    public async Task VoiceManager_SelectWithoutPersist_LeavesDefaultsUnchanged()
    {
        using var store = new LocalStore(Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db"));
        var manager = new VoiceManager(store);
        var engine = new FakeVoiceEngine("local");
        manager.RegisterEngine(engine);
        var voice = Assert.Single(await manager.GetVoicesAsync());

        await manager.SelectAvailableAsync(voice, requireVerified: true, persist: false);

        Assert.Equal("v-local", engine.CurrentVoiceId);
        Assert.Null(manager.DefaultVoiceId);
        Assert.Null(store.GetSetting<string>("DefaultVoiceId"));
        Assert.Null(store.GetSetting<string>("DefaultEngineId"));
    }
}
```

El motor mínimo `FakeVoiceEngine` se define en este mismo paso, **anidado dentro de la clase `AdapterTests`** (si se pone en el ámbito del namespace, `private sealed class` no compila), para que la Task 3 sea autocontenida:

```csharp
    private sealed class FakeVoiceEngine : ISpeechEngine, ISpeechEngineStateKeeper
    {
        public FakeVoiceEngine(string id) => Id = id;
        public string Id { get; }
        public string DisplayName => Id;
        public string Platform => "Prueba";
        public bool RequiresInternet => false;
        public string? CurrentVoiceId { get; private set; }
        public Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SpeechVoice>>(new[]
            {
                new SpeechVoice("v-local", "Local", "es-ES", "Local", true, EngineId: Id)
            });
        public Task SelectVoiceAsync(string voiceId, CancellationToken ct = default)
        {
            CurrentVoiceId = voiceId;
            return Task.CompletedTask;
        }
        public Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default) =>
            Task.FromResult<Stream>(new MemoryStream(new byte[] { 1, 2, 3 }));
        public Task SpeakAsync(SpeechRequest request, CancellationToken ct = default) => Task.CompletedTask;
        public void SetRate(double rate) { }
        public void SetVolume(double volume) { }
        public void SetPitch(double pitch) { }
        public void Stop() { }
        public SpeechEngineState CaptureState() => new(CurrentVoiceId, 1, 1, 1);
        public Task RestoreStateAsync(SpeechEngineState state, CancellationToken ct = default) => Task.CompletedTask;
#pragma warning disable CS0067
        public event EventHandler<SpeechProgress>? ProgressChanged;
        public event EventHandler<SpeechError>? ErrorOccurred;
#pragma warning restore CS0067
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
```

`AudioProbe.IsPlausibleAudioAsync` acepta bytes no vacíos (no exige RIFF), por lo que el buffer `{1,2,3}` basta para marcar la voz como verificada.

- [ ] **Step 2: ejecutar para verificar que falla**

```powershell
dotnet test tests/Lector.Infrastructure.Tests/Lector.Infrastructure.Tests.csproj --nologo -v q --filter "FullyQualifiedName~VoiceManager_SelectWithoutPersist"
```
Esperado: fallo de compilación en rojo. El primer error será probablemente CS0246 (`Lector.Infrastructure.Adapters` aún no existe); al crear los adaptadores en la Task 4 aparecerá el error específico de que el método no acepta `persist`. Cualquiera de los dos es un «red» válido.

- [ ] **Step 3: implementar el parámetro**

En `src/Lector.Infrastructure/Voice/VoiceManager.cs:326`, cambiar la firma por:

```csharp
public async Task SelectAvailableAsync(VoiceAvailability availability, bool requireVerified = true,
    CancellationToken ct = default, bool persist = true)
```

y sustituir el bloque de persistencia (líneas 341-346) por:

```csharp
        if (persist)
        {
            _defaultVoiceId = availability.Voice.Id;
            lock (_stateGate)
            {
                _store.SetSetting("DefaultVoiceId", availability.Voice.Id);
                _store.SetSetting("DefaultEngineId", availability.EngineId);
            }
        }
```

`SelectDefaultAsync` (línea 322) sigue pasando `ct` en tercera posición y conserva su comportamiento.

- [ ] **Step 4: ejecutar para verificar que pasa y que nada se rompió**

```powershell
dotnet test tests/Lector.Infrastructure.Tests/Lector.Infrastructure.Tests.csproj --nologo -v q
```
Esperado: `EXIT=0`, 52/52.

- [ ] **Step 5: commit**

```powershell
git add -- tests/Lector.Infrastructure.Tests/AdapterTests.cs
git commit -m "test: seleccion de voz sin persistir para la consola"
# VoiceManager.cs tiene cambios previos del usuario: NO se confirma.
```

---

### Task 4: Adaptadores en Infrastructure

**Files:**
- Create: `src/Lector.Infrastructure/Adapters/PreferencesStoreAdapter.cs`
- Create: `src/Lector.Infrastructure/Adapters/VoiceCatalogAdapter.cs`
- Create: `src/Lector.Infrastructure/Adapters/DocumentImportAdapter.cs`
- Modify: `tests/Lector.Infrastructure.Tests/AdapterTests.cs`

- [ ] **Step 1: escribir los tests que fallan**

Añadir a `AdapterTests`:

```csharp
    [Fact]
    public async Task PreferencesStoreAdapter_RoundTripsAndFallsBackOnCorruptValue()
    {
        using var store = new LocalStore(Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db"));
        var adapter = new PreferencesStoreAdapter(store);

        await adapter.SetAsync("Velocidad", 1.5);
        Assert.Equal(1.5, adapter.Get<double>("Velocidad"));

        store.SetSetting("Roto", "{no-es-json");
        Assert.Equal(0, adapter.Get<int>("Roto"));
    }

    [Fact]
    public async Task PreferencesStoreAdapter_WriteFailureIsSwallowedAndTraced()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db");
        var store = new LocalStore(path);
        var adapter = new PreferencesStoreAdapter(store);
        store.Dispose();
        File.Delete(path);
        Directory.CreateDirectory(path); // la ruta de la BD pasa a ser un directorio

        try
        {
            // No debe lanzar hacia la UI; UserFacingErrors.Describe escribe el detalle en Trace.
            await adapter.SetAsync("Velocidad", 1.5);
        }
        finally
        {
            Directory.Delete(path);
        }
    }

    [Fact]
    public void VoiceCatalogAdapter_ForwardsEngineErrors()
    {
        using var store = new LocalStore(Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db"));
        var adapter = new VoiceCatalogAdapter(new VoiceManager(store));
        var errors = new List<string>();
        adapter.ErrorOccurred += (_, e) => errors.Add(e.Message);

        Assert.Throws<InvalidOperationException>(() => adapter.EnsureHasEngines());

        Assert.Contains(errors, m => m.Contains("No hay motores", StringComparison.Ordinal));
    }

    [Fact]
    public async Task VoiceCatalogAdapter_VerifiesRegistersAndHonoursPersistFlag()
    {
        using var store = new LocalStore(Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.db"));
        var manager = new VoiceManager(store);
        var adapter = new VoiceCatalogAdapter(manager);
        var engine = new FakeVoiceEngine("local");
        Assert.Equal(1, adapter.RegisterEngines(new[] { engine }));
        adapter.EnsureHasEngines();

        var voices = await adapter.GetVoicesAsync();
        var voice = Assert.Single(voices);
        Assert.True(voice.IsAvailableOffline);

        await adapter.SelectAvailableAsync(voice, true, persist: false);
        Assert.Equal("v-local", engine.CurrentVoiceId);
        Assert.Null(adapter.DefaultVoiceId);
    }

    [Fact]
    public async Task DocumentImportAdapter_ImportsTextAndRejectsUnknownFormat()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, "Hola mundo");
        var adapter = new DocumentImportAdapter();
        try
        {
            var document = await adapter.ImportAsync(path);
            Assert.Equal("Hola mundo", document.Content);
            Assert.True(adapter.IsSupported(path));
        }
        finally
        {
            File.Delete(path);
        }

        // DocumentImporter comprueba File.Exists antes que el formato: hay que crear el archivo.
        var unknown = Path.Combine(Path.GetTempPath(), $"lector-{Guid.NewGuid():N}.xyz");
        File.WriteAllText(unknown, "x");
        try
        {
            var error = await Assert.ThrowsAsync<NotSupportedException>(() => adapter.ImportAsync(unknown));
            Assert.Contains("Formato no compatible", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(unknown);
        }
    }
```

Estos tests usan el `FakeVoiceEngine` creado en la Task 3, Step 1; no lo redefine aquí.

- [ ] **Step 2: ejecutar para verificar que falla**

```powershell
dotnet test tests/Lector.Infrastructure.Tests/Lector.Infrastructure.Tests.csproj --nologo -v q
```
Esperado: error de compilación: los tipos `PreferencesStoreAdapter`, `VoiceCatalogAdapter` y `DocumentImportAdapter` no existen.

- [ ] **Step 3: crear los adaptadores**

`src/Lector.Infrastructure/Adapters/PreferencesStoreAdapter.cs`:

```csharp
using Lector.Core.Abstractions;
using Lector.Infrastructure.Storage;
using Lector.Shared.Errors;

namespace Lector.Infrastructure.Adapters;

/// <summary>Puente de preferencias: la lectura es breve y la escritura sale del hilo de UI.</summary>
public sealed class PreferencesStoreAdapter : IPreferencesStore
{
    private readonly LocalStore _store;

    public PreferencesStoreAdapter(LocalStore store) =>
        _store = store ?? throw new ArgumentNullException(nameof(store));

    public T? Get<T>(string key) => _store.GetSetting<T>(key);

    public async Task SetAsync<T>(string key, T value, CancellationToken ct = default)
    {
        try
        {
            await Task.Run(() => _store.SetSetting(key, value), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Describe ya registra el detalle en Trace; la UI no ve excepciones de SQLite.
            _ = UserFacingErrors.Describe(ex);
        }
    }
}
```

`src/Lector.Infrastructure/Adapters/DocumentImportAdapter.cs`:

```csharp
using Lector.Core.Abstractions;
using Lector.Infrastructure.Documents;
using Lector.Shared.Models;

namespace Lector.Infrastructure.Adapters;

/// <summary>Adaptador del importador estático al contrato de aplicación.</summary>
public sealed class DocumentImportAdapter : IDocumentImportService
{
    public bool IsSupported(string path) => DocumentImporter.IsSupported(path);

    public Task<ImportedDocument> ImportAsync(string path, CancellationToken ct = default) =>
        DocumentImporter.ImportAsync(path, ct);
}
```

`src/Lector.Infrastructure/Adapters/VoiceCatalogAdapter.cs`:

```csharp
using Lector.Core.Abstractions;
using Lector.Infrastructure.Voice;
using Lector.Shared.Models;

namespace Lector.Infrastructure.Adapters;

/// <summary>Adaptador del gestor de voces al catálogo usado por la UI y la CLI.</summary>
public sealed class VoiceCatalogAdapter : IVoiceCatalog
{
    private readonly VoiceManager _manager;

    public VoiceCatalogAdapter(VoiceManager manager) =>
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));

    public event EventHandler<SpeechError>? ErrorOccurred
    {
        add => _manager.ErrorOccurred += value;
        remove => _manager.ErrorOccurred -= value;
    }

    public string? DefaultVoiceId => _manager.DefaultVoiceId;

    public int RegisterEngines(IEnumerable<ISpeechEngine> engines) => _manager.RegisterEngines(engines);

    public void EnsureHasEngines() => _manager.EnsureHasEngines();

    public Task<IReadOnlyList<VoiceAvailability>> GetVoicesAsync(CancellationToken ct = default) =>
        _manager.GetVoicesAsync(ct);

    // El contrato sitúa 'persist' antes de ct; el método concreto lo añade al final.
    public Task SelectAvailableAsync(VoiceAvailability voice, bool requireVerified, bool persist,
        CancellationToken ct = default) =>
        _manager.SelectAvailableAsync(voice, requireVerified, ct, persist);

    public void InvalidateVerification() => _manager.InvalidateVerification();

    public void ClearDefaultVoice() => _manager.ClearDefaultVoice();
}
```

La traducción de errores al usuario ya la hace `UserFacingErrors.Describe` en los catch del ViewModel; los adaptadores no redactan mensajes.

- [ ] **Step 4: ejecutar para verificar que pasa**

```powershell
dotnet test tests/Lector.Infrastructure.Tests/Lector.Infrastructure.Tests.csproj --nologo -v q
```
Esperado: `EXIT=0`, 57/57 (51原有 + 1 de la Task 3 + 5 nuevos).

- [ ] **Step 5: commit**

```powershell
git add -- src/Lector.Infrastructure/Adapters tests/Lector.Infrastructure.Tests/AdapterTests.cs
git commit -m "feat: adaptadores de preferencias, voces y documentos"
```

---

### Task 5: cablear la CLI al catálogo de voces

**Files:**
- Modify: `src/Lector.Cli/Program.cs:1-13,25-32,76-83,412-442`

- [ ] **Step 1: añadir usings y campo del catálogo**

En la cabecera, añadir:

```csharp
using Lector.Infrastructure.Adapters;
using Lector.Infrastructure.Storage;
using Lector.Infrastructure.Voice;
```

Junto a los campos estáticos (línea 25):

```csharp
    private static LocalStore? _store;
    private static VoiceCatalogAdapter _voiceCatalog = null!;
```

- [ ] **Step 2: sustituir `Initialize`**

```csharp
    private static void Initialize()
    {
        _engine = new SapiSpeechEngine();
        _playback = new DirectSpeechPlaybackEngine(_engine);
        _coordinator = new ReadingCoordinator(new TextProcessor(), new CodeReadingEngine(), _playback);
        _playback.ErrorOccurred += (_, error) =>
            Console.Error.WriteLine($"[aviso de {error.EngineId}] {error.Message}");

        var dbPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Lector", "lector.db");
        _store = new LocalStore(dbPath);
        _voiceCatalog = new VoiceCatalogAdapter(new VoiceManager(_store));
        _voiceCatalog.RegisterEngines(new[] { _engine });
        _voiceCatalog.EnsureHasEngines();
    }
```

- [ ] **Step 3: liberar el SQLite al salir**

En el bloque `finally` de `Main` (líneas 55-63), añadir **después** del bloque `if (_playback is not null) { ... }` y antes del cierre del `finally`:

```csharp
            _store?.Dispose();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
```

- [ ] **Step 4: `voces` usa el catálogo verificado**

Sustituir el cuerpo de `ListVoicesAsync` (líneas 412-424):

```csharp
    private static async Task ListVoicesAsync()
    {
        var voices = await _voiceCatalog.GetVoicesAsync().ConfigureAwait(false);
        if (voices.Count == 0)
        {
            Console.WriteLine("No hay voces SAPI instaladas en este equipo.");
            return;
        }
        Console.WriteLine("Voces instaladas (SAPI):");
        foreach (var voice in voices)
            Console.WriteLine($"  - {voice.Voice.DisplayName} [{voice.Voice.Gender}]" +
                $"{(voice.Voice.Id == State.VoiceId ? "  <-- activa" : "")} [{voice.State}]");
        Console.WriteLine("Las voces marcadas [RequiresInternet] requieren conexión; " +
            "las [VerifiedOffline] funcionan sin Internet.");
    }
```

- [ ] **Step 5: `voz` usa el catálogo sin persistir en SQLite**

Sustituir el cuerpo de `SelectVoiceAsync` (líneas 426-442):

```csharp
    private static async Task SelectVoiceAsync(string name)
    {
        var voices = await _voiceCatalog.GetVoicesAsync().ConfigureAwait(false);
        var match = voices.FirstOrDefault(v =>
            v.Voice.Id.Equals(name, StringComparison.OrdinalIgnoreCase) ||
            v.Voice.Name.Contains(name, StringComparison.OrdinalIgnoreCase) ||
            v.Voice.Culture.Contains(name, StringComparison.OrdinalIgnoreCase));

        if (match is null)
        {
            Console.Error.WriteLine($"No se encontró la voz '{name}'. Usa 'voces' para listarlas.");
            return;
        }
        await _voiceCatalog.SelectAvailableAsync(match, requireVerified: false,
            persist: false).ConfigureAwait(false);
        // CliState sigue siendo el dueño de la persistencia en la consola.
        State.VoiceId = match.Voice.Id;
        Console.WriteLine($"Voz seleccionada: {match.Voice.DisplayName}");
    }
```

- [ ] **Step 6: verificar compilación y pruebas**

```powershell
dotnet build src/Lector.Cli/Lector.Cli.csproj --nologo -m:1
dotnet test tests/Lector.Cli.Tests/Lector.Cli.Tests.csproj --nologo --logger 'console;verbosity=normal'
```
Esperado: 0 errores; `Pruebas totales: 16`, `Correcto: 16`. No hay tests nuevos en esta tarea: el cambio de la CLI se valida compilando y con las pruebas existentes.

- [ ] **Step 7: commit**

```powershell
# Program.cs ya tenia cambios del usuario: no se confirma; se deja para su revision.
# No hay commit en esta tarea.
```

---

### Task 6: cablear MAUI, ViewModel y guard de capas

**Files:**
- Modify: `src/Lector.App/MauiProgram.cs:9-11,54-72`
- Modify: `src/Lector.App/ViewModels/MainViewModel.cs:5-9,31-36,60-96,162-224,253-273,333-419,540-563`
- Modify: `scripts/verificar.ps1:42`

- [ ] **Step 1: verificar que hoy falla el guard (antes de arreglarlo)**

```powershell
Select-String -Path "src\Lector.App\ViewModels\*.cs" -Pattern "Lector.Infrastructure|LocalStore|VoiceManager|DocumentImporter"
```
Esperado: coincidencias en `MainViewModel.cs:7-9,33-34,65-66,70-73` (evidencia del problema).

- [ ] **Step 2: registrar los adaptadores en MauiProgram**

Sustituir **solo las líneas 56-70** (dejar intactas las líneas 71-73: `ReadingCoordinator`, `MainViewModel` y `MainPage`) por (manager primero, catálogo después: evitar una dependencia circular):

```csharp
        builder.Services.AddSingleton(_ => new LocalStore(Path.Combine(FileSystem.AppDataDirectory, "lector.db")));
        builder.Services.AddSingleton<IPreferencesStore, PreferencesStoreAdapter>();
        builder.Services.AddSingleton<IDocumentImportService, DocumentImportAdapter>();

        // El gestor de voces recibe los motores compatibles en el momento de crearse.
        // 'EnsureHasEngines' falla en el arranque si no hay ninguno: VoiceManager nunca
        // queda mudo sin que la aplicación lo sepa.
        builder.Services.AddSingleton(sp => new VoiceManager(sp.GetRequiredService<LocalStore>()));
        builder.Services.AddSingleton<IVoiceCatalog>(sp =>
        {
            var manager = sp.GetRequiredService<VoiceManager>();
            var catalog = new VoiceCatalogAdapter(manager);
            var engine = sp.GetService<ISpeechEngine>();
            catalog.RegisterEngines(engine is null
                ? Array.Empty<ISpeechEngine>()
                : new[] { engine });
            catalog.EnsureHasEngines();
            return catalog;
        });
```

Tras el reemplazo, confirmar que `ReadingCoordinator`, `MainViewModel` y `MainPage` siguen registrados **exactamente una vez cada uno** (están en las líneas 71-73 originales y no deben duplicarse).

Añadir el using:

```csharp
using Lector.Infrastructure.Adapters;
```

- [ ] **Step 3: cambiar los campos y el constructor del ViewModel**

```csharp
    private readonly IVoiceCatalog _catalog;
    private readonly IPreferencesStore _preferences;
    private readonly IDocumentImportService _documents;

    public MainViewModel(ReadingCoordinator coordinator, ISpeechPlaybackEngine playback,
        IVoiceCatalog catalog, IPreferencesStore preferences, IDocumentImportService documents)
    {
        _coordinator = coordinator;
        _playback = playback;
        _catalog = catalog;
        _preferences = preferences;
        _documents = documents;
```

Reemplazar en el constructor los usos de `_store`/`_voices`:

```csharp
        _codeModeEnabled = _preferences.Get<bool?>("CodeModeEnabled") ?? false;
        _symbolsEnabled = _preferences.Get<bool?>("SymbolsEnabled") ?? true;
        _readingRate = _preferences.Get<double?>("ReadingRate") ?? 1.0;
        _offlineOnly = _preferences.Get<bool?>("OfflineVoicesOnly") ?? true;

        _catalog.ErrorOccurred += (_, e) => RunOnUiThread(() => Status = e.Message);
```

- [ ] **Step 4: persistencia asíncrona en los setters**

Sustituir cada `_store.SetSetting("X", valor);` por `_ = PersistAsync("X", valor);`:

- `CodeModeEnabled` (`:163`): `_ = PersistAsync("CodeModeEnabled", value);`
- `SymbolsEnabled` (`:175`): `_ = PersistAsync("SymbolsEnabled", value);`
- `OfflineOnly` (`:221`): `_ = PersistAsync("OfflineVoicesOnly", value);`
- `ReadingRate` (`:282`): `_ = PersistAsync("ReadingRate", clamped);`

Añadir el helper antes de `SafeAsync`:

```csharp
    private async Task PersistAsync<T>(string key, T value)
    {
        try
        {
            await _preferences.SetAsync(key, value).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            RunOnUiThread(() =>
                Status = $"No se pudo guardar la preferencia: {UserFacingErrors.Describe(ex)}");
        }
    }
```

- [ ] **Step 5: quitar los usings de Infrastructure**

Eliminar de `MainViewModel.cs` las líneas 7-9:

```csharp
using Lector.Infrastructure.Documents;
using Lector.Infrastructure.Storage;
using Lector.Infrastructure.Voice;
```

Sin esto, el guard de `verificar.ps1` añadido en el Step 6 fallará.

- [ ] **Step 6: sustituir las llamadas al catálogo y al importador**

Aplicar **reemplazos exactos, uno por uno** (NO un reemplazo global de `_voices`: también existe el identificador distinto `_voicesLoaded` en las líneas 53, 222, 335, 341 y 392, y un global lo convertiría en `_catalogLoaded`, sin declarar; además `Lector.App` no se compila aquí y ese error no se detectaría):

| Antes | Después |
|---|---|
| `_voices.ErrorOccurred` | `_catalog.ErrorOccurred` |
| `_voices.InvalidateVerification()` | `_catalog.InvalidateVerification()` |
| `_voices.GetVoicesAsync()` | `_catalog.GetVoicesAsync()` |
| `_voices.DefaultVoiceId` | `_catalog.DefaultVoiceId` |
| `_voices.ClearDefaultVoice()` | `_catalog.ClearDefaultVoice()` |
| `await _voices.SelectAvailableAsync(option.Availability, requireVerified: _offlineOnly)` | `await _catalog.SelectAvailableAsync(option.Availability, _offlineOnly, persist: true)` |
| `await DocumentImporter.ImportAsync(result.FullPath)` | `await _documents.ImportAsync(result.FullPath)` |

La firma de `ApplyVoiceSelectionAsync` y la lógica de `_suppressSelectionPersistence` no cambian.

- [ ] **Step 7: añadir el guard al script de verificación**

Insertar después de la línea 42 de `scripts/verificar.ps1`:

```powershell
$vmSources = Get-ChildItem (Join-Path $root 'src\Lector.App\ViewModels') -Filter '*.cs'
$leaks = $vmSources | Select-String -Pattern 'Lector\.Infrastructure|\bLocalStore\b|\bVoiceManager\b|\bDocumentImporter\b'
if ($leaks) {
    Write-Host "ERROR: el ViewModel referencia Infrastructure:" -ForegroundColor Red
    $leaks | ForEach-Object { Write-Host "  $($_.Path):$($_.LineNumber): $($_.Line.Trim())" }
    exit 1
}
Write-Host '== Limites de capas (ViewModels sin Infrastructure) =='
```

- [ ] **Step 8: verificar sin MAUI**

```powershell
dotnet build src/Lector.Core/Lector.Core.csproj --nologo -m:1
dotnet build src/Lector.Infrastructure/Lector.Infrastructure.csproj --nologo -m:1
dotnet build src/Lector.Cli/Lector.Cli.csproj --nologo -m:1
scripts/verificar.ps1
```
Esperado: 0 errores de compilación; `verificar.ps1` termina con `Verificacion completada` y sin el error del guard. `Lector.App` **no** se compila aquí: verificar por inspección que no queden `using Lector.Infrastructure` ni llamadas a los tipos concretos en `ViewModels/`.

- [ ] **Step 9: sin commit (archivos con cambios del usuario)**

```powershell
# Los tres archivos tenian cambios previos del usuario: no se confirman.
# No hay commit en esta tarea; verificar solo que no queden referencias a Infrastructure.
```

---

### Task 7: verificación final

**Files:** ninguno (solo ejecución)

- [ ] **Step 1: ejecutar la suite completa**

```powershell
scripts/verificar.ps1
```
Esperado: 0 errores; Core 259/259, Infrastructure 57/57, CLI 16/16 (332/332).

- [ ] **Step 2: confirmar el límite por greps**

```powershell
Select-String -Path "src\Lector.App\ViewModels\*.cs" -Pattern "Lector.Infrastructure|LocalStore|VoiceManager|DocumentImporter"
Select-String -Path "src\Lector.Core\**\*.cs" -Pattern "Lector.Infrastructure|Microsoft.Maui|System.Speech"
```
Esperado: **0 coincidencias** en ambos.

- [ ] **Step 3: confirmar que los cambios del usuario siguen ahí**

```powershell
git status --short
git log --oneline -8
```
Esperado: los archivos modificados originales siguen en `M` (nunca se confirmaron); solo aparecen 4 commits nuevos de este plan (Tasks 1-4: Shared, contratos, test de `persist`, adaptadores), más el commit del spec (`docs/superpowers/specs/...`). `VoiceManager.cs`, `DocumentImporter.cs`, `Program.cs`, `MauiProgram.cs`, `MainViewModel.cs` y `verificar.ps1` deben seguir en `M`.

---

## Notas para el ejecutor

- No usar `git add -A` en ningún commit: el árbol contiene cambios del usuario que deben permanecer sin confirmar.
- `dotnet` vive en `$env:LOCALAPPDATA\Microsoft\dotnet`; añadirlo a PATH en cada sesión de PowerShell.
- No prometer verificación de MAUI/Android: sin workloads ni JDK, esa parte se valida solo por inspección y por el guard de `verificar.ps1`.
- Si un test de AudioProbe falla con el buffer `{1,2,3}`, usar `ValidWav()` del archivo `InfrastructureTests.cs` (método privado; copiarlo a `AdapterTests.cs`) en lugar de relajar la aserción.
