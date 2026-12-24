# Arquitectura de Lector Inteligente

**Actualizado:** 2026-12-24
**Fuente de verdad:** los `.csproj` de la solución y los ADR de `docs/arquitectura/`.
Este documento describe lo implementado, no lo deseado.

## 1. Proyectos y capas

| Proyecto | TFM | Responsabilidad |
|---|---|---|
| `Lector.Shared` | `net10.0` | Modelos y enums compartidos entre capas (voz, reproducción, documentos, errores), formateadores y `UserFacingErrors`. Solo BCL. |
| `Lector.Core` | `net10.0` | Lógica pura: procesamiento de texto/números/símbolos/emojis, análisis de código, motores de reproducción y **contratos de aplicación** (`IVoiceCatalog`, `IPreferencesStore`, `IDocumentImportService`, `IVoiceProfileStore`). Referencia solo a Shared. |
| `Lector.Presentation` | `net10.0` | Presentación MVVM: `MainViewModel` y coordinadores de presentación (`Coordination/`). Solo depende de contratos de Core y modelos de Shared; **sin paquetes ni tipos MAUI**. Portapapeles, selector de archivos y despacho de hilo entran por `IClipboardService`, `IFilePickerService` y `IUiDispatcher` (`Platform/`); los comandos usan un `ICommand` propio (`Input/ViewModelCommand`). |
| `Lector.Infrastructure` | `net10.0` | Adaptadores: SQLite cifrado con SQLCipher (fachada `LocalStore` y colaboradores internos en `Storage/Database`, `Storage/Security` y `Storage/Repositories`), voces (`VoiceManager` con `VoiceEngineRegistry`, `VoiceVerificationService`, `VoiceCatalogReader` y `VoicePersistence`), documentos (TXT/DOCX/EPUB/RTF/PDF) y adaptadores de contratos. Implementa los contratos de Core. |
| `Lector.App` | `net10.0-android`, `net10.0-windows10.0.19041.0` | UI MAUI (Views), adaptadores nativos de voz/audio (`Speech/`, tras `#if ANDROID`/`#if WINDOWS`) y raíz de composición (`MauiProgram.cs`). |
| `Lector.Cli` | `net10.0` (requiere Windows en ejecución: SAPI 5) | Consola offline: comandos y servicios sobre el núcleo, presentación de consola y motor SAPI. |
| `tests/*` | `net10.0` (integración Windows: `net10.0-windows`) | Core, Infrastructure, CLI y presentación (ViewModel real sobre fakes), más integración (Core/Windows), soporte compartido y benchmarks; ver §10. |

## 2. Grafo de dependencias real

```mermaid
flowchart TB
    APP["Lector.App<br/>MAUI Android/Windows"] --> CORE["Lector.Core"]
    APP --> INF["Lector.Infrastructure"]
    APP --> PRES["Lector.Presentation"]
    APP --> MAUI["Microsoft.Maui.Controls"]
    APP -- "implementa puertos de plataforma" --> PRES

    PRES --> CORE
    PRES --> SHARED["Lector.Shared"]
    PRES --> PORTS["Puertos de plataforma (sin MAUI)<br/>IClipboardService · IFilePickerService · IUiDispatcher"]

    CLI["Lector.Cli"] --> CORE
    CLI --> INF
    CLI --> SPEECH["System.Speech"]

    INF --> CORE
    INF --> SHARED
    INF --> SQLITE["Microsoft.Data.Sqlite"]

    CORE --> SHARED

    CT["Core.Tests"] --> CORE
    IT["Infrastructure.Tests"] --> INF
    CLIT["Cli.Tests"] --> CLI
    AT["App.Tests"] --> PRES
```

El grafo es un DAG hacia `Lector.Shared`: no hay ciclos ni inversiones de capa
(`Shared ← Core ← {Presentation, Infrastructure} ← {App, Cli}`).

El diagrama muestra solo las capas de producto y las cuatro suites unitarias; las
suites de integración (`Lector.Integration.Core/Windows/Support`), el soporte de
pruebas y los benchmarks se listan en el §10.

## 3. Reglas de dependencia

