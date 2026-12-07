# Plan de mejora arquitectónica — Lector Inteligente

**Fecha:** 2026-11-29
**Método:** 5 sub agentes en paralelo, modo solo lectura, auditando capas, Core,
Infrastructure, presentación y pruebas/documentación. Durante la auditoría **no se
modificó código**: el árbol de trabajo contiene cambios sin confirmar del usuario.

## Estado de ejecución (aprobado por el usuario: aplicar todo por lotes)

- [/] **Lote A** — correctitud: P0-1, P0-2, INF-2, CLI-2, QA-2 entregados; QA-1 y QA-3 parciales.
- [x] **Lote B (parcial)** — LAYER-2 + CLI-1 + guards de CI. *Verificado el 2026-12-06.*
- [x] **Lote C (parcial)** — QA-4 (presupuesto de importación). *Verificado el 2026-12-06.*
- [x] **Lote D** — CORE-1, CORE-2, CORE-3, CORE-4, CORE-5 y CORE-6. *Entregado y verificado el 2026-12-06.*
- [x] **Lote B (resto)** — LAYER-1: `IPlatformAudioSynthesizer` movido a `Lector.App`;
  `TempAudioFileStream` permanece en Core por ser independiente de plataforma y estar
  cubierto por pruebas que no pueden referenciar App. *Verificado el 2026-12-06.*
- [x] **Lote C (resto)** — INF-1, INF-3, INF-4, INF-5. *Entregado y verificado el 2026-12-06.*
- [x] **Lote E** — composition roots y sesión: CLI-3, CLI-4, APP-1. *Entregado y verificado el 2026-12-06.*

### Actualización de entorno (2026-12-07)

- Workloads `maui-android` y `maui-windows` 10.0.110 instalados, Microsoft OpenJDK
  **17.0.14** y Android SDK **36.1.118** en el perfil del usuario (sin administrador).
- `Lector.App` compila para `net10.0-android` y
  `net10.0-windows10.0.19041.0` con **0 advertencias y 0 errores** (`-warnaserror`).
- Las afirmaciones de «no se puede compilar aquí» que aparecen más abajo son
  históricas (2026-11-29); ya no describen el entorno actual.

### Lote C ejecutado (2026-12-06)

- **INF-3/INF-4** — `LocalStore` centraliza la apertura de conexiones (`OpenConnection`),
  activa WAL y `busy_timeout=5000`, y configura `DefaultTimeout`. Nuevas APIs
  `SetSettings`/`DeleteSettings` escriben varias claves en una sola transacción, de modo
  que `DefaultVoiceId`/`DefaultEngineId` y el perfil activo no quedan a medias.
- **INF-1/INF-5** — `VoiceManager` acepta un `TimeProvider` inyectable para el TTL de
  verificación y serializa las sondas y selecciones por motor con un `SemaphoreSlim`.
  La caché se revalida tras adquirir la compuerta; `_defaultVoiceId` se lee y escribe
  bajo `_stateGate`, y la búsqueda del motor usa `TryGetValue`.
- **Pruebas nuevas (6)** — atomicidad de `SetSettings`, borrado transaccional, lecturas y
  escrituras concurrentes, expiración con reloj falso, sondas solapadas y selección
  durante una verificación. Total verificado en ese lote: **387/387** (299 + 72 + 16).

### Lote D ejecutado (2026-12-06)

- **CORE-1** — `SpeechPlaybackEngine` delega la posición en `PlaybackCursor` y las
  métricas en `PlaybackMetricsRecorder`; `PauseGate` sustituye el `TaskCompletionSource`
  manual. `RaiseStatus` pasa de 7 a 3 parámetros y el motor reduce sus campos de estado.
