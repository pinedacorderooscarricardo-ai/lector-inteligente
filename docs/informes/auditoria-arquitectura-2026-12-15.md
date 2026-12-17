# Auditoría de arquitectura — revisión posterior al refactor profundo (2026-12-15)

**Alcance:** solución completa (`Lector.Shared`, `Lector.Core`, `Lector.Presentation`,
`Lector.Infrastructure`, `Lector.Cli`, `Lector.App`, las cuatro suites de pruebas,
guards de capas, CI y documentación de arquitectura).
**Método:** lectura directa del árbol y de los `.csproj`, raíces de composición,
ViewModel y coordinadores, CLI, `LocalStore`, vistas MAUI, `scripts/` y CI;
contraste con la auditoría del 2026-12-13, la de deuda técnica del 2026-12-14 y el
refactor profundo del 2026-12-15. **Sin cambios de código en esta pasada.**
**Verificación:** las cifras de compilación/pruebas son las medidas y documentadas
en `docs/estado-de-etapas.md` (actualización 2026-12-15: builds `-warnaserror` 0/0
en las cinco capas net10.0 y en `Lector.App` Windows/Android; **894/894** pruebas:
566 Core + 166 Infrastructure + 28 CLI + 134 App). En esta revisión se
re-ejecutaron, el mismo 2026-12-15, la compilación de `Lector.Presentation`
con `-warnaserror` (0 advertencias, 0 errores) y `scripts/comprobar-capas.ps1`
(todos los guards correctos: límites de UI y presentación, pureza sin MAUI,
composition root de la CLI y grafo de referencias). Las cuatro suites no se
re-ejecutaron en esta pasada; sus cifras son las documentadas en la actualización
del 2026-12-15 de `docs/estado-de-etapas.md`.

## Resumen ejecutivo

La arquitectura en capas está sana y no necesita una reestructuración: el grafo de
dependencias es un DAG hacia `Lector.Shared` (`Shared ← Core ← {Presentation,
Infrastructure} ← {App, Cli}`), la presentación compila sin MAUI, los guards de
capas corren en local y en CI, y el refactor del 2026-12-15 dejó identidad de
sesión, coordinadores completados y tablas únicas en el analizador. Separar más
ensamblados o renombrar proyectos sería churn sin beneficio demostrable hoy.

La deuda residual ya no es de fronteras entre proyectos, sino de cuatro puntos
concretos: **no hay observabilidad** (cero logging en `src/`), **la CLI es una
clase estática intesteable** de 511 líneas, **el constructor de `MainViewModel`
mantiene dos APIs equivalentes** (delegados y puertos de plataforma), y
**`LocalStore` conserva una superficie muerta** (tabla `Documents` y
`GetSettingKeys` que solo ejercitan sus propias pruebas). Sobre todo ello flota el
riesgo ya conocido: el audio real en dispositivo sigue sin medirse, y sin logging
esa validación llegará sin herramientas de diagnóstico.

## Estado actual (síntesis)

| Proyecto | Contenido | Archivos `.cs` |
|---|---|---|
| `Lector.Shared` | Modelos, enums, errores de usuario (12 ficheros, solo BCL) | 12 |
| `Lector.Core` | `Abstractions/` (7), texto, código (22), voz/reproducción (13), audio (4), lectura, configuración | 59 |
| `Lector.Presentation` | `MainViewModel` (997 líneas, 69 miembros enlazables), 5 coordinadores, puertos de plataforma, `ViewModelCommand` | 9 |
| `Lector.Infrastructure` | SQLite (`LocalStore`, 340 líneas), voces, documentos (extractores propios), adaptadores, composición compartida | 17 |
| `Lector.App` | Views MAUI, adaptadores nativos `Speech/` tras `#if`, `Platform/`, raíz de composición | 18 |
| `Lector.Cli` | `Program.cs` estático (511 líneas), parseo, sesión y motor SAPI extraídos | 7 |

## Hallazgos

### ARQ-15-1 · Sin observabilidad: cero logging en todo `src/` — Alta