1. `Lector.Core` **no** referencia Infrastructure, MAUI, Android, Windows ni `System.Speech`.
2. `Lector.Shared` no referencia ningún ensamblado `Lector.*`.
3. `Lector.Presentation` solo referencia Core y Shared: no conoce adaptadores, hosts ni
   APIs de plataforma ni declara paquetes MAUI. Las implementaciones nativas de
   `IClipboardService`, `IFilePickerService` y `IUiDispatcher` viven en `Lector.App/Platform`
   y se cablean en `MauiProgram`.
4. `Lector.Infrastructure` implementa los contratos definidos en Core y no referencia App ni CLI.
5. La UI solo toca Infrastructure en su raíz de composición (`MauiProgram.cs`). El guard de
   `scripts/comprobar-capas.ps1` lo comprueba por código fuente, también en Presentation, y
   rechaza cualquier paquete o `using Microsoft.Maui` en esa capa.
6. La CLI solo construye concretos de Infrastructure dentro de `CliRuntime.Initialize()`.
7. Los detalles de plataforma quedan tras interfaces comunes (`ISpeechEngine`,
   `IAudioOutput`, `IPlatformAudioSynthesizer`) o en `Platforms/`.

Estas reglas se verifican con `tests/*/LayerBoundariesTests.cs` y con los guards de
`scripts/verificar.ps1`.

## 4. Raíces de composición

- **App (`MauiProgram.cs`):** registra adaptadores nativos por plataforma, el motor de voz
  MAUI, el reproductor, `LocalStore`, preferencias, documentos, catálogo/perfiles de voz,
  `ReadingCoordinator`, los servicios de plataforma (`MauiClipboardService`,
  `MauiFilePickerService`, `MauiUiDispatcher`) y el ViewModel mediante una factoría explícita
  que le entrega esos puertos (de `Lector.Presentation`). `IVoiceCatalog` e
  `IVoiceProfileStore` son dos alias de la **misma** instancia de `VoiceCatalogAdapter`.
  `App` recibe una factoría `Func<AppShell>`: el shell se crea al abrir la ventana, cuando
  los recursos de `App.xaml` ya están cargados, sin un localizador de servicios.
- **CLI (`CliRuntime.Initialize` + `LectorComposition.Create`):** construye el grafo manualmente
  (sin contenedor) y reutiliza la composición compartida de Infrastructure. `Program` solo
  prepara la consola y ejecuta; `CliApplication` despacha los comandos registrados.

## 5. Ubicación de contratos

- Contratos de dominio/aplicación: `Lector.Core.Abstractions`.
- Modelos de datos transportados entre capas: `Lector.Shared.Models`.
- Contratos exclusivos de la app: `Lector.App.Speech` (p. ej. `IPlatformAudioSynthesizer`),
  porque solo los consumen adaptadores nativos de la app.
- Puertos de plataforma de la presentación: `Lector.Presentation.Platform`
  (`IClipboardService`, `IFilePickerService`, `IUiDispatcher`). La capa net10.0 define el
  contrato; `Lector.App.Platform` aporta la implementación MAUI.

## 6. Aislamiento multiplataforma

| Código | Plataforma | Aislamiento |
|---|---|---|
| `WindowsSpeechSynthesizer`, `WindowsAudioOutput` | Windows | `#if WINDOWS` |
| `AndroidSpeechSynthesizer`, `AndroidAudioOutput` | Android | `#if ANDROID` |
| `Platforms/Windows`, `Platforms/Android` | Bootstrap MAUI | Carpetas estándar |
| Registro por plataforma | Ambas | `#if` en `MauiProgram.cs` |
| `MauiSpeechEngine`, `IPlatformAudioSynthesizer` | Común | Dependen solo de interfaces |

Diferencias reales de capacidades: ver `docs/multiplataforma-voces.md`.

## 7. Propiedad de recursos

Regla: **el composition root es el único dueño de los servicios inyectados**.