- **CORE-2/CORE-3** — `RetryPolicy` es la política única de reintentos: el motor directo
  ya no reintenta cancelaciones ajenas y ambos motores comparten backoff y reporte.
  `PlaybackProgress.Fraction` elimina las cinco copias del cálculo de progreso. La
  secuencia de parada sigue siendo específica de cada motor: uno libera la salida de
  audio y el otro el motor nativo, y unificarla ocultaría esas diferencias.
- **CORE-4** — `EmojiProcessingOptions` propaga la cultura desde `TextProcessor`.
- **CORE-5** — Las cinco clases de opciones son `sealed record` con propiedades `init`.
  `ReadingCoordinator` y `CodeReadingEngine` usan `with`; se eliminó el `Clone` manual.
- **CORE-6** — `CodeStructureParser.Classify` delega en `TrySql`, `TryHtml`, `TryCss` y
  `TryAssignment`. `NarrationPolicy.FromOptions` es la única fábrica de la política.
- **Pruebas nuevas (11)** — compuerta de pausa (3), cancelación ajena en el motor directo
  (1) e integridad de las opciones inmutables (7). Total verificado: **398/398**
  (310 + 72 + 16).

### Lote E ejecutado (2026-12-06)

- **CLI-3** — `LectorComposition` (Infrastructure) crea el almacén, el catálogo de voces,
  el coordinador y el importador. La CLI y `MauiProgram` comparten ese grafo y conservan
  su reproductor propio: directo en la consola, con búfer y audio en la app.
- **CLI-4** — `PlaybackSession` concentra el `TaskCompletionSource`, el timeout de 30
  minutos, la salida y la limpieza de la suscripción. Ctrl+C sigue en `Program` porque es
  entrada de consola, no lógica de reproducción.
- **APP-1** — `VoiceOption` y `VoicePresentation` viven en Shared; la reconciliación de
  voces tiene 11 pruebas en Core.Tests. `MainViewModel` acepta delegados opcionales para
  pegar, elegir archivo, despachar al hilo de UI y consultar el hilo, sin cambiar el
  comportamiento de producción.
- **LAYER-1** — `IPlatformAudioSynthesizer` se movió a `Lector.App/Speech` y un guard
  comprueba que Core no lo exponga. `TempAudioFileStream` se mantiene en Core: es
  independiente de plataforma y sus pruebas viven en Core/Infrastructure, que no pueden
  referenciar App sin los workloads MAUI.
- **Pruebas nuevas (21)** — presentación de voces (11), composición compartida (5),
  sesión de consola (4) y guard del contrato de audio (1). Total verificado:
  **419/419** (321 + 78 + 20).

## 0. Estado de partida

- Grafo de ensamblados acíclico y correcto: Shared → (nada); Core → Shared;
  Infrastructure → Core + Shared; CLI/App → Core + Infrastructure. No hay
  `Core → Infrastructure` ni dependencias de plataforma en Core.
- `Lector.App` (MAUI) **no se puede compilar aquí**: sin workloads `maui`/`android`
  ni JDK. Todo lo referido a App es inspección estática.
- Línea base de verificación: la primera ejecución de `scripts/verificar.ps1` falló
  en la compilación de Infrastructure; la segunda terminó completa y en verde
  (incluido el guard de capas). El fallo inicial es **intermitente**, coherente con
  lo documentado en `SECURITY_AUDIT.md` (artefactos `obj/Refint` y una ejecución
  257/258).
- Esa segunda ejecución dejó **1 advertencia** en Infrastructure: `CS8604` en
  `src/Lector.Infrastructure/Adapters/PreferencesStoreAdapter.cs:21`. La afirmación
  de «0 advertencias» (`SECURITY_AUDIT.md:54-56`, `docs/estado-de-etapas.md:12-14`)
  no es verificable porque `Directory.Build.props:8` fija
  `TreatWarningsAsErrors=false` y el script no usa `-warnaserror`.
- Cifra vigente tras los lotes: **419/419** casos (321 Core + 78 Infrastructure +
  20 CLI). Pero una parte importante de los 321 del núcleo sale de un solo archivo
  (`RequirementsCoverageTests.cs`, 54 filas de datos + 15 `InlineData`), así que
  «398» significa casos de datos, no 398 riesgos distintos.

