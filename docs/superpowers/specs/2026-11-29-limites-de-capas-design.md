# Diseño: corregir los límites de capas (ADR-0001)

- **Fecha:** 2026-11-29
- **Estado:** Aprobado; tarea 1 ejecutada en commit 04a70f1; tareas 2-7 en curso
- **Alcance:** primer bloque de la revisión arquitectónica de `C:\Users\cordero\Desktop\proyecto de texto`
- **Restricción:** se trabaja sobre el árbol de trabajo existente (44 archivos modificados y ~25 nuevos sin confirmar). No se deben sobrescribir ni confirmar esos cambios; solo se añaden los de este diseño. El documento de diseño sí se confirma por separado.

## Contexto

ADR-0001:31 afirma «La UI nunca accede directamente a la infraestructura», pero `src/Lector.App/ViewModels/MainViewModel.cs:7-9,31-34` inyecta y usa `LocalStore`, `VoiceManager` y `DocumentImporter` de `Lector.Infrastructure`. Además, la CLI (`src/Lector.Cli/Program.cs:78,412-441`) lista y selecciona voces mediante `SapiSpeechEngine` directamente, sin la verificación offline por síntesis de `VoiceManager`, contradiciendo `src/Lector.Core/Abstractions/SpeechInterfaces.cs:16-21`.

El grafo de proyectos es acíclico (`Shared ← Core ← Infrastructure ← {Cli, App}`), por lo que el problema no son dependencias de ensamblado sino de tipos concretos en los adaptadores de entrada.

## Objetivos

1. Que `MainViewModel` dependa solo de contratos de `Lector.Core.Abstractions` (más MAUI para plataforma).
2. Que la CLI use el mismo catálogo de voces verificado que la app, conservando `CliState` como dueño de su persistencia.
3. Que las escrituras de preferencias dejen de ejecutar SQLite en el hilo de UI.
4. Añadir guards ejecutables que impidan la regressión de estos límites.

## No objetivos

- Reescribir `VoiceManager`, `SpeechPlaybackEngine`, el analizador de código ni el extractor de PDF (código ya auditado y con 362/362 pruebas).
- Añadir `Lector.App.Tests` ni probar la app en dispositivo (sin workloads MAUI/Android ni JDK).
- Cambiar el catálogo de formatos de documentos ni las tablas de lenguaje (bloques posteriores).

## Decisiones

### Estructura

Nuevo archivo `src/Lector.Core/Abstractions/ApplicationServices.cs` con tres contratos:

```csharp
public interface IPreferencesStore
{
    T? Get<T>(string key);
    Task SetAsync<T>(string key, T value, CancellationToken ct = default);
}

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

public interface IDocumentImportService
{
    bool IsSupported(string path);
    Task<ImportedDocument> ImportAsync(string path, CancellationToken ct = default);
}
```

`SpeechError` ya vive en `Lector.Shared.Models`, pero **`VoiceAvailability` no**: hoy está declarado en `src/Lector.Infrastructure/Voice/VoiceManager.cs:410-420` (`VoiceAvailabilityState` sí está en `Lector.Shared.Enums`). Core solo referencia Shared, por lo que los contratos `IVoiceCatalog` no compilarían tal cual y añadir `Core → Infrastructure` rompería el grafo y el guard previsto. Por tanto se trasladan **dos** records a `Lector.Shared/Models/`:

- `ImportedDocument`: desde `src/Lector.Infrastructure/Documents/DocumentImporter.cs:142-144` a `src/Lector.Shared/Models/ImportedDocument.cs`.
- `VoiceAvailability`: desde `src/Lector.Infrastructure/Voice/VoiceManager.cs:410-420` a `src/Lector.Shared/Models/VoiceAvailability.cs`.

Ambos conservan nombre, miembros y valores por defecto. Se actualizan sus referencias en `VoiceManager`, `DocumentImporter.cs` (necesita `using Lector.Shared.Models;` tras sacar el record de su archivo), `MainViewModel`, la CLI, los adaptadores y `Lector.Infrastructure.Tests`.

### Adaptadores

Nueva carpeta `src/Lector.Infrastructure/Adapters/`:

| Adaptador | Envuelve | Responsabilidad |
|---|---|---|
| `PreferencesStoreAdapter : IPreferencesStore` | `LocalStore` | `Get<T>` lee directamente (una consulta corta al arrancar). `SetAsync<T>` hace `Task.Run` sobre `LocalStore.SetSetting` y no propaga excepciones a la UI: las traduce con `UserFacingErrors.Describe` y las deja en `Trace`. |
| `VoiceCatalogAdapter : IVoiceCatalog` | `VoiceManager` | Delega registro, enumeración, selección, caché y evento. Reenvía `ErrorOccurred` tal cual. El flag `persist` se añade como **último** parámetro de `VoiceManager.SelectAvailableAsync` (después de `ct`, con valor por defecto `true`) para no romper la llamada posicional de `SelectDefaultAsync` en `VoiceManager.cs:322`. Cuando `persist` es `false` no se escriben ni `DefaultVoiceId` ni `DefaultEngineId` (`VoiceManager.cs:341-346`). |
| `DocumentImportAdapter : IDocumentImportService` | `DocumentImporter` (estático) | Delega `IsSupported`/`ImportAsync`; sin lógica propia. |