- Los motores de reproducción (`SpeechPlaybackEngine`, `DirectSpeechPlaybackEngine`) y
  `MauiSpeechEngine` **no** liberan las dependencias que reciben (`ISpeechEngine`,
  `IAudioOutput`, `IPlatformAudioSynthesizer`): solo liberan recursos propios. Así el
  contenedor no las libera dos veces al cerrar sus singletons.
- En la app el contenedor es el dueño. `MauiApp` implementa `Dispose` y `DisposeAsync`; el
  host debe usar `DisposeAsync`, porque `ISpeechEngine`, `IAudioOutput`,
  `IPlatformAudioSynthesizer` e `ISpeechPlaybackEngine` solo implementan
  `IAsyncDisposable` (un `Dispose` síncrono lanzaría). **Pendiente de verificar en
  dispositivo**: desde este entorno no se puede comprobar qué método usa el bootstrap MAUI
  de cada plataforma; si usara `Dispose`, habría que envolver esos servicios en un
  adaptador `IDisposable` con espera acotada.
- En la CLI (sin contenedor), `CliRuntime` posee y libera explícitamente en orden inverso:
  reproductor → motor SAPI → `LectorServices` (almacén SQLite cifrado y cola de
  escritura). La clave del almacén la protege DPAPI en Windows; la app de Android
  usa el Keystore del sistema a través de `SecureStorage`.

### Actualización (2026-12-15)

La refactorización profunda de Presentation, audio y analizador no altera las
reglas de propiedad anteriores; solo añade piezas internas a los mismos dueños:

- **Sesiones con identidad propia**: cada reproducción en Core es un
  `PlaybackSessionHandle` (generación + token enlazado + reserva del coordinador,
  liberación exactamente una vez). Su generación se publica en
  `PlaybackStatus.SessionGeneration` para que UI/CLI descarten eventos de
  sesiones superadas. Ver ADR-0003 (enmienda 2026-12-15).
- **Coordinadores de presentación completados**: el criterio de «sonando» y los
  rangos de lectura tienen una única definición cada uno en su coordinador;
  `MainViewModel` no toca el motor para pausa/reanudar/detener. La cancelación
  de pantalla (`Dispose`) se propaga a las operaciones en vuelo de los
  coordinadores.
- **Primitivas de plataforma por ensamblado**: liberación segura de compuertas,
  copia de streams y rotación del token de parada viven en `Lector.App/Speech`
  (y su copia local equivalente en el `SapiSpeechEngine` de la CLI), sin API
  pública nueva en Core.
- **Analizador**: `CodeVocabulary` es la política única de pronunciación de los
  narradores y `KeywordTable` la única tabla de palabras reservadas de lexer y
  detector; los parsers comparten utilidades de `TokenSpan`. Contratos
  (`ParsedStatement`, interfaces) sin cambios.

Detalle y evidencia: `docs/informes/refactor-mainviewmodel.md`,
`docs/informes/refactor-motor-audio.md` y
`docs/informes/refactor-analizador-codigo.md`.

## 8. Cómo añadir un servicio nuevo

1. Define el contrato en `Lector.Core.Abstractions` (o en App si es exclusivo de plataforma).
2. Implementa el adaptador en `Lector.Infrastructure` (o en `Lector.App.Speech` si es nativo).
3. Si la lógica de interacción lo consume, expón el estado en `Lector.Presentation`; nunca
   referencies el adaptador desde el ViewModel.
4. Regístralo en `MauiProgram` y, si la CLI lo necesita, en `LectorComposition`.
5. Añade una prueba de límites si introduce una dependencia nueva entre capas.

## 9. Cómo incorporar un proveedor TTS

1. Implementa `ISpeechEngine` (y `ISpeechEngineStateKeeper` si puede capturar/restaurar voz,
   velocidad, tono y volumen).
2. Registra la instancia con `VoiceManager.RegisterEngine`/`RegisterEngines` desde la raíz
   de composición.
3. El catálogo verificará cada voz con una síntesis real antes de marcarla offline; no la
   declares local por el simple hecho de estar listada.

## 10. Mapa de pruebas