## 1. Hallazgos P0 — corregir primero

### P0-1. `ResumeAsync` puede dejar el pipeline bloqueado para siempre

**Evidencia (verificada por lectura directa):**
`src/Lector.Core/Speech/SpeechPlaybackEngine.cs:247-277`. Si
`_output.ResumeAsync(ct)` lanza `OperationCanceledException`, el filtro
`when (ex is not OperationCanceledException)` de la línea 259 no captura y la
liberación de `_resumeSignal` (líneas 266-270) nunca se ejecuta. Productor y
consumidor siguen esperando en `WaitWhilePausedAsync` (657-667). El token es del
llamador, no el `lifetime` de la sesión, así que no hay salida automática. `PauseAsync`
(214-224) sí hace el manejo correcto.

**Cambio propuesto:** encapsular la compuerta en un `PauseGate` con un único dueño y
liberarla en `finally`. Test de regresión: `ResumeAsync_WithCanceledToken_ReleasesPauseGate`.

### P0-2. El motor directo implementa una segunda máquina de estados sin validar

**Evidencia (verificada por lectura directa):**
`src/Lector.Core/Speech/DirectSpeechPlaybackEngine.cs:27` (`_state`), `:182-206`
(Pause/Resume), `:208-250` (Stop), `:252-263` (`SetState` sin `IsAllowed` ni
generación). Es el motor usado por MAUI y CLI (`MauiProgram.cs:52`, `Program.cs:86`).
Un `StopAsync` concurrente puede terminar en `Stopped` y después `ResumeAsync`
publicar `Playing`; `StopAsync` publica `Stopped` incluso desde `Failed`.

**Cambio propuesto:** reutilizar `PlaybackStateMachine` (no crear otra jerarquía):
`TryTransition(generation, ...)`, `StateOf(generation)` y `TryBeginStop(generation)`,
aceptando una generación en las devoluciones de llamada del worker.
Test: `DirectPlayback_StopAndResumeConcurrently_NeverPublishesPlayingAfterStopped`.

## 2. Hallazgos P1