- **Evidencia:** búsqueda de `ILogger`/`LogDebug`/`LogInformation`/`LogWarning` en
  `src/`: **0 coincidencias**. `MauiProgram.cs:108-110` registra `AddDebug()` solo
  en DEBUG y ningún servicio lo consume. Los fallos salen como eventos
  `ErrorOccurred` con mensajes para la UI (`IVoiceCatalog`, `ISpeechPlaybackEngine`),
  no como diagnóstico. Hay capturas silenciosas: `App.xaml.cs:74-77` traga el
  `AggregateException` del volcado al cerrar; `WindowsAudioOutput.cs:47,56,65`
  devuelve `false`/`TimeSpan.Zero` ante cualquier fallo; `LocalStore.cs:288` usa
  `Debug.WriteLine` (solo visible en depuración) para descartar filas corruptas.
- **Impacto:** la validación pendiente más importante —audio real y silencios
  entre fragmentos en dispositivo— no producirá rastro alguno cuando falle algo.
  `PlaybackMetrics` existe y se expone (`SpeechPlaybackEngine.CurrentMetrics`),
  pero nadie lo vuelca a log ni a pantalla fuera de las pruebas.
- **Propuesta:** puerto mínimo propio en `Lector.Core.Abstractions` (p. ej.
  `IDiagnosticsSink` con nivel, categoría y excepción opcional), implementado en
  Infrastructure delegando en `Microsoft.Extensions.Logging` (la app ya lo trae;
  la CLI a consola). Cablearlo solo en puntos críticos: verificación de voces,
  inicio/fin de sesión de reproducción con métricas (generación, tiempos),
  rechazos de extractores, filas descartadas en `LocalStore` y el volcado al
  cerrar. Sin texto del usuario en los mensajes: solo longitudes, formatos y
  códigos. **No** poner `ILogger<T>` en Core: rompería la pureza sin paquetes de
  la capa net10.0 que costó conseguir el 2026-12-14.
- **Esfuerzo:** M. Es el paso previo natural al hallazgo ARQ-15-5.

### ARQ-15-2 · CLI: `Program` es un dios estático intesteable — Media-Alta

- **Evidencia:** `src/Lector.Cli/Program.cs` (511 líneas) es `internal static`
  con nueve campos estáticos mutables inicializados con `null!` (líneas 25-37).
  `DispatchAsync` (switch en 186-279) mezcla parseo, validación, selección de
  voz, lectura e impresión en `Console`. La suite de CLI solo cubre lo ya
  extraído (`CliCommandLine`, `CliPlaybackCoordinator`, `PlaybackSession`); el
  despacho completo no se puede probar sin una consola real.
- **Divergencia asociada:** la CLI valida la velocidad en `[0.5, 2.0]`
  (`Program.cs:221-222`), mientras la app valida `[0.1, 5.0]`
  (`ReaderSettingsCoordinator.ClampReadingRate`, línea 123). Mismo concepto,
  dos políticas según el host; el tono en CLI está fijado a 1.0 (`Program.cs:409`).
- **Propuesta:** extraer una instancia `CliApp` con `TextReader`/`TextWriter` y
  servicios inyectados por constructor; `Program.Main` queda como guard de
  plataforma + `Initialize()` + el `finally` de liberación en orden inverso que
  ya existe (líneas 70-85), sin cambiar el ciclo de vida. Mover los rangos de
  velocidad/volumen/tono a una constante única en `Lector.Core.Configuration`
  consumida por la CLI y por `ReaderSettingsCoordinator`.
- **Esfuerzo:** M. Riesgo bajo: las 28 pruebas de CLI protegen lo extraído y el
  despacho pasa a ser probado con `StringReader`/`StringWriter`.

### ARQ-15-3 · `MainViewModel`: doble API de plataforma y coordinadores auto-construidos — Media

- **Evidencia:** el constructor (líneas 96-102) recibe 6 dependencias obligatorias
  y 7 opcionales. Para lo mismo hay dos mecanismos: delegados
  (`pasteText`, `pickFile`, `dispatch`, `isMainThread`) y puertos
  (`IClipboardService`, `IFilePickerService`, `IUiDispatcher`), con precedencia
  de los delegados sobre los puertos (líneas 111-140). El uso real de los
  delegados queda reducido a las pruebas (`tests/Lector.App.Tests/Fakes.cs`
  líneas 303-307 y `MainViewModelTests.cs` líneas 371-374). Además, los cinco
  coordinadores se crean con `new` dentro del ViewModel (líneas 142-147), así que
  no son inyectables y solo se prueban a través de él.