| Suite | Cubre |
|---|---|
| `Lector.Core.Tests` | Procesamiento, código, reproducción, contratos, límites de capas y grafo de `ProjectReference` |
| `Lector.Infrastructure.Tests` | SQLite, voces, documentos, adaptadores, composición y límites |
| `Lector.Cli.Tests` | Parseo de argumentos y opciones, registro y despacho de comandos, servicios de lectura/reproducción/voces, presentación, sesión de reproducción y coordinador |
| `Lector.App.Tests` | `Lector.Presentation`: ViewModel (voz, perfiles, reproducción e importación) sobre fakes y pruebas directas de sus coordinadores |
| `Lector.Integration.Core` | Integración del motor real con proveedor TTS sintético y salida de audio en memoria (clase A) |
| `Lector.Integration.Windows` | Adaptadores Windows reales enlazados desde `Lector.App`: SAPI, MediaPlayer y captura loopback WASAPI (clases B/D) |
| `Lector.Integration.Support` | Arnés de evidencia de integración (JSONL/WAV), analizador WAV/PCM y proveedor sintético |
| `Lector.TestSupport` | Esperas acotadas, señales compartidas y temporales aislados |
| `Lector.Benchmarks` | Banco de rendimiento manual con `Stopwatch` y `GC.GetAllocatedBytesForCurrentThread` (no es suite de CI) |
| Guardas (`scripts/comprobar-capas.ps1`) | Capas de UI, presentación (sin MAUI) y CLI, y grafo de proyectos |

Las pruebas arquitectónicas compiladas (`tests/*/LayerBoundariesTests.cs`) se ejecutan con
`dotnet test` y comprueban la dirección de las capas, las referencias de ensamblado y las
referencias declaradas en los `.csproj` (`ProjectReference`/`PackageReference`), sin
depender de que MAUI pueda compilarse en el entorno. La organización de las suites, sus
clases A/B/C/D y su ejecución en CI se detallan en `docs/arquitectura/pruebas.md`.

En Windows la integración real de audio ya se ejecuta (SAPI, MediaPlayer y clase D con
captura loopback); la prueba en dispositivo Android y la evaluación perceptual siguen
pendientes (ver `docs/estado-de-etapas.md`).

## 11. Diagnóstico

`Lector.Core.Abstractions.IDiagnosticsSink` es el puerto único de diagnóstico del
núcleo y la infraestructura, sin paquetes de logging en esas capas (por defecto,
`NullDiagnosticsSink`). Cada host aporta su adaptador: `MauiDiagnosticsSink`
(`Lector.App/Platform`, hacia el `ILoggerFactory` de MAUI) y
`ConsoleDiagnosticsSink` (`Lector.Cli`, hacia `stderr`). Están cableados los
embudos de error de los dos motores de reproducción y de `VoiceManager`
(verificaciones de voz incluidas), los descartes y cuarentenas de `LocalStore`, y
los fallos de importación de documentos (solo el nombre del archivo, nunca el
contenido del usuario). Las raíces de composición (`MauiProgram`,
`LectorComposition.Create`) reciben el destino como parámetro opcional.

### Actualización (2026-12-20)

- **CLI:** refactor del 2026-12-17 en `Program` (entrada mínima), `CliRuntime`
  (composition root), `CliApplication` (despacho y estado), `Commands/`, `Services/`,
  `Presentation/` y `Configuration/`. Detalle en `cli.md`.
- **Pruebas de integración:** `Lector.Integration.Core/Support/Windows` están en la
  solución y en CI (clases A/B; la clase D solo en equipos con endpoint de audio). La
  organización completa está en `pruebas.md`.
- **Sin cambios de capas** en las auditorías del motor de reproducción (2026-12-18) y de
  seguridad y robustez (2026-12-19/20): se mantienen las reglas del §3 y el grafo del §2.
- **Almacén local (2026-12-24):** `LocalStore` conserva su contrato público, pero su
  implementación se reparte en `Storage/Database` (conexión, esquema y copias),
  `Storage/Security` (cifrado y testigo de clave) y `Storage/Repositories` (ajustes,
  perfiles e historial). La secuencia de arranque y recuperación sigue en la fachada.
  Ver ADR-0004 y `DATABASE.md` en la raíz del repositorio.