| ID | Área | Evidencia | Cambio propuesto | Verificación |
|---|---|---|---|---|
| INF-1 | Concurrencia de voces | `VoiceManager.cs:206-260,273-301,314-355`; `_stateGate` no cubre la sonda; `MainViewModel.cs:223` lanza carga sin esperar | `SemaphoreSlim` por `engine.Id` compartido por sonda y selección + *single-flight* de `GetVoicesAsync` | 2 tests: sondas solapadas y selección durante sonda |
| INF-2 | Fallos silenciosos | `PreferencesStoreAdapter.cs:17-32` traga excepciones; el `catch` de `MainViewModel.cs:457-468` nunca se dispara; `AdapterTests.cs:43-62` afirma lo contrario | Quitar el `catch` del adaptador y dejar el manejo en `PersistAsync`, o devolver `Task<bool>`; corregir el test | Test de fallo observable + corrección de `CS8604` |
| INF-3 | Atomicidad SQLite | `VoiceManager.cs:346-354,358-366,381-388`; `LocalStore.cs:56-58,100-101,148-157` (una conexión por sentencia) | `SetSettings`/`DeleteSettings` con `SqliteTransaction`; `ApplyProfile` bajo `_stateGate` | Test de fallo en la segunda escritura |
| INF-4 | SQLite bajo contención | `LocalStore.cs:26-54,62,85,113,136`; sin `busy_timeout` ni WAL | `Default Timeout=5` + `PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000` | Test de N escrituras paralelas + lecturas |
| INF-5 | Reloj no inyectable | `VoiceManager.cs:19-20,202,338-341`; `_defaultVoiceId` sin sincronización; `ContainsKey`+indexador | `TimeProvider` inyectable, `volatile`/lectura bajo gate, `TryGetValue` | Test de expiración con reloj falso |
| INF-6 | Contrato de voz | `VoiceCatalogAdapter.cs:30-33` admite orden de parámetros distinto al de `VoiceManager.cs:331-332` y al contrato `ApplicationServices.cs:21-22` | `VoiceSelectionOptions(RequireVerified, Persist)` en las tres firmas | Tests existentes de selección |
| CLI-1 | Fuga de capa | `Program.cs:11,342` usa `DocumentImporter` estático; la App usa `IDocumentImportService` (`MauiProgram.cs:59`) | Crear `DocumentImportAdapter` en `Initialize()` y tipar el campo como interfaz; tipar `_voiceCatalog` como `IVoiceCatalog` | Guard arquitectónico en `verificar.ps1` |
| CLI-2 | Mensajes al usuario | `UserFacingErrors.cs:21-33` solo conserva `ex.Message` para `InvalidDataException`/`NotSupportedException`; se pierden mensajes redactados en `VoiceManager.cs:99-102`, `WindowsSpeechSynthesizer.cs:93-95`, `AndroidSpeechSynthesizer.cs:285-288` | `UserFacingException` en Shared con rama explícita en `Describe`, o cambiar esos lanzamientos a `NotSupportedException` | Test en `UserFacingErrorsTests.cs` |
| CLI-3 | Composition root duplicado | `Program.cs:28-37,83-97` vs `MauiProgram.cs:25-84` construyen el mismo grafo a mano | Extraer `LectorComposition.Create(dbPath, ISpeechEngine...)` en Infrastructure; **no** unificar el reproductor (CLI usa directo, App usa búfer+audio) | Tests de composición |
| CLI-4 | Sesión en presentación | `Program.cs:374-424`: TCS, timeout de 30 min, Ctrl+C y telemetría | Extraer `PlaybackSession` con `ISpeechPlaybackEngine`, `TextWriter` y `TimeSpan` inyectados | Test con motor falso |
| APP-1 | Testabilidad del VM | `MainViewModel.cs:549,559,583-600`: estáticos MAUI; lógica pura de reconciliación en `:421-455` sin tests | (a) mover `BuildVoiceStatus`/`KeyOf`/`LabelOf`/`StateText` a Shared y testearlos en Core.Tests; (b) delegates opcionales en el constructor | Solo inspección en App |
| CORE-1 | God object | `SpeechPlaybackEngine.cs`: 759 líneas, ~25 campos, 4 mecanismos de sincronización | Extraer `PlaybackCursor`, `PlaybackMetricsRecorder` y `PauseGate`; `RaiseStatus` de 7 a 3 parámetros | `ContinuousPlaybackTests` (21 tests) |
| CORE-2 | Reintentos divergentes | `SynthesisRetry.cs:26-56` vs `DirectSpeechPlaybackEngine.cs:115-135`: el motor directo **reintenta** una cancelación ajena, bug ya corregido en el otro | Extraer `RetryPolicy` compartida | Trasladar `UnrelatedCancellationIsTerminalWithoutRetryOrReport` al motor directo |
| CORE-3 | Código duplicado | `WaitWhilePausedAsync`, `Safe`, `NewTcs`, fracción `(i+1)/total` (5 copias), secuencia de cancelación | `PauseGate` + `PlaybackProgress.Fraction` + helper de parada compartido por composición | Tests de pausa/progreso |
| CORE-4 | Cultura de emojis | `EmojiProcessingOptions` (`ProcessingOptions.cs:42-51`) no tiene `Culture`; el catálogo es solo español | Añadir `Culture` con valor por defecto y propagarlo desde `TextProcessor.cs:46-49` | Test `EmojiProcessorTests` en inglés |
| CORE-5 | Copia manual de opciones | `ProcessingOptions.cs:81-92` (`Clone` de 9 propiedades) + `ReadingCoordinator.cs:59-66` | Convertir opciones en `sealed record` con `init` y usar `with` | Test por reflexión de integridad de propiedades |
| CORE-6 | Métodos monolíticos | `CodeStructureParser.Classify` (~255 líneas) y `StatementNarrator.Narrate` (~278) | Extraer 4 métodos privados (`TryHtml`/`TryCss`/`TrySql`/`TryAssignment`) y una única fábrica de `NarrationPolicy`; **no** crear 15 estrategias | ~60 tests de CodeAnalysis |
| LAYER-1 | Tipos de plataforma en Core | `AudioInterfaces.cs:35-67` (`IPlatformAudioSynthesizer`, duplica ~8 miembros de `ISpeechEngine`) y `Audio/TempAudioFileStream.cs` solo se usan en App | Mover ambos a `src/Lector.App/Speech/`; dejar `ISpeechEngineStateKeeper` en Core (lo usa `VoiceManager`) | `LayerBoundariesTests` + ADR-0001/0003 |
| LAYER-2 | Guards insuficientes | `LayerBoundariesTests.cs:10-30` (2 tests) y `verificar.ps1:60-89` (solo ViewModels) | Ampliar a Shared, CLI (excepto composición), `Views/`, `Speech/`, grafo de `.csproj` y nombres de símbolos prohibidos | `dotnet test` + script |
| QA-1 | Inestabilidad 257/258 | `SECURITY_AUDIT.md:66-67` sin causa cerrada; `ContinuousPlaybackTests.cs:393-419` sondea estado en ventana de 500 ms y `:421-450` mide gaps con `Stopwatch` real | Inyectar `TimeProvider` en `SpeechPlaybackEngine` y sustituir aserciones de reloj por barreras `TaskCompletionSource`; ejecutar con `--logger trx --blame` y 10 repeticiones | Sin aserciones temporales y causa documentada |
| QA-2 | Test sin assertions | `AdapterTests.cs:43-62` solo comprueba que no lanza y codifica el comportamiento de INF-2 como correcto | Añadir assertion de observabilidad del fallo, alineado con INF-2 | Test falla con el comportamiento actual |
| QA-3 | Coordinador sin verificar | `ReadingCoordinator.cs:47-98` solo 2 pruebas de `Prepare`; el `StubPlayback` (`CodeAnalysisRepairTests.cs:463-475`) no registra llamadas | Test que compruebe que texto y código terminan en una única llamada a `PlayAsync` con el mismo `SpokenText` | Cubre el criterio «texto y código comparten motor» |
| QA-4 | Presupuesto solo probado en EPUB | `ImportBudget.cs:18-48`; única prueba de integración en `InfrastructureTests.cs:389-407` | Test de agotamiento concurrente y en PDF/RTF/TXT | Cierra F-04 para los 4 extractores |
| DOC-1 | Afirmación no verificada | `README.md:44` y `docs/estado-de-etapas.md:69`: «texto y código comparten el mismo motor» | Corregir tras QA-3 o documentar la excepción (CLI y fallback MAUI usan el motor directo) | Texto y test coherentes |
| DOC-2 | Guards y CI | `verificar.ps1:60-89` solo mira ViewModels; `Directory.Build.props:8` desactiva errores por warning; 7 lock files sin `--locked-mode` | `-warnaserror`, `--locked-mode`, TRX+blame, guard ampliado, compilar `Lector.Shared` y condicionar `Lector.App` a workloads | Script falla ante regresiones reales |