- **Impacto:** superficie confusa para quien compone (MAUI usa puertos; las
  pruebas, la vía legacy) y acoplamiento oculto.
- **Propuesta (dos pasos seguros):** (1) migrar los fakes de pruebas a
  implementaciones de los tres puertos; (2) eliminar los parámetros delegado y
  los fallbacks inocuos, dejando un constructor único con puertos obligatorios
  y, para pruebas de coordinación, un constructor `internal` que acepte los
  coordinadores ya construidos. Los 69 miembros enlazables por XAML no cambian.
- **Esfuerzo:** S-M, protegido por la suite de presentación (134 pruebas).

### ARQ-15-4 · Persistencia muerta: tabla `Documents` y `GetSettingKeys` sin llamadores — Media-Baja

- **Evidencia:** `LocalStore.cs:110` crea la tabla `Documents`; `SaveDocument`
  (línea 236) y `GetDocuments` (línea 244) no tienen ningún llamador en `src/`
  (solo se ejercitan en `InfrastructureTests.cs:150-151`). Lo mismo ocurre con
  `GetSettingKeys` (línea 196; único uso en `InfrastructureTests.cs:63-70`).
  `DocumentRecord` (línea 340) solo lo produce el propio `GetDocuments`. La
  actualización de UI del 2026-12-11 omitió el control de historial porque el
  ViewModel no lo ofrece; el ADR-0001 (líneas 33-34) preveía historial y
  posiciones en la base de datos que nunca se conectaron.
- **Impacto:** superficie pública que hay que mantener y migrar en cada cambio de
  esquema sin dar servicio a ningún producto; las pruebas se prueban a sí mismas.
- **Decisión requerida:** (a) cablear el historial de verdad (registrar al
  importar en `DocumentImportCoordinator`, exponer recientes en el ViewModel y
  UI mínima) como funcionalidad, o (b) eliminar tabla, API y pruebas asociadas.
  Con `user_version=1` y sin migraciones reales todavía, borrar ahora es barato.
- **Esfuerzo:** S si se elimina; M si se cablea.

### ARQ-15-5 · Validación en dispositivo pendiente y CI sin emulador — Alta como riesgo

- **Evidencia:** `docs/estado-de-etapas.md` (2026-12-15) declara builds y
  894/894 pruebas, pero mantiene que el audio real y los silencios entre
  fragmentos no se han medido, sin dispositivo ni emulador. El ADR-0003 deja las
  decisiones de Windows/Android sin verificar en hardware y el handoff gapless
  descartado hasta tener dispositivo. `scripts/validacion-audio-dispositivo.ps1`
  es una checklist manual: no automatiza ninguna medición. El CI compila MAUI
  para Windows/Android pero no ejecuta la app (`.github/workflows/ci.yml`
  líneas 108-156). Queda además la incógnita documentada en `ARQUITECTURA.md`
  (§7): si el bootstrap de MAUI cierra el host con `Dispose` en vez de
  `DisposeAsync`, los servicios que solo implementan `IAsyncDisposable`
  lanzarían al cerrar.
- **Propuesta:** ejecutar la checklist de validación en cuanto haya dispositivo;
  cuando exista ARQ-15-1, añadir un job de CI con emulador Android que arranque
  la app y haga una síntesis de humo capturando el log; verificar el método de
  cierre real del host y, si hiciera falta, envolver los servicios
  `IAsyncDisposable` en un adaptador `IDisposable` con espera acotada (patrón ya
  usado en `App.xaml.cs:72`). No es refactor de código: es cerrar evidencia.
- **Esfuerzo:** depende de hardware; el job de CI, S-M tras ARQ-15-1.

### ARQ-15-6 · Duplicación menor en las vistas de la app — Baja

- **Evidencia:** `EffectiveTheme`/`SyncThemeButton`/`OnThemeClicked` están
  duplicados en `MainPage.xaml.cs:101-115` y `SettingsPage.xaml.cs:32-50`. Los
  anchos 232/336 viven a la vez en XAML (`MainPage.xaml:435,521`) y como constantes
  en code-behind (`MainPage.xaml.cs:47-48`). El umbral de vista ancha es 1120 en
  los `AdaptiveTrigger` de XAML (líneas 362, 424), pero el ancho mínimo de ventana
  es 900 (`App.xaml.cs:42`) y el comentario de `App.xaml.cs:33-34` afirma que
  coinciden. La primera medición se fuerza con un `DispatchDelayed` de 250 ms
  (`MainPage.xaml.cs:17-31`).