Ningún adaptador contiene reglas de negocio: solo traducción entre el contrato y el tipo concreto. En particular, `IVoiceCatalog.SelectAvailableAsync(voice, requireVerified, persist, ct)` se traduce en `VoiceManager.SelectAvailableAsync(voice, requireVerified, ct, persist)`: el orden distinto de `persist` es intencionado (el contrato lo coloca antes de `ct`; el método concreto lo añade al final para conservar la llamada posicional existente).

### Composition roots

`src/Lector.App/MauiProgram.cs`: registrar los tres adaptadores como implementaciones de sus interfaces; seguir registrando `LocalStore` y `VoiceManager` como singletons internos. El VM recibe `IPreferencesStore`, `IVoiceCatalog` e `IDocumentImportService`.

`src/Lector.Cli/Program.cs`: construir los mismos adaptadores; registrar la instancia de `SapiSpeechEngine` en el catálogo; `voces` pasa a usar `GetVoicesAsync()` (con verificación real) y `voz` usa `SelectAvailableAsync(..., persist: false)`, porque `CliState` sigue siendo el único dueño de la persistencia de la consola. El comando `voz` obtiene un `VoiceAvailability` de `GetVoicesAsync()` y compara `v.Voice.Id`, `v.Voice.Name` y `v.Voice.Culture` (hoy compara `SpeechVoice` crudos en `Program.cs:428-432`); el formato de salida pasa a usar `voice.Voice.DisplayName` y `voice.Voice.Gender`. **Conserva** `State.VoiceId = match.Voice.Id` (equivalente a `Program.cs:440`): ese valor alimenta la solicitud de reproducción (`Program.cs:352`) y el marcador «<-- activa» de `voces` (`Program.cs:422`). El `LocalStore` de la CLI usa una ruta propia sin MAUI: `Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lector", "lector.db")`. El reproductor directo y el resto del CLI no cambian.

### Comportamiento del ViewModel

- Constructor: `(ReadingCoordinator, ISpeechPlaybackEngine, IVoiceCatalog, IPreferencesStore, IDocumentImportService)`.
- lectura inicial de preferencias: `Get<T>` sincrónico (una consulta local breve; se documenta como tal).
- setters: `Status` y `PropertyChanged` se actualizan igual que hoy; la persistencia pasa a `Task PersistAsync(...)` disparada con `_ = ...` y envuelta en `try/catch`.
- selección de voz: se mantiene `_suppressSelectionPersistence` y la reconciliación de voz desaparecida; al seleccionar se llama al catálogo con `persist: true` en la app.
- portapapeles y selector de archivo siguen siendo `Clipboard.Default` y `FilePicker.Default` de MAUI: son servicios de plataforma, no Infrastructure.

### Errores

`UserFacingErrors.Describe` sigue siendo el único punto de redacción de mensajes al usuario. Los adaptadores registran el detalle con `Trace.WriteLine` (ya incluido en `Describe`) y nunca lanzan excepciones de persistencia hacia un setter de la UI. `IVoiceCatalog.ErrorOccurred` se reenvía al status del VM mediante `RunOnUiThread`, igual que hoy.

## Pruebas y guards

En `tests/Lector.Infrastructure.Tests` (compila en este entorno):

1. `PreferencesStoreAdapterTests`: lectura/escritura real contra SQLite temporal; valor corrupto → `default`; `SetAsync` no lanza ante una ruta inválida.
2. `VoiceCatalogAdapterTests`: registro de un `FakeEngine`, `GetVoicesAsync` con verificación por síntesis, `persist: false` no escribe `DefaultVoiceId`, propagación de `ErrorOccurred`.
3. `DocumentImportAdapterTests`: TXT real y extensión no soportada → `NotSupportedException` con mensaje estable.
4. `LayerBoundariesTests`: carga `Lector.Core.dll` y afirma que sus ensamblados referenciados no incluyen `Lector.Infrastructure`, `Microsoft.Maui`, `System.Speech`, `Windows.*` ni `Android.*`.

En `scripts/verificar.ps1`: nueva comprobación que recorre `src/Lector.App/ViewModels/*.cs` y falla si aparece `using Lector.Infrastructure` o una referencia a `LocalStore`, `VoiceManager` o `DocumentImporter` como tipo. Es un gate ejecutable aunque MAUI no se pueda compilar aquí.

Las 362 pruebas existentes deben seguir pasando. El VM en sí queda verificado solo por inspección + los guards; no se afirmará lo contrario.

## Criterios de aceptación

- `dotnet build` de Core, Infrastructure y CLI: 0 errores.
- `dotnet test` de las tres suites: 362/362 + las nuevas; 0 omitidas.
- `scripts/verificar.ps1`: 0 errores, incluido el guard nuevo.
- `grep -R "Lector.Infrastructure" src/Lector.App/ViewModels/` → 0 coincidencias.
- `CLI voces` usa `VoiceAvailability` del catálogo (verificación real), no la lista cruda del motor.

## Riesgos / No evaluado

- Sin workloads MAUI/Android ni JDK: `Lector.App` no se recompila; el cambio del VM se valida por inspección y por el guard de código.
- La síntesis de prueba de SAPI en Windows no se ejecuta en este entorno; el adapter usa el mismo `FakeEngine` que ya exercita `VoiceManager`.
- `VoiceManager.SelectAvailableAsync` gana un parámetro opcional; los llamadores actuales (VM, tests) no cambian de comportamiento.