## 3. Backlog P2 (resumen)

- Core: generación duplicada y sincronización mixta (`_generation`), 5 formas de
  colapsar espacios, resolución de símbolos duplicada, esqueleto de convertidores
  de números, `Error`/`Failed` como sinónimos, tipos internos expuestos, flags
  booleanos en selección de voz, nombres `Process` ambiguos, `TryTransition`
  acepta no-ops.
- Infrastructure: `DocumentImporter` estático y ligado a `System.IO`, `ImportBudget`
  con cobro desigual y `Environment.NewLine` dependiente de plataforma, API muerta
  (`SaveDocument`/`GetSettingKeys`), deriva en el recuento de pruebas.
- CLI/App: `Next()` confunde comandos con valores, fallback numérico inconsistente,
  `CliStatusFormatter` duplicado, eventos `SpeakProgress` nunca disparados, Windows
  no reutiliza el `IAudioOutput` inyectado, mensajes de validación dispersos.
- Documentación: guard ubicado en otro proyecto respecto al spec, ADR-0001 no
  menciona los contratos de aplicación ni la capa de adaptadores.

## 4. Ocho pruebas de alto valor (añadir antes de refundir)

1. `ReadingCoordinator_PlayAsync_ForwardsPreparedTextToInjectedEngine` — texto y
   código llegan en una sola llamada a `PlayAsync` con el mismo `SpokenText`.