- **Propuesta:** un único helper de tema para ambas páginas y una única fuente
  para las constantes de layout (constantes referenciadas desde ambos sitios o
  recursos XAML). La lógica de medición en sí no se toca sin dispositivo, como ya
  advirtió la auditoría del 2026-12-13.
- **Esfuerzo:** S.

### ARQ-15-7 · Listas de proyectos duplicadas entre `verificar.ps1`, CI y guards — Baja

- **Evidencia:** la lista de nueve proyectos con `packages.lock.json` se repite en
  `scripts/verificar.ps1:40-50` y en `.github/workflows/ci.yml:43-53`; el CI
  repite además builds (63-69) y suites (79-84). Los límites de capas se verifican
  dos veces: por expresión regular y conteo de llaves en PowerShell
  (`scripts/comprobar-capas.ps1`, 205 líneas) y por tests compilados
  (`LayerBoundariesTests`). Añadir un proyecto exige tocar solución, verificar,
  tres listas del CI y documentación.
- **Propuesta:** derivar las listas en ambos sitios (proyectos con
  `packages.lock.json` presente bajo `src/` y `tests/`) y, a medio plazo, dejar
  una sola fuente de verdad para los guards: o el script deriva de los tests, o
  los tests leen las fuentes y el script queda como atajo local. Mínimo viable:
  generar la lista de proyectos con lock por glob en los dos sitios.
- **Esfuerzo:** S-M.

### ARQ-15-8 · `TreatWarningsAsErrors=false`: la disciplina depende de flags externos — Baja

- **Evidencia:** `Directory.Build.props:8` pone `TreatWarningsAsErrors=false`;
  el `-warnaserror` vive solo en `scripts/verificar.ps1:54` y en el CI
  (líneas 71, 129, 156). Un `dotnet build` directo en el IDE no falla por warnings.
- **Propuesta:** activar `TreatWarningsAsErrors=true` en `Directory.Build.props`
  tras confirmar que los nueve proyectos net10.0 y `Lector.App` en ambas
  plataformas pasan con `-warnaserror` (documentado el 2026-12-15). Si el código
  generado de MAUI aportara warnings ajenos, acotarlos por proyecto en vez de
  apagar la regla global.
- **Esfuerzo:** XS, con verificación completa posterior.

## Lo que no se recomienda tocar

- **Dividir `Lector.Core` en más ensamblados** (p. ej. `CodeAnalysis` aparte):
  los subsistemas están separados por namespaces y suites; el trigger legítimo
  sería el futuro AST/Tree-sitter del ADR-0002, no una ganancia actual.
- **Renombrar `Lector.App.Tests` a `Lector.Presentation.Tests`:** cosmético;
  afecta a solución, CI y scripts sin aportar comportamiento (ya diferido el
  2026-12-13).
- **Mover `PlatformGate` y primitivas de plataforma a Core** para compartirlas
  con la CLI: la enmienda del ADR-0003 (2026-12-15) lo descarta expresamente;
  son tres líneas frente a una API pública nueva.
- **Sustituir los extractores propios** (PDF/DOCX/EPUB/RTF) por librerías: su
  alcance limitado está documentado y rechaza con claridad lo que no cubre; es
  decisión de producto, no de arquitectura.
- **Trocear más `MainViewModel`:** los coordinadores ya existen; el ViewModel es
  una fachada de binding con la superficie enlazable congelada por decisión del
  2026-12-14/15.
- **Segmentación en streaming:** deuda anotada en el ADR-0003; su trigger es una
  limitación de memoria medida en documentos reales, no una intuición.

## Ruta sugerida

