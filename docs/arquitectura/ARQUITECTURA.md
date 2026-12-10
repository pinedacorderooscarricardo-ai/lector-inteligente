# Arquitectura de Lector Inteligente

**Actualizado:** 2026-12-09
**Fuente de verdad:** los `.csproj` de la solución y los ADR de `docs/arquitectura/`.
Este documento describe lo implementado, no lo deseado.

## 1. Proyectos y capas

| Proyecto | TFM | Responsabilidad |
|---|---|---|
| `Lector.Shared` | `net10.0` | Modelos y enums compartidos entre capas (voz, reproducción, documentos, errores), formateadores y `UserFacingErrors`. Solo BCL. |
| `Lector.Core` | `net10.0` | Lógica pura: procesamiento de texto/números/símbolos/emojis, análisis de código, motores de reproducción y **contratos de aplicación** (`IVoiceCatalog`, `IPreferencesStore`, `IDocumentImportService`, `IVoiceProfileStore`). Referencia solo a Shared. |
| `Lector.Infrastructure` | `net10.0` | Adaptadores: SQLite (`LocalStore`), voces (`VoiceManager`), documentos (TXT/DOCX/EPUB/RTF/PDF) y adaptadores de contratos. Implementa los contratos de Core. |
| `Lector.App` | `net10.0-android`, `net10.0-windows10.0.19041.0` | UI MAUI + ViewModel, adaptadores nativos de voz/audio (`Speech/`, tras `#if ANDROID`/`#if WINDOWS`) y raíz de composición (`MauiProgram.cs`). |
| `Lector.Cli` | `net10.0` (requiere Windows en ejecución: SAPI 5) | Consola offline: parseo de comandos, sesión de reproducción y motor SAPI. |
| `tests/*` | `net10.0` | Core, Infrastructure, CLI y App (ViewModel de la app sobre fakes; ver §10). |

## 2. Grafo de dependencias real

```mermaid
flowchart TB
    APP["Lector.App<br/>MAUI Android/Windows"] --> CORE["Lector.Core"]
    APP --> INF["Lector.Infrastructure"]
    APP --> MAUI["Microsoft.Maui.Controls"]

    CLI["Lector.Cli"] --> CORE
    CLI --> INF
    CLI --> SPEECH["System.Speech"]

    INF --> CORE
    INF --> SHARED["Lector.Shared"]
    INF --> SQLITE["Microsoft.Data.Sqlite"]

    CORE --> SHARED

    CT["Core.Tests"] --> CORE
    IT["Infrastructure.Tests"] --> INF
    CLIT["Cli.Tests"] --> CLI
```

El grafo es un DAG hacia `Lector.Shared`: no hay ciclos ni inversiones de capa
(`Shared ← Core ← Infrastructure ← {App, Cli}`).

## 3. Reglas de dependencia

1. `Lector.Core` **no** referencia Infrastructure, MAUI, Android, Windows ni `System.Speech`.
2. `Lector.Shared` no referencia ningún ensamblado `Lector.*`.
3. `Lector.Infrastructure` implementa los contratos definidos en Core y no referencia App ni CLI.
4. La UI solo toca Infrastructure en su raíz de composición (`MauiProgram.cs`). El guard de
   `scripts/verificar.ps1` lo comprueba por código fuente.
5. La CLI solo construye concretos de Infrastructure dentro de `Initialize()`.
6. Los detalles de plataforma quedan tras interfaces comunes (`ISpeechEngine`,
   `IAudioOutput`, `IPlatformAudioSynthesizer`) o en `Platforms/`.

Estas reglas se verifican con `tests/*/LayerBoundariesTests.cs` y con los guards de
`scripts/verificar.ps1`.

## 4. Raíces de composición

- **App (`MauiProgram.cs`):** registra adaptadores nativos por plataforma, el motor de voz
  MAUI, el reproductor, `LocalStore`, preferencias, documentos, catálogo/perfiles de voz,
  `ReadingCoordinator` y el ViewModel. `IVoiceCatalog` e `IVoiceProfileStore` son dos
  alias de la **misma** instancia de `VoiceCatalogAdapter`.
- **CLI (`Program.Initialize` + `LectorComposition.Create`):** construye el grafo manualmente
  (sin contenedor) y reutiliza la composición compartida de Infrastructure.

## 5. Ubicación de contratos

- Contratos de dominio/aplicación: `Lector.Core.Abstractions`.
- Modelos de datos transportados entre capas: `Lector.Shared.Models`.
- Contratos exclusivos de la app: `Lector.App.Speech` (p. ej. `IPlatformAudioSynthesizer`),
  porque solo los consumen adaptadores nativos de la app.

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
- En la CLI (sin contenedor), `Program` posee y libera explícitamente en orden inverso:
  reproductor → motor SAPI → `LectorServices` (almacén SQLite y cola de escritura).

## 8. Cómo añadir un servicio nuevo

1. Define el contrato en `Lector.Core.Abstractions` (o en App si es exclusivo de plataforma).
2. Implementa el adaptador en `Lector.Infrastructure` (o en `Lector.App.Speech` si es nativo).
3. Regístralo en `MauiProgram` y, si la CLI lo necesita, en `LectorComposition`.
4. Añade una prueba de límites si introduce una dependencia nueva entre capas.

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
| `Lector.Cli.Tests` | Parseo de comandos, sesión de reproducción y coordinador |
| `Lector.App.Tests` | ViewModel de la app (voz, perfiles, reproducción e importación) |
| Guardas (`verificar.ps1`) | Capas de UI/CLI y grafo de proyectos |

Las pruebas arquitectónicas compiladas (`tests/*/LayerBoundariesTests.cs`) se ejecutan con
`dotnet test` y comprueban la dirección de las capas, las referencias de ensamblado y las
referencias declaradas en los `.csproj` (`ProjectReference`/`PackageReference`), sin
depender de que MAUI pueda compilarse en el entorno.

La prueba de audio real en dispositivo sigue pendiente (ver `docs/estado-de-etapas.md`).