2. `ReadingCoordinator_PrepareAsync_HonorsCancellationAndThreshold` — token
   cancelado no invoca al analizador; umbral de 16 000 caracteres.
3. `PlaybackStateMachine_AllStateTargetPairsMatchAllowedMatrix` — 8×8 transiciones
   y generación stale siempre rechazada.
4. `AdaptivePrefetch_HardCapAndNoDeadlockUnderConcurrentConsumption` —
   `Reader.Count <= clamp(PrefetchFragments,1,8)+1` sin productores colgados.
5. `ResumeAsync_WithCanceledToken_ReleasesPauseGate` — regression de P0-1.
6. `DirectPlayback_StopAndResumeConcurrently_NeverPublishesPlayingAfterStopped` —
   regression de P0-2.
7. `ImportBudget_ConcurrentChargesAndCrossExtractorExhaustion` — F-04 en los
   4 extractores y bajo concurrencia.
8. `TempAudioFileStream_CleanupStale_RemovesOnlyOldFilesWithPrefix` — barrido
   documentado en README/ADR-0003 y hoy sin probar.

## 5. Lotes de ejecución recomendados

1. **Lote A — correctitud (riesgo bajo, hacer ya):** P0-1, P0-2, CLI-2, INF-2,
   QA-1, QA-2, QA-3 y sus tests de regresión (tests 1, 2, 5 y 6 de la sección 4).
   No cambian API pública.
2. **Lote B — coherencia de capas:** LAYER-1, CLI-1, LAYER-2 y actualización de ADRs.
   Requiere verificar MAUI por inspección.
3. **Lote C — estado y concurrencia:** INF-1, INF-3, INF-4, INF-5, QA-4 (test 7).
4. **Lote D — simplificación del Core:** CORE-1 a CORE-6 y CORE-2, con los tests
   existentes como red de seguridad.
5. **Lote E — coexistencia de composition roots y sesión:** CLI-3, CLI-4, APP-1.

## 6. Verificación

```powershell
cd "C:\Users\cordero\Desktop\proyecto de texto"
$env:PATH = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"
powershell -File scripts\verificar.ps1
```

Ampliaciones recomendadas al script (DOC-2): `-warnaserror`, `--locked-mode`,
`--logger "trx;LogFileName=..."` con `--blame` y repetición de la suite, ampliar el
guard de capas a CLI/`Views`/`MauiProgram.cs` (lista blanca de composition roots)
y compilación explícita de `Lector.Shared`.

Nota: `verificar.ps1` limpia `bin/`/`obj/`; ejecutar con `$LASTEXITCODE` y repetir
para detectar la intermitencia documentada. Los cambios en `Lector.App` solo pueden
validarse por inspección mientras no haya workloads.

**Estado de los informes:** los cinco agentes entregaron su auditoría. Segunda
ejecución de `verificar.ps1` completada en verde, con 1 advertencia `CS8604`.