| Orden | Acción | Hallazgo | Esfuerzo |
|---|---|---|---|
| 1 | `TreatWarningsAsErrors=true` + verificación completa | ARQ-15-8 | XS |
| 2 | Decidir `Documents`: borrar (o cablear historial como feature) | ARQ-15-4 | S |
| 3 | Puerto de diagnóstico mínimo y cableado en voz/reproducción/almacén | ARQ-15-1 | M |
| 4 | Validación en dispositivo con log; job de emulador en CI; verificar `DisposeAsync` del host | ARQ-15-5 | M (según hardware) |
| 5 | Constructor único del ViewModel (puertos) y coordinadores inyectables en pruebas | ARQ-15-3 | S-M |
| 6 | `CliApp` de instancia + rangos de lectura unificados en Core | ARQ-15-2 | M |
| 7 | Deduplicar tema/layout en vistas; derivar listas de proyectos en scripts/CI | ARQ-15-6, ARQ-15-7 | S |

## Implementación posterior (misma fecha)

El usuario aprobó implementar las mejoras rápidas y el hallazgo ARQ-15-1.
Resultado, verificado en esta sesión:

- **ARQ-15-8 (hecho):** `TreatWarningsAsErrors=true` en `Directory.Build.props`.
  Las cinco capas net10.0, las cuatro suites y `Lector.App` para Windows y
  Android compilan 0 advertencias / 0 errores sin necesidad del flag externo.
- **ARQ-15-4 (hecho, por la vía de borrar):** eliminadas la tabla `Documents`,
  `SaveDocument`/`GetDocuments`/`DocumentRecord` y `GetSettingKeys` de
  `LocalStore`, con sus dos pruebas. (Un trabajo paralelo posterior añadió el
  historial sobre una tabla nueva `ReadingHistory` con esquema v2; no usa la
  API eliminada — verificado por búsqueda en `src/`.)
- **ARQ-15-1 (hecho, mínimo):** puerto `IDiagnosticsSink` en
  `Lector.Core.Abstractions` (con `NullDiagnosticsSink`), sin paquetes nuevos en
  Core/Infrastructure. Cableado solo en embudos únicos: `ReportError` de ambos
  motores de reproducción (reintentos de síntesis y fallo terminal),
  `VoiceManager.ReportError` (verificaciones incluidas), descartes/cuarentena de
  `LocalStore` y fallos de `DocumentImportAdapter` (solo nombre de archivo).
  Adaptadores de host: `MauiDiagnosticsSink` (App → `ILogger`) y
  `ConsoleDiagnosticsSink` (CLI → `stderr`). Dos pruebas nuevas: error de
  síntesis registrado por el motor y fila corrupta registrada por `LocalStore`.
  No cableado, a propósito: métricas al completar la reproducción, el volcado al
  cerrar de la app y los sitios sueltos de error de pausa/reanudación/detención.
- **Sin hacer:** ARQ-15-2 (CLI instanciable), ARQ-15-3 (constructor único del
  ViewModel), ARQ-15-6 y ARQ-15-7 (deduplicaciones menores), y la parte de
  ARQ-15-5 que exige hardware.

Verificación de esta implementación: builds 0/0 en las cinco capas net10.0 y en
`Lector.App` Windows y Android; suites Core 567/567, Infrastructure 164/164, CLI
28/28 y App 134/134 en el momento de la ejecución (893 en total: 894 − 2 pruebas
de la API eliminada + 1 nueva de diagnóstico), más los guards de capas en verde.

**Advertencia de trabajo en paralelo:** durante esta sesión otro trabajo en el
mismo árbol añadió páginas de historial/UI, la tabla `ReadingHistory` (esquema
v2) y pruebas nuevas (`PlaybackSkipTests`, tests de historial: Infrastructure
pasa a 169 y App a 141). Ese trabajo dejó dos pruebas de salto de reproducción
en Core sin terminar (569/571 en el último recuento); no son de esta
implementación, pero el árbol no debe empaquetarse hasta que esa feature cierre.
La expectativa del test de versión de esquema se alineó a v2 en consecuencia.

## Conclusión

Las fronteras entre capas están cerradas y verificadas por dos mecanismos; el
trabajo pendiente no es redibujarlas sino instrumentalizar el sistema (logging),
hacer testeable la CLI, simplificar la construcción del ViewModel y decidir qué
hacer con la persistencia de documentos que nunca se conectó. Con eso, la única
incógnita que quedará será la que ningún refactor puede resolver sin hardware:
cómo suena realmente en dispositivo.
