# Estado de etapas

**Convención:** los estados se actualizan solo con evidencia real de compilación/pruebas.
Auditoría inicial: [`auditoria-tecnica-inicial.md`](auditoria-tecnica-inicial.md).
Decisiones nuevas: [ADR-0003](arquitectura/ADR-0003-sistema-de-audio.md) y
[ADR-0004](arquitectura/ADR-0004-descomposicion-localstore.md).

> **Registro cronológico:** cada sección conserva las cifras de su fecha y las
> antiguas son instantáneas históricas, no estado actual. Para las cifras vigentes
> consulta [`../README.md`](../README.md);
> [`arquitectura/pruebas.md`](arquitectura/pruebas.md) describe la organización de
> las pruebas. Este documento aporta el historial y la evidencia de cada etapa.

## Índice

- [Evidencia base (2026-12-08)](#evidencia-base-2026-12-08)
- [Actualización 2026-12-09 (PROMPTS 01–05)](#actualización-2026-12-09-prompts-0105)
- [Actualización integral PROMPTS 01–07 (2026-12-10)](#actualización-integral-prompts-0107-2026-12-10)
- [Continuación de la integral (2026-12-10, segunda pasada)](#continuación-de-la-integral-2026-12-10-segunda-pasada)
- [Actualización de interfaz según imagen de referencia (2026-12-11)](#actualización-de-interfaz-según-imagen-de-referencia-2026-12-11)
- [Actualización de arquitectura (2026-12-13)](#actualización-de-arquitectura-2026-12-13)
- [Actualización de deuda técnica (2026-12-14)](#actualización-de-deuda-técnica-2026-12-14)
- [Actualización refactor profundo Prompts 2–4 (2026-12-15)](#actualización-refactor-profundo-prompts-24-2026-12-15)
- [Auditoría del motor de audio — PROMPT 09 (2026-12-16)](#auditoría-del-motor-de-audio--prompt-09-2026-12-16)
- [Pruebas de saltos y navegación de audio — PROMPT 11 (2026-12-16)](#pruebas-de-saltos-y-navegación-de-audio--prompt-11-2026-12-16)
- [Integración real de audio (2026-12-17)](#integración-real-de-audio-2026-12-17)
- [Refactorización arquitectónica de la CLI (2026-12-17)](#refactorización-arquitectónica-de-la-cli-2026-12-17)
- [Línea base verificable (2026-12-18, Fase 0)](#línea-base-verificable-2026-12-18-fase-0)
- [Incidente de integridad Git y prevención (2026-12-18)](#incidente-de-integridad-git-y-prevención-2026-12-18)
- [Auditoría integral del motor de reproducción (2026-12-18)](#auditoría-integral-del-motor-de-reproducción-2026-12-18)
- [Evidencia histórica (2026-11-28)](#evidencia-histórica-2026-11-28)
- [Evidencia histórica (2026-11-21, tras la corrección)](#evidencia-histórica-2026-11-21-tras-la-corrección)
- [Fases del documento maestro](#fases-del-documento-maestro)
- [Condición de aceptación](#condición-de-aceptación)
- [Actualización de la segunda intervención (2026-11-21)](#actualización-de-la-segunda-intervención-2026-11-21)
- [Próximos pasos para cerrar la aceptación](#próximos-pasos-para-cerrar-la-aceptación)
- [Actualización PROMPT 02 (2026-11-21) — sistema de voces](#actualización-prompt-02-2026-11-21--sistema-de-voces)
- [Actualización PROMPT 03 (2026-11-21) — motor de reproducción continua](#actualización-prompt-03-2026-11-21--motor-de-reproducción-continua)
- [Actualización PROMPT 04 (2026-11-22) — analizador inteligente de código](#actualización-prompt-04-2026-11-22--analizador-inteligente-de-código)
- [Actualización PROMPT 04.1 (2026-11-22) — reparación integral del analizador](#actualización-prompt-041-2026-11-22--reparación-integral-del-analizador)
- [Revisión de correcciones (2026-11-22) — compilada y probada en net10.0](#revisión-de-correcciones-2026-11-22--compilada-y-probada-en-net100)
- [Corrección de regresiones (2026-11-28)](#corrección-de-regresiones-2026-11-28)
- [Revisión global y correcciones (2026-11-28)](#revisión-global-y-correcciones-2026-11-28)
- [Auditoría del motor de lectura de código (2026-12-08)](#auditoría-del-motor-de-lectura-de-código-2026-12-08)
- [Auditoría integral de seguridad y robustez (2026-12-19)](#auditoría-integral-de-seguridad-y-robustez-2026-12-19)
- [Corrección de pendientes sin hardware (2026-12-20)](#corrección-de-pendientes-sin-hardware-2026-12-20)
- [R-01 y mantenimiento (2026-12-21)](#r-01-y-mantenimiento-2026-12-21)
- [R-02 (2026-12-21)](#r-02-2026-12-21)
- [R-05 (2026-12-21)](#r-05-2026-12-21)
- [Cifrado en reposo y selector de lenguaje (2026-12-21)](#cifrado-en-reposo-y-selector-de-lenguaje-2026-12-21)
- [Cierre de pendientes internos (2026-12-21)](#cierre-de-pendientes-internos-2026-12-21)
- [Setters SAPI bajo la compuerta (2026-12-21)](#setters-sapi-bajo-la-compuerta-2026-12-21)
- [Contraste final de documentación y verificación (2026-12-21)](#contraste-final-de-documentación-y-verificación-2026-12-21)
- [Corrección documental: SQLite cifrado y CVE-2025-6965 (2026-12-21)](#corrección-documental-sqlite-cifrado-y-cve-2025-6965-2026-12-21)
- [Recuperación cuando la clave del almacén no coincide (2026-12-22)](#recuperación-cuando-la-clave-del-almacén-no-coincide-2026-12-22)
- [Cierre de R-11: SQLite3MC 2.8.0 y SQLite 3.54.1 (2026-12-23)](#cierre-de-r-11-sqlite3mc-280-y-sqlite-3541-2026-12-23)
- [Pendientes internos de fase 1 y descomposición de LocalStore (2026-12-24)](#pendientes-internos-de-fase-1-y-descomposición-de-localstore-2026-12-24)

## Evidencia base (2026-12-08)

| Comando | Resultado |
|---|---|
| `dotnet --version` | 10.0.404 (fijado en `global.json`) |
| `dotnet workload list` | ✅ `maui-android` y `maui-windows` 10.0.110 |
| JDK / Android SDK | ✅ Microsoft OpenJDK **17.0.14** y Android SDK **36.1.118** en el perfil del usuario |
| `dotnet build src/Lector.Core/Lector.Core.csproj` | ✅ 0 errores, 0 advertencias |
| `dotnet build src/Lector.Infrastructure/Lector.Infrastructure.csproj` | ✅ 0 errores, 0 advertencias (con `-m:1`) |
| `dotnet build src/Lector.Cli/Lector.Cli.csproj` | ✅ 0 errores, 0 advertencias |
| `dotnet build src/Lector.App/Lector.App.csproj -f net10.0-android -warnaserror` | ✅ 0 errores, 0 advertencias; APK generado |
| `dotnet build src/Lector.App/Lector.App.csproj -f net10.0-windows10.0.19041.0 -warnaserror` | ✅ 0 errores, 0 advertencias; ejecutable generado |
| `dotnet test tests/Lector.Core.Tests` | ✅ **423/423** |
| `dotnet test tests/Lector.Infrastructure.Tests` | ✅ **128/128** |
| `dotnet test tests/Lector.Cli.Tests` | ✅ **23/23** |
| Total | ✅ **574/574** (2026-12-09; suites ejecutadas por separado tras los fixes RTF/audio/código — `scripts/verificar.ps1` quedó interrumpido dos veces por reinicios del servidor, ver informe de la sesión) |
| `scripts/verificar.ps1` | Propaga códigos de salida, limpia `bin/` y `obj/` antes de compilar, compila con `-warnaserror`, **compila `Lector.App` para Android y Windows cuando detecta el entorno**, ejecuta las suites con `--blame-hang-timeout 120s` y verifica que la UI y la CLI respeten sus capas. |
| Pruebas en dispositivo/emulador | ⚠️ Pendientes: no hay dispositivo conectado; la compilación no sustituye la medición de audio real. |

Una ejecución aislada dio un fallo intermitente (257/258) que no se reprodujo en
diez repeticiones; la verificación del 2026-12-08 pasó 441/441 (instantánea
histórica: la tabla superior es la instantánea del 2026-12-08; las actualizaciones
posteriores están debajo). El detalle del estado de seguridad está en
[`../SECURITY_AUDIT.md`](../SECURITY_AUDIT.md); el de la revisión y las correcciones
de 2026-11-28, en
[`informes/revision-codigo-2026-11-28.md`](informes/revision-codigo-2026-11-28.md).

## Actualización 2026-12-09 (PROMPTS 01–05)

Ejecución verificada en este equipo (SDK 10.0.404); sin prueba de audio en dispositivo.

| Encargo | Resultado | Pruebas al cerrar |
|---|---|---:|
| 01 · Continuidad del motor de audio | Auditoría del recorrido texto→audio; test intermitente corregido; abreviaturas respetadas al segmentar | 425 |
| 02 · Sistema de voces | `VoiceProfile` en Shared, contrato `IVoiceProfileStore`, `ApplyProfileAsync` real, CRUD y UI de perfiles, volumen/tono | 584 |
| 03 · Persistencia | Cola FIFO de escritura, `FlushAsync` y volcado al cerrar, carga validada, coherencia voz/perfil | 588 |
| 04 · Pruebas de la App + CI | `tests/Lector.App.Tests` (69) y `.github/workflows/ci.yml` | 657 |
| 05 · Refactor del parser | `CodeStructureParser` 1995→448 líneas en 14 módulos, contrato intacto | 657 |

Informes: `docs/informes/auditoria-continuidad-audio-2026-12-09.md`,
`auditoria-sistema-voces-2026-12-09.md`, `auditoria-persistencia-2026-12-09.md`,
`pruebas-app-y-ci-2026-12-09.md` y `refactor-code-structure-parser-2026-12-09.md`.
PROMPT 06 (arquitectura) y 07 (robustez): cerrados en la auditoría integral siguiente.

## Actualización integral PROMPTS 01–07 (2026-12-10)

Re-auditoría completa de los siete encargos contra el árbol vigente, con
correcciones quirúrgicas sobre la base ya construida (sin reescribir nada).
Informe completo: [`informes/auditoria-integral-prompts-01-07-2026-12-10.md`](informes/auditoria-integral-prompts-01-07-2026-12-10.md).

| Encargo | Resultado de esta pasada |
|---|---|
| 01 · Audio | Pausa/resume serializados con la sesión (F1), resume cancelado conserva `Paused` (F3), sin inversión de pausa en el consumidor (F2), cierre terminal atómico `TryFinish` (F4), dispose de streams blindado (F13), segmentador con longitud real (F15), Windows F5/F6/F9 y Android F9/F17 |
| 02 · Voces | `ApplyProfileAsync` exige voz existente y verificada offline (H1); aplicar perfil ya no miente si la voz no está en el selector (H2); cambios de voz/perfil rechazados durante la lectura (H3); botón «Nuevo» para crear perfiles sin sobrescribir (M9); identidad motor+voz en restauración/aplicación (M1) |
| 03 · Persistencia | BD corrupta en cuarentena con recreación (M6), `user_version=1` idempotente, filas corruptas descartadas por tipo almacenado; volcado al cerrar a 5 s alineado con `busy_timeout` (M4 parcial) |
| 04 · Pruebas App | +8 casos (rechazo en reproducción, reversión al fallar, «Nuevo perfil», errores a `ProfileStatus`, pegado acotado, ctor nulo) |
| 05 · Refactor | Sin cambios estructurales nuevos: `CodeStructureParser` ya dividido; `Lexer`/`StatementNarrator` quedan como candidatos documentados |
| 06 · Arquitectura | Guards textuales extraídos a `scripts/comprobar-capas.ps1` y ejecutados también en CI (antes solo en local) |
| 07 · Robustez | `TypeName` con tope de anidamiento 32, NaN rechazado en perfiles y `SpeechRequest`, timeout de probing = `Unknown`, SAPI sin fuga de gate, sesión CLI sin cuelgue con texto vacío, slider de velocidad alineado al modelo (0.1–5.0) |

| Comando | Resultado |
|---|---|
| Builds Shared/Core/Infrastructure/CLI/App-Windows/App-Android | ✅ 0 advertencias (`-warnaserror`) en las seis compilaciones |
| `dotnet test` Core | ✅ **465/465** (antes 453) |
| `dotnet test` Infrastructure | ✅ **150/150** (antes 141) |
| `dotnet test` CLI | ✅ **25/25** (antes 24) |
| `dotnet test` App | ✅ **77/77** (antes 69) |
| Total | ✅ **717/717** (antes 687), medido en esta máquina el 2026-12-10 |
| `scripts/comprobar-capas.ps1` | ✅ Correcto (UI, CLI y grafo de proyectos) |
| Pruebas en dispositivo/emulador | ⚠️ Pendientes: `adb devices` vacío; los silencios reales entre fragmentos siguen sin medirse |

## Continuación de la integral (2026-12-10, segunda pasada)

Pendientes viables sin hardware, corregidos sobre la integral anterior (detalle en el §11
del informe integral):

| Encargo | Resultado |
|---|---|
| 02 · Voces (M2/M3) | Al arrancar, la voz restaurada queda aplicada al motor (`persist: false`, conserva el perfil activo); la alternativa reconciliada se persiste para no repetir el aviso en cada arranque |
| 01 · Audio (F10 parcial) | Si la reproducción empieza durante la enumeración de voces, el resultado se descarta sin tocar selector ni motor |
| 07 · Importadores | Cancelación cooperativa real dentro de DOCX/EPUB/PDF/RTF (el token llega a los bucles de extracción; antes `Task.Run` lo ignoraba a mitad de trabajo) |
| 05 · Refactor | `Lexer.cs`: la etapa de corte en instrucciones (SQL/CSS/genérico, ~370 líneas con helpers) se extrae a `StatementSplitter.cs`; `SourceLexer.SplitStatements` delega con la misma firma. Suite de Core idéntica (465/465) |

| Comando | Resultado |
|---|---|
| `dotnet test` Infrastructure | ✅ **151/151** (antes 150; nueva: cancelación durante la extracción RTF) |
| `dotnet test` App | ✅ **78/78** (antes 77; nueva: reproducción iniciada durante la enumeración) |
| `dotnet test` Core | ✅ **465/465** tras la extracción del splitter |
| Total | ✅ **719/719** (717 de la integral + 2) |
| Builds | Core ✅ y App-Windows ✅ 0 advertencias (Android sin cambios de plataforma en esta pasada: el código compartido ya compiló en ambas) |
| Pruebas en dispositivo | ⚠️ Siguen pendientes (sin hardware): F7/F8/F23 y la medición de silencios requieren dispositivo |

## Actualización de interfaz según imagen de referencia (2026-12-11)

La UI de `Lector.App` se rehízo siguiendo la imagen
[`docs/referencias/imagen-referencia-ui-2026-12-10.jpeg`](referencias/imagen-referencia-ui-2026-12-10.jpeg)
(antes en la raíz del repositorio): paleta roja granate/dorada/crema,
barra lateral roja, cabecera del documento, paneles «Modos de lectura» y «Voz y
reproducción» y reproductor inferior. En ventana ancha (≥1120 px) se reproduce ese
layout; en estrecha (móvil) las mismas secciones —plantillas `DataTemplate` compartidas
con el mismo `BindingContext`— se apilan en columna desplazable. Nuevas propiedades del
ViewModel: `DocumentHeaderTitle/Meta` (archivo importado sin editar, con tamaño y formato),
`DocumentStatsText`, `ShowWelcome`, zoom del editor A−/A+ persistido
(`ReaderZoom/ReaderFontSize/ReaderZoomText`, comandos `ZoomIn/OutCommand`),
`OfflinePillText`, `ProgressText` y `HasCurrentText`. Pastilla de tema claro/oscuro y
«Acerca de» funcionales en la barra lateral.

Sin cambios en Core/Infrastructure/CLI y sin controles decorativos: se omitieron los que
la imagen sugiere pero el ViewModel no ofrece (Historial, anterior/siguiente, pantalla
completa, compartir); los botones de ventana los aporta Windows. Verificado en este
equipo el 2026-12-11: `Lector.App` Windows y Android con `-warnaserror` ✅ 0/0;
`Lector.App.Tests` ✅ 86/86 (8 nuevas de presentación); `scripts/comprobar-capas.ps1` ✅.
Las demás suites no se reejecutaron (sin cambios en esas capas): las cifras vigentes
siguen siendo 465/151/25, total 727/727. La captura visual de la app en ejecución quedó
pendiente: este equipo no tiene registrado el Windows App Runtime 1.8 a nivel de máquina
(`0x80040154` al arrancar; los MSIX por usuario se instalaron, pero el DDLM exige licencia
de desarrollador/elevación), la misma limitación de ejecución ya documentada en el README.

## Actualización de arquitectura (2026-12-13)

Revisión de la estructura de proyectos, raíces de composición, contratos y guards.
Informe completo: [`informes/auditoria-arquitectura-2026-12-13.md`](informes/auditoria-arquitectura-2026-12-13.md).

| Área | Resultado |
|---|---|
| Presentación | Nueva `Lector.Presentation` (net10.0) con `MainViewModel`; `Lector.App` y `Lector.App.Tests` la referencian como ensamblado. Se eliminó el enlace de fuente y la duplicación de paquetes MAUI en las pruebas; las pruebas de presentación ya no referencian Infrastructure. |
| Raíz de composición | `App` recibe `Func<AppShell>` en lugar de `IServiceProvider`: creación diferida sin localizador de servicios. |
| Contratos | `VoiceManager.SelectAvailableAsync` usa el mismo orden (`requireVerified`, `persist`, `ct`) que `IVoiceCatalog`; el adaptador ya no reordena parámetros. |
| Afinidad de hilo | `MainViewModel` ya no usa `ConfigureAwait(false)` en rutas que actualizan propiedades enlazadas. |
| Dependencias | `Lector.Cli` usa `System.Speech` 10.0.15, la misma versión que la app. |
| Guards y CI | `comprobar-capas.ps1` recorre también Presentation y su grafo; `verificar.ps1` y CI restauran/compilan el nuevo proyecto; `LayerBoundariesTests` valida sus referencias. |

| Comprobación | Resultado |
|---|---|
| `dotnet build src/Lector.Presentation` con `-warnaserror` | ✅ 0 errores, 0 advertencias |
| Compilación de CLI y de las cuatro suites con `-warnaserror` | ✅ 0 errores, 0 advertencias |
| `dotnet test` (4 suites, `--no-build`) | ✅ **727/727** (465 Core + 151 Infrastructure + 25 CLI + 86 App) |
| `Lector.App` Windows (`-warnaserror`) | ✅ 0 errores, 0 advertencias |
| `Lector.App` Android (`-warnaserror`) | ⚠️ Reintento 2026-12-13 agotó 20 min en empaquetado sin errores; última compilación correcta registrada: 2026-12-11. |
| `scripts/comprobar-capas.ps1` | ✅ UI, presentación, CLI y grafo de referencias |
| Locks de los 9 proyectos (`--locked-mode`) | ✅ |

## Actualización de deuda técnica (2026-12-14)

Refactorización en 11 fases sobre la instantánea Git `132c9e4` (que conserva los cambios
previos del árbol de trabajo). Informe completo con evidencia antes/después y deuda
aceptada: [`informes/auditoria-deuda-tecnica-final.md`](informes/auditoria-deuda-tecnica-final.md).

| Área | Resultado |
|---|---|
| `MainViewModel` | 1 161 → 935 líneas; lógica extraída a 5 coordinadores reales en `Lector.Presentation/Coordination`; 69 miembros públicos con nombres/firmas enlazables por XAML conservados (comandos vía `ICommand` propio). |
| Presentación sin MAUI | `Lector.Presentation` sin `PackageReference` (antes 2 paquetes MAUI); lock 148 → 16 líneas; `App.Tests` sin paquetes MAUI (lock 246 → 114 líneas). Puertos `IClipboardService`, `IFilePickerService`, `IUiDispatcher`; implementaciones reales en `Lector.App/Platform` y factoría explícita en `MauiProgram`. |
| `VoiceManager` | 646 → 222 líneas + 4 colaboradores (`VoiceEngineRegistry`, `VoiceVerificationService`, `VoiceCatalogReader`, `VoicePersistence`); fachada pública, caché de verificación y perfiles intactos. |
| Pruebas y guards | 17 pruebas nuevas de coordinadores + 1 de pureza de presentación; guard `Assert-PresentationPurity` en `comprobar-capas.ps1`; total **755/755**. |
| Analizadores | `.editorconfig` de estilo sin supresiones; pasada `AnalysisMode=Recommended` 30 → 16 en Shared/Core/Infrastructure/Presentation y 4 → 1 en CLI (17 corregidos, 17 restantes documentados). |

| Comprobación | Resultado |
|---|---|
| `dotnet restore` bloqueado (9 proyectos con lock) | ✅ 9/9 sin NU1004 |
| Builds Shared/Core/Infrastructure/Presentation/CLI y 4 suites con `-warnaserror` | ✅ 0 errores, 0 advertencias en los 9 |
| `dotnet test` Core / Infrastructure / CLI / App | ✅ **466 + 161 + 25 + 103 = 755/755** |
| `scripts/comprobar-capas.ps1` | ✅ EXIT=0 (incluye pureza de presentación sin MAUI) |
| `Lector.App` Windows (`-warnaserror`) | ✅ 0 errores, 0 advertencias (2026-12-14) |
| `Lector.App` Android (`-warnaserror`) | ⚠️ Reintento 2026-12-14: compiló hasta `Lector.App.dll` sin errores y se detuvo a los 5 min en el empaquetado; el intento 2026-12-13 agotó 20 min. Última compilación correcta registrada: 2026-12-11. |
| Pruebas en dispositivo/emulador | ⚠️ Pendientes: sin dispositivo ni emulador; audio real y continuidad audible sin medir |

## Actualización refactor profundo Prompts 2–4 (2026-12-15)

Cinco agentes en paralelo con propiedad exclusiva de archivos e integración del
coordinador. Informes: [`informes/refactor-mainviewmodel.md`](informes/refactor-mainviewmodel.md),
[`informes/refactor-motor-audio.md`](informes/refactor-motor-audio.md) (incluye la mitad de
plataformas) y [`informes/refactor-analizador-codigo.md`](informes/refactor-analizador-codigo.md)
(incluye lexer/detector/parsers).

| Área | Resultado |
|---|---|
| `MainViewModel` | 935 → 997 líneas (el crecimiento son guardas de concurrencia y cancelación documentadas; no entró lógica nueva al ViewModel). Los 5 coordinadores ya existían y se completaron, no se recrearon: criterio único de «sonando» en `PlaybackPresentationCoordinator`, rangos de clamp únicos en `ReaderSettingsCoordinator`, cancelación propagada desde `Dispose`, anti-reentrada en `ViewModelCommand`, guardados de preferencias serializados y resultados obsoletos descartados. Sin cambios en XAML ni en DI. |
| Audio (Core/CLI) | Identidad de sesión única en `PlaybackSessionHandle` (generación + CTS + reserva con dueño único, liberación exactamente una vez); pipeline sin tareas abandonadas (`Task.WhenAny` + `WhenAll`); reintentos coherentes: permanentes (`ArgumentException`, `NotSupportedException`) sin reintentar y cancelación del llamador terminal también durante el backoff. Búfer verificado acotado: con el consumidor bloqueado la síntesis se estabiliza en `prefetch + 1 = 3` fragmentos. |
| Audio (plataformas) | Primitivas `PlatformGate`, `SpeechStreamCopier` y `RotatingStopTokenSource` en `Lector.App/Speech`; carrera de `Stop()` en el fallback de `MauiSpeechEngine` corregida; `SapiSpeechEngine` con liberación segura y `DisposeAsync` acotado a 2 s. `VoiceManager` conserva su coordinación (sin segundo locking): solo `SelectDefaultAsync` deja de bloquear enumerando voces durante la lectura. |
| Analizador (narradores) | `StatementNarrator.Narrate` 459 → 54 líneas (cinco manejadores por grupo: declaraciones, definiciones, flujo, asignaciones/llamadas/retornos, marcado); política única de pronunciación en `CodeVocabulary` (53/53 operadores y 32/32 palabras clave idénticos a `HEAD`). Comportamiento fijado palabra a palabra por caracterización previa (19/19) antes de refactorizar. |
| Analizador (lexer/parsers) | Tabla única `KeywordTable` compartida por lexer y detector (equivalencia exacta sobre las 95 reservadas y la evidencia del detector). Dos correcciones demostradas con prueba: alias de idioma roto (`@miVariable` con `"C#"` producía `Other('@') + Identifier`) y `TryAssignment` cuadrático (140.759 ms → 12 ms con n=16000). `ParsedStatement` y la narración, intactos. |
| Integración | `PlaybackStatus.SessionGeneration` aditivo emitido por ambos motores y filtrado en la CLI; contrato `ISpeechEngine` documentado (token honrado sobre la síntesis nativa, `Stop()` repetible); la CLI aflora el fallo retenido al detener/salir; `RestoreStateAsync` de Windows asigna ya bajo la compuerta. `SynthesisRetryTests.cs` quedó corrupto a NULs en el trabajo paralelo: restaurado desde `HEAD` y recreadas sus 3 pruebas del prompt de audio. |

| Comprobación | Resultado |
|---|---|
| `dotnet restore` bloqueado (9 proyectos con lock) | ✅ 9/9 sin NU1004 |
| Builds Shared/Core/Infrastructure/Presentation/CLI con `-warnaserror` | ✅ 0 errores, 0 advertencias |
| `Lector.App` Windows (`-warnaserror`) | ✅ 0 errores, 0 advertencias (2026-12-15) |
| `Lector.App` Android (`-warnaserror`) | ✅ 0 errores, 0 advertencias (2026-12-15; completa tras los intentos fallidos de 2026-12-13/14 anotados arriba) |
| `dotnet test` Core / Infrastructure / CLI / App | ✅ **566 + 166 + 28 + 134 = 894/894** (antes 755; ninguna prueba eliminada) |
| `scripts/comprobar-capas.ps1` | ✅ EXIT=0 (UI, pureza de presentación sin MAUI, CLI, grafo) |
| Pruebas en dispositivo/emulador | ⚠️ Siguen pendientes: sin dispositivo; el audio real y los silencios entre fragmentos no se han medido |

Nota de verificación: la primera corrida de `scripts/verificar.ps1` se detuvo en
la suite del núcleo (565/566) por un timeout en una prueba nueva del integrador
(el doble bloqueaba su primer `Speak` sin liberarlo); corregida la prueba, se
reprobó en solitario (1/1) y se ejecutaron las cuatro suites completas y las
guardas de capas con los resultados de la tabla. Como solo cambió código de
prueba tras aquella corrida, los builds de producción se dan por válidos sin
repetir los ~17 min de compilación MAUI (detalle en los informes).

## Auditoría del motor de audio — PROMPT 09 (2026-12-16)

Informe completo: [`informes/auditoria-motor-audio-2026-12-16.md`](informes/auditoria-motor-audio-2026-12-16.md).

| Área | Resultado |
|---|---|
| SAPI (CLI) | Defaults neutros `1.0` (antes volumen/tono `0.0`), rechazo de `NaN`/infinito, `RestoreStateAsync` atómica bajo una sola compuerta y enumeración de voces serializada con selección/síntesis. |
| Motor directo | Valida la petición antes de crear sesión o reservar el sintetizador; el texto vacío termina en `Idle` sin estados transitorios. |
| Motor con búfer | Los fallos al liberar streams descartados del canal se reportan como `SpeechError` recuperable; el drenaje y la limpieza continúan. |
| Adaptadores nativos | Android cierra su `MediaDataSource` en `finally`/error/liberación; Android y Windows cubren con `_stopVersion` la ventana entre la compuerta y las tareas de finalización; limpieza completa en `catch`/`DisposeAsync`. |
| Limpieza CLI | `RunCleanupStepsAsync` ejecuta los cinco pasos aunque uno falle, reporta cada error y no sustituye el error original de `Main`. |
| Pruebas nuevas | 9 en Core (validación del motor directo + reporte de liberación) y 6 en CLI (estado SAPI + secuencia de limpieza). |
| `dotnet test` Core / Infrastructure / CLI / App | ✅ **580 + 169 + 34 + 141 = 924/924** (primera pasada, 2026-12-16; sin eliminar pruebas previas). |
| Verificación posterior | ✅ **629 + 169 + 34 + 145 = 977/977** (segunda pasada tras PROMPT 11 y las 4 pruebas de retención; ver informe). |
| `scripts/comprobar-capas.ps1` | ✅ EXIT=0 (UI, pureza de presentación, CLI y grafo). |
| `Lector.App` Windows (`-warnaserror`) | ✅ 0 errores, 0 advertencias (2026-12-16). |
| `Lector.App` Android (`-warnaserror`) | ✅ 0 errores, 0 advertencias (2026-12-16, primera y segunda pasada), tras limpiar artefactos Android corruptos por un reinicio del entorno; no fue un fallo de código. |
| Pruebas en dispositivo/emulador | ⚠️ Siguen pendientes: sin `adb` ni dispositivo; audio real y silencios entre fragmentos sin medir. |

## Pruebas de saltos y navegación de audio — PROMPT 11 (2026-12-16)

Informe completo: [`informes/pruebas-saltos-navegacion-2026-12-16.md`](informes/pruebas-saltos-navegacion-2026-12-16.md).

| Área | Resultado |
|---|---|
| Contrato de posición | `PlaybackStatus` expone párrafo, total de párrafos, rango de caracteres en `SpokenText` y tiempo dentro del fragmento; `LinguisticSegmenter` aporta párrafos comprimidos y `ParagraphNavigation` resuelve destinos con fallback seguro. |
| Saltos por fragmento y párrafo | `SkipParagraphAsync` añadido a ambos motores; `SkipAsync` con recorte seguro en `long`; corregido `PlaybackCursor.Reset` que reiniciaba en el fragmento 0 tras un salto. |
| Concurrencia y cola | Última solicitud válida gana; sesiones obsoletas no reproducen ni sobrescriben; cola antigua drenada/liberada; prefetch reinicia en destino; `Completed` sin duplicados ni pérdidas. |
| Interfaz | `MainViewModel` filtra estados por `SessionGeneration`; botones de avance/retroceso, pausa, indicador y prueba de extremo a extremo con motor real y proveedores simulados. |
| Corrección adicional | `SpeechPlaybackEngine` publica `Buffering` antes de arrancar productor/consumidor: con proveedor síncrono, `Buffering` sobrescribía `Playing` y la UI quedaba en «Cargando…». |
| Pruebas nuevas | 49 (45 en Core: 19 navegación, 4 posición, 8 concurrencia, 4 cola, 10 límites; 4 en App de integración UI/motor), más kit determinista `SkipTestKit` y ajustes en fakes. |
| `dotnet test` Core / App / CLI / Infrastructure | ✅ **625 + 145 + 34 + 169 = 973/973** (medido 2026-12-16; sin eliminar pruebas previas). |
| `scripts/comprobar-capas.ps1` | ✅ EXIT=0 (UI, presentación, CLI y grafo). |
| `Lector.App` Windows (`-warnaserror`) | ✅ 0 errores, 0 advertencias (2026-12-16; compilación correcta). |
| `Lector.App` Android (`-warnaserror`) | ✅ 0 errores, 0 advertencias (2026-12-16; compilación correcta). |
| Validación Android/Windows real | ⚠️ Pendiente: `adb devices` sin dispositivos y emulador Android no instalado; pruebas actuales simuladas (proveedores TTS/audio falsos), sin medición acústica ni ejecución con proveedores nativos reales. |

## Integración real de audio (2026-12-17)

Informe completo: [`informes/integracion-audio-2026-12-17.md`](informes/integracion-audio-2026-12-17.md).

| Área | Resultado |
|---|---|
| Infraestructura | `Lector.Integration.Core`/`Support` incorporados a la solución (antes no compilaban ni estaban en CI) y nuevo `Lector.Integration.Windows` (`net10.0-windows`) con las fuentes de producción de la app enlazadas sin modificar. |
| Windows real | ✅ **30/30** (reejecutado 2026-12-18 UTC): SAPI real (voces, selección, síntesis WAV con señal, velocidad/volumen, texto extenso, cancelación, `Stop`, liberación), pipeline completo, adaptador Windows de la app, `WindowsAudioOutput` (MediaPlayer), reproducción directa y captura loopback WASAPI (D-20 tono de calibración medido a 1000 Hz; D-21 pipeline SAPI de 3 fragmentos con salida real). |
| Validación objetiva (FASE H) | ✅ Captura loopback WASAPI compartida sobre el endpoint por defecto (`WasapiLoopbackCapture`, solo pruebas). En este equipo virtual el endpoint marca discontinuidades y pérdidas de fotogramas (D-20: 19 paquetes/190 ms; D-21: 74 paquetes/680 ms), registradas en la evidencia; no se evalúa calidad perceptual. Evidencia: `tests/artifacts/integracion/20261217-203046-9052d5/`. |
| Android real | ⚠️ **No ejecutado**: sin dispositivo ni emulador; requiere proyecto de instrumentación y hardware. |
| Errores encontrados | 1 carrera de cancelación real en `WindowsSpeechSynthesizer` (corregida), 7 expectativas obsoletas y un `using` que impedían compilar la suite de integración existente, y un bloqueo del host con la primera versión combinada de la prueba de estabilidad (reescrita y acotada). |
| CI | Las clases A y B se ejecutan en `.github/workflows/ci.yml` y `scripts/verificar.ps1`; la clase D (hardware de audio, 8 escenarios incluidos los de loopback) se ejecuta solo en equipos con endpoint y queda excluida de CI. |

## Refactorización arquitectónica de la CLI (2026-12-17)

Informe completo: [`informes/refactor-cli-2026-12-17.md`](informes/refactor-cli-2026-12-17.md) y
[`arquitectura/cli.md`](arquitectura/cli.md).

| Área | Resultado |
|---|---|
| Estructura | `Program` queda como entrada mínima; `CliRuntime` es el composition root; `CliApplication` despacha y posee el estado; `Commands/`, `Services/`, `Presentation/` y `Configuration/` separan responsabilidades. |
| Estado | Se elimina el estado global estático de `Program`: las preferencias persistentes (voz, velocidad, volumen) y el estado por comando viven en `CliApplication`. |
| Desacoplamiento | Las solicitudes de reproducción pasan por `ISpeechPlaybackEngine`, la voz por `IVoiceCatalog` y la lectura por `ReadingCoordinator`; no se duplica el motor de audio. |
| Extensibilidad | Registro de comandos por nombre/alias y ayuda generada; añadir un comando no modifica el despachador. |
| Pruebas | ✅ **84/84** en `Lector.Cli.Tests` (34 previas conservadas + 50 nuevas con dobles, sin SAPI ni consola real), verificado el 2026-12-17 con el SDK 10.0.404. |

## Línea base verificable (2026-12-18, Fase 0)

Informe completo: [`informes/linea-base-2026-12-18.md`](informes/linea-base-2026-12-18.md).
Run `20261218-061607-bb4a7fd` sobre `bb4a7fd` (rama `main`), árbol de trabajo sucio
(23 ficheros modificados, +678/−191, más ficheros nuevos sin seguimiento; no se revirtió
ni confirmó nada), SDK 10.0.404 y workloads MAUI 10.0.110.

| Suite / paso | Resultado |
|---|---|
| 12 restauraciones `--locked-mode` | ✅ 12/12 |
| Builds Release `-warnaserror` Shared/Core/Infrastructure/Presentation/CLI | ✅ 5/5 |
| `Lector.Core.Tests` | ✅ **652/652** |
| `Lector.Infrastructure.Tests` | ✅ **182/182** |
| `Lector.Cli.Tests` | ✅ **84/84** |
| `Lector.App.Tests` | ✅ **145/145** |
| `Lector.Integration.Core` (clase A) | ✅ **21/21** |
| `Lector.Integration.Windows` (clases B+D) | ⚠️ **29/30**: falla D-02 (`WindowsAudioOutput.cs:174`, intermitente: 3 fallos en 4 ejecuciones) |
| `Lector.App` Windows Release `-warnaserror` | ❌ 168 errores XamlC (`XC0022`, `XC0618`) |
| `Lector.App` Android Release `-warnaserror` | ❌ 168 errores XamlC (`XC0022`, `XC0618`) |
| Integración Android / dispositivo | ⚠️ No ejecutada: `adb` muestra `129821553C002373 unauthorized`; sin emulador |
| Evaluación perceptual manual | ⚠️ No ejecutada: requiere escucha humana |

Total de pruebas ejecutadas: **1113/1114** (6 suites; 1063 unitarias + 21 integración
Core + 30 integración Windows). Evidencia cruda en
`tests/artifacts/baseline/20261218-061607-bb4a7fd/` (manifiesto, logs y TRX; ignorada
por Git). Los TRX de `TestResults/` (2026-12-06 a 12-15) y los runs de integración
`20261217-*` quedan como históricos.

## Incidente de integridad Git y prevención (2026-12-18)

Informe completo: [`informes/incidente-integridad-git-2026-12-18.md`](informes/incidente-integridad-git-2026-12-18.md).

| Área | Resultado |
|---|---|
| Causa | 21 cierres inesperados en 10 días (evento 6008); batería con 2.901/41.440 mWh (~7 %) y un bloque defectuoso del HDD el 16/12. Varios metadatos de worktrees quedaron a cero tras los cortes. |
| Reparación | Índices de `analyzer-lexer`/`narration`/`parsers` reconstruidos desde `HEAD` (0 cambios previos); worktree administrativo huérfano eliminado; `ORIG_HEAD` y `.git/info/refs` regenerados; copia en `%TEMP%\opencode\git-repair-backup-20261218-100746`. |
| Verificación | `git fsck --full` y `git maintenance run --task=geometric-repack` con código 0; 17 worktrees con `git status` correcto; sin ficheros a cero. |
| Prevención | `core.fsync=all` y `core.fsyncMethod=fsync` locales; nuevo `scripts/verificar-git.ps1`; batería baja pasa a hibernar al 20 % y crítica al 10 %. |
| Pendiente | Sustituir batería, revisar disco con `chkdsk`/SMART y confirmar respaldo externo. El software no puede evitar un corte eléctrico. |

## Auditoría integral del motor de reproducción (2026-12-18)

Informe completo: [`informes/auditoria-motor-reproduccion-2026-12-18.md`](informes/auditoria-motor-reproduccion-2026-12-18.md).

| Área | Resultado |
|---|---|
| Problemas corregidos | 7 (R1–R7): espera de fin con referencia local y pausa/reanudación confirmadas por evento en `WindowsAudioOutput`; cierre terminal único (`TryCompleteStop`); limpieza en fallo de configuración; cancelación de sesión tolerante a callbacks ajenos; token respetado en Pause/Resume del motor directo; diagnóstico estructurado por sesión. |
| Evidencia del fallo de pausa | D-02 falló en la suite completa (`El reproductor de Windows no pudo pausar…`) y pasó aislado; corregido y reverificado. |
| Pruebas | ✅ **1123/1123**: Core 661, CLI 84, App 145, Infrastructure 182, Integración Core 21, Integración Windows 30. 9 pruebas nuevas, ninguna eliminada. |
| Compilación | ✅ `Lector.App` Windows y Android Debug con `-warnaserror`: 0 advertencias, 0 errores. |
| Guardas | ✅ `scripts/comprobar-capas.ps1` completo (UI, presentación, CLI y grafo de referencias). |
| Pendiente | Ventana pausa/inicio de fragmento (documentada, no ocultada); bloqueo histórico del patrón combinado sin reproducir; Android real sin dispositivo; validación perceptual humana. |

## Evidencia histórica (2026-11-28)

| Comando | Resultado |
|---|---|
| `dotnet test tests/Lector.Core.Tests` | ✅ 238/238 |
| `dotnet test tests/Lector.Infrastructure.Tests` | ✅ 49/49 |
| `dotnet test tests/Lector.Cli.Tests` | ✅ 15/15 |
| Total | ✅ 302/302 |

## Evidencia histórica (2026-11-21, tras la corrección)

| Comando | Resultado |
|---|---|
| `dotnet --version` | 10.0.404 |
| `dotnet workload list` | **Sin cargas instaladas** (ni `maui`, ni `android`, ni JDK) |
| `dotnet build src/Lector.Core/Lector.Core.csproj` (net10.0) | ✅ 0 errores, 0 advertencias |
| `dotnet build src/Lector.Infrastructure/Lector.Infrastructure.csproj` (net10.0) | ✅ 0 errores, 0 advertencias (sin NU1903 tras SQLite 10.0.15; entonces el motor era `e_sqlite3`; desde R-06 es SQLite 3.39.2, ver R-11) |
| `dotnet test tests/Lector.Core.Tests` (net10.0) | ✅ **122/122** superados (segunda intervención) |
| `dotnet test tests/Lector.Infrastructure.Tests` (net10.0) | ✅ **16/16** superados (segunda intervención) |
| `dotnet build src/Lector.App -f net10.0-windows10.0.19041.0` | ⚠️ Bloqueado por descarga NuGet de `Microsoft.Windows.SDK.NET.Ref.10.0.19041.57` (`ResponseEnded`); MA002 corregido con `Microsoft.Maui.Controls` 10.0.110. |
| `dotnet build src/Lector.App -f net10.0-android` | ⚠️ **No ejecutable**: falta carga `android` y JDK. No se declara terminado. |
| Pruebas de audio en dispositivo | ⚠️ **No realizadas**: requiere dispositivo con la app instalada. |

## Fases del documento maestro

| Fase | Estado | Alcance real |
|---|---|---|
| 1. Auditoría | ✅ Completada | Informe con 30+ hallazgos, gravedad, archivos, dependencias y soluciones. Sin tocar código. |
| 2. Sistema de audio | ✅ Implementado y compilado en plataforma / ⚠️ sin prueba en dispositivo | `SynthesizeAsync` real en Windows (stream WinRT) y Android (`SynthesizeToFile` + temporales acotados); `IAudioOutput` con `MediaPlayer`; `SpeechPlaybackEngine` conectado en DI; cola acotada, pregeneración, drenaje y liberación de streams, silencios a cero, `StopAsync` asíncrono. Ver ADR-0003. |
| 3. Pausa / reanudación | ✅ Implementado y probado en núcleo | Máquina de estados (Idle/Preparing/Playing/Paused/Stopped/Failed), posición, pausa sin destruir el fragmento (stream) y pausa diferida (directo); pruebas de interrupción, reanudación, detención rápida y liberación. |
| 4. Sistema de voces | ✅ Implementado | `VoiceId` resuelto contra el motor nativo; velocidad/tono/volumen aplicados; verificación real por síntesis de prueba con caché; perfiles persistidos y aplicables desde la UI; voces de red no marcadas como offline. |
| 5. Símbolos | ✅ Implementado y probado | Catálogo ampliado (paréntesis, corchetes, llaves, comillas, barras, guiones, operadores y signos matemáticos); tres modos coherentes; negativos, decimales, identificadores, URLs, correos y cadenas protegidos; prueba por carácter. |
| 6. Configuración en UI | ✅ Implementado | `SymbolMode`, `EmojiMode`, `NumberMode`, `CodeReadingMode`, `SelectedVoiceOption`, `ReadingRate`, `ReadingCulture` enlazados y propagados a los procesadores; botones Pausa/Reanudación. |
| 7. Analizador de código | ✅ Mejorado (PROMPT 04) | Lexer propio, parser estructural sobre tokens, detección con confianza/ambigüedad para 14 lenguajes, cadenas y comentarios indivisibles, modos natural/explicación/técnico, caché LRU y lectura asíncrona. Ver [`informes/analizador-inteligente-codigo.md`](informes/analizador-inteligente-codigo.md). |
| 8. Importación de documentos | ✅ Implementado | TXT/código, DOCX y EPUB (ZIP+XML), RTF (parser propio) y PDF (streams FlateDecode, fuentes Type0 con `/ToUnicode` de uno o dos bytes y objetos comprimidos en `/ObjStm`); archivo original intacto. Se rechazan con mensaje explícito los PDF escaneados, cifrados o con Type0 sin un mapa Unicode utilizable. |
| 9. Pruebas | ✅ Ampliadas | Audio, orden de fragmentos, pregeneración, pausa/reanudación, estados, símbolos por carácter, emojis, números, code analysis, documentos, SQLite, voz offline, perfiles, composición compartida y sesión de consola. **Las cifras de esta fila y de las siguientes (574, 441, 398, 362, 302, 122/16/138) son instantáneas históricas**: el conteo vigente se publica en `docs/informes/` y en los TRX de cada ejecución. |
| 10. Limpieza y calidad | ✅ Completado | TFM alineado a net10.0 (LTS instalado); la actualización a SQLite 10.0.15 eliminó NU1903/CVE-2025-6965 cuando el motor era `e_sqlite3`; tras el cifrado en reposo el motor nativo pasó por SQLite 3.39.2 (R-11, cerrado el 2026-12-23 con SQLite3MC 2.8.0 y SQLite 3.54.1); contratos documentados; extractores separados; `.gitignore` excluye `bin/` y `obj/`; `scripts/empaquetar.ps1` los elimina antes de crear el zip (toda compilación posterior los regenera). |
| 11. Validación final | ⚠️ Parcial | Núcleo, infraestructura y las suites unitarias ✅ en net10.0 (441 es la instantánea histórica de esta fase; el conteo vigente está en `docs/informes/`). `Lector.App` compila ✅ para Android y Windows con `-warnaserror`; pruebas de audio reales en dispositivo **pendientes**. |

## Condición de aceptación

- ✅ Texto y código comparten el mismo motor de reproducción (`ReadingCoordinator` → `SpeechPlaybackEngine`).
- ✅ No hay cortes de palabras por fragmentación (`LinguisticSegmenter`, probado).
- ✅ No se eliminan operadores ni números al procesar símbolos.
- ✅ La app no usa servicios remotos; una voz solo se declara local tras síntesis real.
- ⚠️ **No se puede afirmar aún** que Android y Windows ofrezcan experiencia equivalente: los adaptadores compilan, pero falta la prueba en dispositivo.

## Actualización de la segunda intervención (2026-11-21)

La revisión del código real encontró defectos que la documentación anterior no reflejaba:
el motor de voces nunca se registraba en `VoiceManager`, `RequiresInternet` era una constante,
la prueba de voz no restauraba la voz anterior, Android podía seleccionar voces de red,
Windows fugaba un `MemoryStream` por fragmento y Android reconstruía el reproductor en cada
transición. Todo ello se ha corregido; el detalle está en `docs/informes/`.

Además, los controles de interfaz exigidos se implementaron como interruptores persistentes
(`CodeModeEnabled`, `SymbolsEnabled`) y se añadió `SymbolMode.Verbatim` para el modo de
símbolos desactivado.

El estado de las fases se mantiene con la misma honestidad: núcleo e infraestructura
verificados; la app compila para Android y Windows, pero el audio real sigue pendiente
por falta de dispositivo o emulador.

## Próximos pasos para cerrar la aceptación

1. ✅ Instalar workloads `maui-android`/`maui-windows`, JDK 17 y Android SDK para el SDK 10.0.404 (2026-12-07).
2. ✅ `dotnet build src/Lector.App -f net10.0-android` y `-f net10.0-windows10.0.19041.0` con `-warnaserror` (2026-12-07).
3. Ejecutar en dispositivo/emulador: lectura larga, pausa a mitad de frase, cambio de voz, velocidad, y medición de silencios entre fragmentos.
4. Anotar los resultados reales en este documento antes de declarar terminada cualquier plataforma.

---

## Actualización PROMPT 02 (2026-11-21) — sistema de voces

Diagnóstico previo y detalle de cambios:
[`informes/diagnostico-sistema-voces-prompt02.md`](informes/diagnostico-sistema-voces-prompt02.md) y
[`informes/sistema-voces-implementacion.md`](informes/sistema-voces-implementacion.md).

| Área | Estado | Evidencia |
|---|---|---|
| Registro de motores | ✅ Implementado | `RegisterEngine` idempotente, `RegisterEngines`, `EnsureHasEngines()` en el arranque; pruebas deduplicados y ausencia de motores. |
| Descubrimiento de voces | ✅ Implementado | `VoiceAvailabilityState`, metadatos tri-estado, deduplicación en dos niveles y aislamiento de fallos. |
| Verificación offline | ✅ Implementado (núcleo) | `AudioProbe`, timeout, cancelación, no cacheo de fallos transitorios, restauración completa de estado. |
| Selección y persistencia | ✅ Implementado | `VoiceOption` con clave estable, modo offline explícito, reconciliación de voz desaparecida, persistencia SQLite. |
| Android | ⚠️ No verificado | Corregidos reintento de init, cancelación nativa, volumen e ID de voz; sin workload/JDK/dispositivo. |
| Windows | ⚠️ No verificado | Validación de voz, `Stop()` efectivo, doble dispose corregido; sin compilación de plataforma. |
| Pruebas | ✅ Completadas en `net10.0` | Núcleo **131/131**, infraestructura **37/37** (168/168). Antes: 122 + 16 = 138. |

**No se declara terminada ninguna plataforma:** el único entorno verificable sigue siendo
`net10.0` (núcleo, infraestructura y pruebas).

---

## Actualización PROMPT 03 (2026-11-21) — motor de reproducción continua

Informe detallado: [`informes/motor-audio-continuo.md`](informes/motor-audio-continuo.md).

| Área | Estado | Evidencia |
|---|---|---|
| Cola y pregeneración | ✅ Implementado | Canal acotado + `AdaptivePrefetchController` (objetivo 1…8) con límite duro de `PrefetchFragments + 1`. |
| Máquina de estados | ✅ Implementado | `PlaybackStateMachine` con generación; estados nuevos `Initializing`, `Buffering`, `Stopping`, `Completed`, `Error`. |
| Cancelación y limpieza | ✅ Implementado | `ISpeechEngine.Stop()`, salida nativa detenida también ante cancelación del llamador, drenaje integral de streams. |
| Métricas | ✅ Implementado | `PlaybackMetrics` + `IPlaybackMetricsProvider`; latencias de preparación/inicio en adaptadores. |
| Android / Windows | ⚠️ Implementado, sin verificar | Errores nativos propagados, bloqueo mutuo evitado, `MediaSource` liberado, pausa lingüística restaurada; **sin workload ni dispositivo**. |
| Handoff nativo gapless | ⚠️ No implementado | `SetNextMediaPlayer` / `MediaPlaybackList` requieren validación en dispositivo; riesgo superior al beneficio a ciegas. |
| Pruebas `Lector.Core.Tests` | ✅ **149/149** | Antes: 131/131. 18 pruebas nuevas de cola, estados, pausa (incluido el último fragmento), cancelación (incluida la del llamador), generaciones, concurrencia y métricas. |

**No se afirma ausencia de silencios:** no hay captura de audio real. Las mediciones
registradas son de lógica de motor con reproductores simulados.

---

## Actualización PROMPT 04 (2026-11-22) — analizador inteligente de código

Informe detallado: [`informes/analizador-inteligente-codigo.md`](informes/analizador-inteligente-codigo.md).

| Área | Estado | Evidencia |
|---|---|---|
| Detección de lenguaje | ✅ Implementado | Evidencias ponderadas (extensión, shebang, palabras, sintaxis, contexto), confianza, segundo candidato y ambigüedad para 14 lenguajes; sin evidencia devuelve `text`. |
| Lexer | ✅ Implementado | Cadenas y comentarios como tokens indivisibles; operadores por longitud; perfiles por lenguaje; agrupación de instrucciones con equilibrio de paréntesis. |
| Parser estructural | ✅ Implementado | Clases, funciones, condicionales, bucles, excepciones, importaciones, variables, asignaciones, llamadas, SQL, HTML/XML, CSS, JSON y Bash; profundidad por llaves o indentación; reserva sin inventar significado. |
| Narración | ✅ Implementado | Modos natural, explicación y técnico; pronunciación de identificadores; tabla de operadores; respeto de `ReadComments`, `ReadStrings`, `SymbolMode` y `SymbolExceptions`. |
| Rendimiento | ✅ Implementado | Caché LRU de 8 resultados con clave SHA-256 de todas las opciones; `ReadAsync` para fuentes ≥ 16 000 caracteres; `ReadingCoordinator.PrepareAsync`. |
| Importación | ✅ Implementado | `.sh`, `.bash` y `.zsh` aceptados como texto/código. |
| Pruebas | ✅ Completadas en `net10.0` | Núcleo **191/191** (antes 149), infraestructura **38/38**. Filtro de código: 122/122. |
| Plataformas | ⚠️ Sin verificar | Sigue sin haber workloads MAUI/Android, JDK ni dispositivo; no se probó audio real. |

**Soporte honesto:** no se declara ningún lenguaje con soporte “completo”. El
analizador es léxico/estructural y heurístico; las limitaciones por lenguaje están
en la matriz del informe. No se ejecuta código en ningún caso.

---

## Actualización PROMPT 04.1 (2026-11-22) — reparación integral del analizador

Informe detallado: [`informes/reparacion-analizador-prompt04-1.md`](informes/reparacion-analizador-prompt04-1.md).

| Área | Estado | Evidencia |
|---|---|---|
| Lexer | ✅ Corregido | Los docstrings triples de Python son `String` (no `Comment`) y sobreviven a `ReadComments=false`; nueva separación contextual por `;` y llaves; cadenas crudas, multilínea y con escapes conservadas. |
| Parser estructural | ✅ Corregido | Bucles con tres expresiones en `PartTokens`; bloques y suites de una línea; llave sintética para métodos multilínea; `foreach` añadido a `BlockKinds` con anidamiento correcto. |
| Narrador | ✅ Corregido | La tercera expresión del `for` ya se narra; todas las expresiones usan la política real (`SymbolMode`, `SymbolExceptions`, `ReadStrings`, `IdentifierStyle`, cultura); HTML usa la misma política. |
| Integridad | ✅ Corregido | Contenido no reconocido con reserva; instrucciones interiores conservadas en `Original` y narradas; sin pérdidas silenciosas documentadas. |
| Compilación | ✅ Verificada | `dotnet build src/Lector.Core/Lector.Core.csproj`: **0 errores, 0 advertencias**. |
| Reproducción de defectos | ✅ Realizada | Suite nueva ejecutada contra las versiones `HEAD`: **15/23 fallos**; con las correcciones: **23/23**. Archivos restaurados automáticamente. |
| Pruebas núcleo | ✅ **214/214** | Antes: 191/191. Nuevas: 23 en `CodeAnalysisRepairTests`. |
| Pruebas infraestructura | ✅ **38/38** | Sin cambios (38/38). |
| Offline / multiplataforma | ✅ Intacto | Sin nuevas dependencias ni llamadas de red; sin cambios en adaptadores Windows/Android ni en el motor de audio. |
| Plataformas y audio real | ⚠️ Sin verificar | Sigue sin haber workloads MAUI/Android, JDK ni dispositivo; limitación preexistente, no introducida por esta reparación. |

**Advertencia transitoria resuelta:** al ejecutar las dos suites en paralelo apareció
`MSB3026` por bloqueo del `Lector.Core.dll` compartido; la compilación secuencial
posterior dio 0 advertencias. No es un defecto del código.

---

## Revisión de correcciones (2026-11-22) — compilada y probada en net10.0

Se aplicaron las 18 correcciones de la revisión posterior: cierre seguro del CLI,
pausa/reanudación/detención reales con SAPI, restauración del dispositivo de audio,
comandos de la interfaz protegidos contra excepciones, verificación de voces sin
interrumpir la lectura, fallos de canal que cancelan a la otra mitad, eventos protegidos,
extracción de PDF/EPUB/DOCX/TXT con límites y codificación correcta, persistencia de voz
solo tras aplicarla, estado del CLI por comando, lexer corregido e integración de la
consola en la solución, `verificar.ps1` y `scripts/empaquetar.ps1`.

| Área | Estado | Evidencia |
|---|---|---|
| Correcciones aplicadas | ✅ Implementadas y verificadas | 18 puntos revisados sobre el código fuente; compilación y pruebas ejecutadas en este entorno (filas siguientes). |
| Consola en control de calidad | ✅ Integrada | `Lector.Cli` y `Lector.Cli.Tests` añadidos a `LectorInteligente.sln`; `verificar.ps1` compila y prueba la consola. |
| Pruebas nuevas | ✅ Escritas | Regresiones del lexer en `CodeAnalysisRepairTests` y parseo del CLI en `Lector.Cli.Tests`. |
| Compilación | ✅ Verificada | `scripts/verificar.ps1` con .NET 10.0.404: núcleo, infraestructura y consola compilan con **0 errores, 0 advertencias**. |
| Pruebas | ✅ Verificadas | Núcleo **221/221**, infraestructura **38/38**, consola **6/6** (265 en total). |
| Consola en tiempo de ejecución | ⚠️ No probada con SAPI real | Las pruebas cubren el parseo; la síntesis SAPI requiere Windows con voces instaladas. |
| Plataformas y audio real | ⚠️ Sin verificar | Sin workloads MAUI/Android, JDK ni dispositivo; limitación preexistente. |

---

## Corrección de regresiones (2026-11-28)

Se corrigieron los defectos detectados en la revisión del árbol de trabajo y se añadieron
pruebas de regresión. No se añadieron dependencias ni se cambió la arquitectura.

| Área | Estado | Evidencia |
|---|---|---|
| Codificación de texto | ✅ Corregido | `DocumentImporter` respeta BOM UTF-32 LE/BE, UTF-16 LE/BE y UTF-8; sin BOM mantiene UTF-8 estricto con reserva CP1252. Pruebas con `.txt` y `.py` en UTF-16 LE y BE. |
| EPUB | ✅ Corregido | `LoadSafe` usa `DtdProcessing.Ignore` y un reintento que elimina DOCTYPE/declaración XML y expande entidades HTML (`&nbsp;`); `AppendBlock` recorre listas y tablas anidadas sin concatenar bloques (`PrimeroSegundo`). |
| PDF | ✅ Ajustado | Las fuentes simples Type1/TrueType con codificación estándar se aceptan sin `/ToUnicode`; las fuentes Type0 se interpretan con su mapa `/ToUnicode` (codespacerange, `bfchar`/`bfrange`, códigos de uno o dos bytes y mapas `FlateDecode`), y los objetos comprimidos en `/ObjStm` se expanden para localizar fuentes. Un Type0 sin mapa utilizable se rechaza con un mensaje claro. |
| Lexer JavaScript | ✅ Corregido | La barra se reconoce como expresión regular tras `[`, `{`, `:`, `;` y palabras que esperan una expresión (`return`, `throw`, `case`, `typeof`, `await`…). |
| Consola interactiva | ✅ Corregido | `CliPlaybackCoordinator` reproduce en segundo plano y el prompt sigue aceptando `pausa`, `reanudar`, `detener` y `estado`; la petición captura voz, velocidad y volumen al iniciar la lectura. |
| Estado de la consola | ✅ Corregido | `CliStatusFormatter` omite la fracción cuando no hay fragmentos: en reposo muestra `Estado: Idle`, nunca `fragmento 1/0`. |
| Pausa y reanudación | ✅ Corregido | El estado solo cambia si la salida de audio confirma la operación; si falla la pausa se reabre la compuerta (también al cancelarse) y si falla la reanudación se conserva `Paused` para reintentar. |
| SAPI | ✅ Completado | `SynthesizeAsync` usa `SpeakAsync` cancelable, incluida la carrera entre la cancelación y el arranque; `RestoreStateAsync` restaura voz, velocidad, volumen y tono con límites. |
| CTS retirados y UI MAUI | ✅ Corregido por inspección | Los CTS retirados se liberan cuando no hay síntesis activa y la continuación tolera `ObjectDisposedException`; los eventos y propiedades de la UI se marshalan con `MainThread`. |
| Compilación | ✅ Verificada | Núcleo, infraestructura y consola: **0 errores, 0 advertencias**. |
| Pruebas | ✅ Verificadas | Núcleo **228/228**, infraestructura **45/45**, consola **13/13** (**286** en total). |
| Estabilidad de la suite | ✅ Corregido | `Playback_PausingOnLastFragmentStillCompletes` usaba un fragmento de 40 ms que podía terminar antes de que el sondeo observara `Playing` (falló en la ejecución completa con `TaskCanceledException`). Se amplió el retardo de salida a 500 ms, sin cambiar lo que verifica; la suite completa vuelve a pasar. |
| MAUI/Android y audio real | ⚠️ Sin compilar | Sin workloads MAUI/Android ni JDK en este entorno; los cambios de UI y del sintetizador Windows quedan verificados por inspección, no en dispositivo. |

---

## Revisión global y correcciones (2026-11-28)

Revisión de todo el árbol (código fuente, pruebas, documentación y scripts) con
`scripts/verificar.ps1` ejecutado antes y después de los cambios.

| Área | Estado | Evidencia |
|---|---|---|
| SAPI `SpeakAsync` | ✅ Corregido | Se añadió la comprobación posterior a `SpeakAsync`: si el token se canceló en la ventana entre la validación y el arranque, se cancela la síntesis y se aborta con `OperationCanceledException`. La limpieza del event handler y del semáforo ocurre una sola vez en `finally`. |
| Reproductor directo | ✅ Corregido | Agotar los reintentos de `SpeakAsync` ya no publica `Completed`: se detiene la lectura y se publica `Failed`. Los eventos se invocan de forma protegida y `Stop()` tampoco puede romper la parada. |
| Salidas nativas | ✅ Corregido por inspección | `WindowsAudioOutput`/`AndroidAudioOutput` solo pausan si hay audio sonando y lanzan si no pueden hacerlo; solo reanudan una pausa real (evitan replay del fragmento anterior en pausas diferidas). |
| UI MAUI | ✅ Corregido | El selector de modo de código incluye "Técnico" y `PlayAsync` lo traduce a `CodeReadingMode.TechnicalFallback`. |
| Segmentador | ✅ Corregido | Una palabra mayor que `maxLength` se parte en trozos contiguos que se vuelven a unir sin espacio (`Glue`), respetando el límite del motor sin pausas artificiales. |
| Parseo CLI | ✅ Corregido | `--voz --codigo` ya no consume `--codigo` como nombre de voz: se informa del valor ausente y la opción siguiente se procesa normalmente. |
| Persistencia SQLite | ✅ Corregido | La cadena de conexión se construye con `SqliteConnectionStringBuilder`, que escapa `;` y otros caracteres de la ruta. |
| Documentación | ✅ Corregido | La fase 10 ya no afirma "0 directorios bin/obj": `.gitignore` los excluye y `scripts/empaquetar.ps1` los elimina antes de empaquetar. |
| MAUI/Android y audio real | ⚠️ Sin verificar | Sin workloads ni dispositivo; los cambios nativos y de UI siguen verificados solo por inspección. |
| Compilación y pruebas | ✅ Verificadas (cifras históricas de 2026-11-28) | `scripts/verificar.ps1` (ahora con propagación de errores): núcleo, infraestructura y consola compilan con **0 errores, 0 advertencias**; núcleo **238/238**, infraestructura **49/49**, consola **15/15** (**302**). Pruebas de regresión añadidas desde entonces: números extremos y Unicode, fechas en inglés, pronunciaciones literales, `with` de Python, concurrencia del reproductor directo, ReDoS del PDF, escape de prefijos SQLite y valores inválidos de la CLI. Las cifras de 441 corresponden a la evidencia del 2026-12-08 anterior; el estado vigente tras la auditoría del motor de código es 391/89/20 (**500/500**), en la sección siguiente.

---

## Auditoría del motor de lectura de código (2026-12-08)

Informe completo: [`informes/auditoria-motor-lectura-codigo-2026-12-08.md`](informes/auditoria-motor-lectura-codigo-2026-12-08.md). Resumen verificado:

| Área | Estado | Evidencia |
|---|---|---|
| Lexer | ✅ Corregido | Interpolación con comillas anidadas en un token, cadenas raw C# con run variable, multilínea solo en backtick/verbatim/triple, `''` SQL, separadores `1_000_000`/`1'000'000`, `&&=`/`||=`, regex JS tras salto de línea y no tras `++` |
| Splitter | ✅ Corregido | Literales multilínea sin fragmentar, Allman y clases con modificadores como bloque, markup anidado en una línea, SQL `BEGIN…END`/`GO`, CSS con at-rules anidadas |
| Parser | ✅ Corregido | `elif` sin perder condición, asignación a profundidad cero, declaradores múltiples a reserva (sin inventar), parámetros con genéricos y `(void)` vacío, imports con espacios, bases de clase, decorador/atributo en la misma línea, cuerpos inline recursivos |
| Narración | ✅ Mejorado | `Literal`/`Omit` reales en código, comas como pausa, tipos nominales («entero»), atributos HTML naturales, interpolación narrada, regex descrita, técnico coherente en `Statements` |
| Detección | ✅ Mejorado | `NormalizeLanguageId` único (alias `C#`, `py`…), fragmentarios SQL/CSS/JSON, patrones JS/Bash acotados, `DetectionSource.Forced` |
| Continuidad | ✅ Mejorado | Prefetch sembrado desde la petición, corte preferente en oración/cláusula sin partir surrogados, `Buffering` real, validación previa y límite por proveedor (`MaxUtteranceLength`), motor directo sin re-hablar fragmentos ni perder el resto, una compuerta Play/Stop |
| App | ✅ Corregido (parcial) | Los selectores de símbolos/emojis/números/modo de código/cultura persisten y se restauran validados. Pendiente: selector de lenguaje de programación y propagación del archivo importado (el núcleo ya lo soporta) |
| Roslyn | ⚠️ Evaluado, no adoptado | Ver ADR-0002 (reescrito con la reevaluación): cubre solo C#, añade peso al núcleo y no estaba en la caché local |
| Compilación y pruebas | ✅ Verificadas | Shared/Core/Infrastructure/CLI 0/0; `Lector.App` Windows y Android con `-warnaserror` 0/0; **391/89/20 = 500/500**. `verificar.ps1` se interrumpió por reinicio del entorno durante el empaquetado Android; ese paso se reejecutó suelto con el mismo resultado. Infrastructure dio un fallo intermitente (`database is locked` bajo carga) que pasó aislado y en la repetición completa — preexistente, sin cambios en esa capa. |
| Audio en dispositivo | ⚠️ Pendiente | Sin dispositivo/emulador: los silencios reales entre fragmentos siguen sin medirse. |

## Auditoría integral de seguridad y robustez (2026-12-19)

Informe completo: [`informes/auditoria-integral-seguridad-2026-12-19.md`](informes/auditoria-integral-seguridad-2026-12-19.md) y resumen en
[`../SECURITY_AUDIT.md`](../SECURITY_AUDIT.md).

| Área | Resultado |
|---|---|
| Entorno | Reparado: XML inválido en `tests/Directory.Build.props`, prueba Core que no compilaba (`TimeSpan.Infinite`), expectativa de métricas imposible, y `packages.lock.json`/caché NuGet/`obj` con bytes NUL por los cortes de energía. |
| Entradas hostiles | Fuzz determinista nuevo (9 casos de prueba): encontró y se corrigió un desbordamiento `int` en RTF (`\binN`) que causaba `IndexOutOfRangeException`. XML inválido de EPUB/DOCX se normaliza a `InvalidDataException`. |
| CLI | Valores vacíos rechazados, apóstrofos dentro de tokens preservados, `archivo` une la ruta, `salir` tras opciones termina el bucle, voz inexistente y errores de opción devuelven código 1, y los comandos de voz ya no bloquean el prompt durante la reproducción. |
| Audio | `PlaybackSession` descarta eventos tardíos de la sesión anterior; SAPI solo actualiza velocidad/volumen si el motor los aplica, tolera objetos liberados en callbacks y revalida el dispose tras la compuerta. |
| Android | Reglas de extracción de datos (copia y transferencia), `fullBackupContent=false`, permiso `ACCESS_NETWORK_STATE` retirado, barrido de `lector-out-*` y de las copias del selector en caché. |
| Persistencia | `PRAGMA secure_delete=ON` en cada conexión. |
| SCA | ✅ 0 paquetes vulnerables en 9 proyectos (`--vulnerable --include-transitive`; solo metadatos NuGet: no cubre el SQLite 3.39.2 nativo, ver R-11). |
| `dotnet test` Core / Infrastructure / CLI / App | ✅ **728 + 191 + 96 + 145 = 1160/1160** |
| Integración Core (clase A) | ✅ 21/21 |
| `Lector.App` Windows / Android `-warnaserror` | ✅ 0 errores, 0 advertencias (2026-12-19) |
| `scripts/comprobar-capas.ps1` | ✅ EXIT=0 |
| Pendiente | Ventana de pausa al inicio de fragmento; espera sin cota al worker; copias de seguridad con historial borrado; dispositivo Android real y evaluación perceptual (sin hardware). |

## Corrección de pendientes sin hardware (2026-12-20)

Cuatro fallas documentadas en auditorías previas, corregidas sin cambios de producto ni
hardware. Verificación: Core 759, Infrastructure 195, CLI 96, App 146 e Integración Core 21
(**1217/1217** en verde); `Lector.Cli` compila con `-warnaserror` (0 advertencias, 0 errores).

| Área | Corrección |
|---|---|
| CLI (`--velocidad`/`--volumen`) | El valor por defecto se descartaba: un valor inválido conservaba el anterior mientras el mensaje decía usar el defecto. Ahora se aplica el defecto, como en el resto de opciones, con prueba de regresión. |
| CLI (rangos) | Los mensajes de velocidad y volumen usan los constantes de `CliOptionValidator` (`RateRange`/`VolumeRange`): cada rango se define una sola vez. |
| Motor directo (`_pauseGateVersion`) | La versión de la compuerta solo se actualiza si crece: dos pausas solapadas ya no pueden retrocederla y dejar la reproducción bloqueada tras `Resume`. |
| `SymbolProcessor` | El enlazado de vecinos es una sola pasada sobre objetos mutables: sin copiar cada token dos veces y con `Previous`/`Next` coherentes entre sí. |

Las dos correcciones internas (compuerta y enlazado) no admiten una prueba determinista
nueva; se cubren con las suites existentes. Pendientes restantes: los que exigen hardware
(Android real, evaluación perceptual) o una decisión de producto (R-01, R-02, R-05, copias
sin cifrar, CI por SHA, limpieza del repositorio), detallados en
`informes/auditoria-integral-seguridad-2026-12-19.md` y
`informes/auditoria-correccion-2026-12-20.md`.

## R-01 y mantenimiento (2026-12-21)

- **R-01 (pausa al inicio de fragmento), corregido.** La pausa pedida mientras el
  fragmento se preparaba podía no encontrar audio sonando y el fragmento se reproducía
  entero con el estado ya en `Paused`. Tres piezas: `PlaybackStateMachine.TryMarkPlaying`
  (transición atómica que no invierte una pausa), el consumidor la usa antes de publicar
  `Playing`, y `WindowsAudioOutput`/`AndroidAudioOutput` registran la petición de pausa y
  la aplican justo después de arrancar el reproductor.
- **CI fijado por SHA** en `.github/workflows/ci.yml`: `checkout`, `setup-dotnet`,
  `upload-artifact` y `setup-java` ya no dependen de etiquetas móviles `@v4`.
- **Limpieza del repositorio**: eliminados 8 logs del instalador que seguían versionados
  (ya ignorados por `.gitignore`); la imagen de referencia de UI se movió de la raíz a
  `docs/referencias/imagen-referencia-ui-2026-12-10.jpeg`.

| Comprobación | Resultado |
|---|---|
| `Lector.Core.Tests` | ✅ **760/760** (antes 759; nueva de `TryMarkPlaying`) |
| `Lector.Integration.Windows` (clases B/D, SAPI y MediaPlayer reales) | ✅ **31/31** (antes 30; nueva D-05 de pausa diferida) |
| `Lector.App` Android `-warnaserror` | ✅ 0 advertencias, 0 errores (2026-12-21) |

Sigue pendiente lo que exige hardware o una decisión de producto: R-05, cifrado en
reposo, validación en Android real y evaluación perceptual.

## R-02 (2026-12-21)

La espera al worker al detener está acotada (`WorkerStopTimeout`, 15 s por defecto).
Si el plazo expira porque un proveedor ignora la cancelación, el motor no se cuelga
pero tampoco permite dos sesiones sobre el mismo sintetizador: el worker queda en
cuarentena y las lecturas nuevas se rechazan con un mensaje claro hasta que termine.
`DisposeAsync` conserva la espera sin plazo en ese caso, porque la raíz de composición
libera el motor justo después. Prueba de regresión nueva con un proveedor que ignora
el token.

| Comprobación | Resultado |
|---|---|
| `Lector.Core.Tests` | ✅ **761/761** (antes 760; nueva de R-02) |
| Resto de suites rápidas (Infrastructure/CLI/App/Integración Core) | ✅ 195 + 96 + 146 + 21 |
| `PauseGateTests` (falló una vez bajo carga con guarda de 2 s) | ✅ 5/5 aislada; guarda alineada al plazo del kit (10 s) y suite completa en verde |

Pendiente restante: R-05, cifrado en reposo, validación en Android real y evaluación
perceptual.

## R-05 (2026-12-21)

Las copias `.bak-*` conservaban el historial que el usuario acababa de borrar. Ahora
`DeleteReadingHistory` y `ClearReadingHistory` eliminan las copias tras el borrado (se
regeneran en la próxima apertura); un fallo al borrarlas se registra sin deshacer el
borrado pedido. Prueba nueva en `PersistenceIntegrityTests`.

| Comprobación | Resultado |
|---|---|
| `Lector.Infrastructure.Tests` | ✅ **196/196** (antes 195) |
| Resto de suites rápidas | ✅ Core 761, CLI 96, App 146, Integración Core 21 |

Pendiente restante: cifrado en reposo (decisión de producto), validación en Android
real y evaluación perceptual (hardware y escucha humana).

## Cifrado en reposo y selector de lenguaje (2026-12-21)

- **R-06 (base sin cifrar en reposo), resuelto.** El almacén local usa SQLCipher
  (`SQLitePCLRaw.bundle_e_sqlcipher`): base, WAL y copias de seguridad quedan
  cifrados con AES-256. La clave de 32 bytes no se guarda en claro junto a la base:
  - Windows (app y consola): DPAPI del usuario en `lector.key`.
  - Android: Keystore del sistema a través de `SecureStorage`.
  Las bases existentes se migran en la primera apertura (`sqlcipher_export` a un
  temporal, verificación y sustitución del original); al cifrar se borran las
  copias internas en claro, que se regeneran ya cifradas. Un testigo HMAC
  distingue una clave equivocada de una base corrupta: con clave equivocada no se
  pone nada en cuarentena.
  - **Pendiente (R-11):** el bundle `SQLitePCLRaw.bundle_e_sqlcipher` 2.1.11 está
    obsoleto («Legacy» en NuGet) y su binario nativo embebe SQLite 3.39.2, afectado
    por CVE-2025-6965 (corregida en 3.50.2). El riesgo actual es bajo (consultas fijas
    y parametrizadas) y R-06 sigue resuelto, pero la dependencia debe migrarse
    (SQLCipher de Zetetic o SQLite3MC/SQLCipher desde fuente) y probarse con una base
    existente. Ver [`informes/correccion-sqlite-cve-2025-6965-2026-12-21.md`](informes/correccion-sqlite-cve-2025-6965-2026-12-21.md).
- **Selector de lenguaje de programación** en la app (Opciones avanzadas y
  Configuración): «Automático» deja decidir a la detección por contenido y por la
  extensión del documento importado; el resto fuerza el lenguaje en
  `CodeOptions.Language`. La preferencia se persiste y se valida como las demás.

| Comprobación | Resultado |
|---|---|
| `Lector.Core.Tests` | ✅ 761/761 |
| `Lector.Infrastructure.Tests` | ✅ **202/202** (antes 196; 6 nuevas de cifrado) |
| `Lector.Cli.Tests` | ✅ 96/96 |
| `Lector.App.Tests` | ✅ **148/148** (antes 146; 2 nuevas del selector) |
| `Lector.Integration.Core` (clase A) | ✅ 21/21 |
| Total | ✅ **1228/1228** (antes 1220; ninguna prueba eliminada) |
| `Lector.App` Windows Release `-warnaserror` | ✅ 0 errores, 0 advertencias (XamlC incluido) |
| `Lector.App` Android `-warnaserror` | ✅ 0 errores, 0 advertencias (2026-12-21) |
| `scripts/comprobar-capas.ps1` | ✅ EXIT=0 |

Sigue pendiente lo que exige hardware o escucha humana: validación en Android real
y evaluación perceptual (R-10).

## Cierre de pendientes internos (2026-12-21)

Los pendientes internos del informe de auditoría del 2026-12-20 que no exigían hardware
quedan cerrados o resueltos con su justificación. Detalle y evidencia:
[`informes/cierre-pendientes-2026-12-21.md`](informes/cierre-pendientes-2026-12-21.md).

| Ítem | Resultado |
|---|---|
| I-09 · Preferencias: cola ilimitada y cierre con 5 s frente a `busy_timeout` de 30 s | ✅ Corregido: cola acotada (64; el productor espera hueco) y volcado de cierre con `FlushTimeout` = `busy_timeout` + 5 s, declarado por el almacén y consumido por la app. |
| I-06 · Parser de contenido PDF sin máquina de estados | ✅ Corregido: máquina de estados de operandos; solo se narra el texto mostrado por `Tj`, `TJ`, `'` y `"`, y se saltan comentarios e imágenes en línea. |
| I-05 · PDF: mapa de fuentes global por nombre de recurso | ✅ Corregido: cada flujo de contenido usa los recursos `/Font` de su página (con herencia de `/Resources` por `/Parent`); el mapa global queda como reserva para PDF sin árbol de páginas. Prueba que falla sin la corrección. |
| B-08 · `SymbolProcessor`: asignaciones dobles por token | ✅ Resuelto: el catálogo se consulta una sola vez por token y la definición se reutiliza; el tipo se asigna una vez. |
| M-03 · Estadísticas del editor: debounce real | ➖ No adoptado: la memoización por versión del texto ya está hecha; un debounce exigiría una abstracción de temporizador en Presentation sin un problema medible que lo justifique (decisión documentada, no deuda oculta). |

| Comprobación | Resultado |
|---|---|
| `Lector.Core.Tests` | ✅ **761/761** |
| `Lector.Infrastructure.Tests` | ✅ **206/206** (antes 202; 4 nuevas) |
| `Lector.Cli.Tests` | ✅ **99/99** (antes 96; 3 nuevas de la revisión profunda) |
| `Lector.App.Tests` | ✅ 148/148 |
| `Lector.Integration.Core` | ✅ 21/21 |
| Total | ✅ **1235/1235** (antes 1228; ninguna prueba eliminada) |
| `Lector.App` Windows y Android Debug `-warnaserror` | ✅ 0 errores, 0 advertencias (2026-12-21) |

También se completó la revisión profunda de `Lector.Cli` y del code-behind de `Lector.App`
que el informe del 2026-12-20 dejó incompleta: se corrigieron 3 defectos de la CLI
(parada perdida antes de llegar al motor, código de salida 0 con opción inválida, `-h`
consumido como valor) y 5 de la App (barrido de copias que el historial reabre, espera de
cierre en el hilo de UI, Shell/páginas reutilizados tras recrear la Activity, `LaunchMode`,
rutas y fechas fuera de rango); el detalle y lo revisado sin adoptar están en el informe.
`adb devices` sigue sin dispositivos.

Sigue pendiente lo que exige hardware o escucha humana: R-10 (validación en Android real)
y la evaluación perceptual.

## Setters SAPI bajo la compuerta (2026-12-21)

La revisión profunda del 2026-12-21 dejó documentada una carrera latente: `SapiSpeechEngine.SetRate`
y `SetVolume` escribían en `SpeechSynthesizer` (no seguro para uso concurrente) fuera de la compuerta
que serializa voz, síntesis y lectura. Ahora los setters solo guardan el valor deseado y el
sintetizador se configura bajo la compuerta al inicio de cada síntesis o lectura: el mismo patrón
que `WindowsSpeechSynthesizer` de la app. `RestoreStateAsync` sigue aplicando voz y parámetros en una
sola sección crítica, y `CaptureState` informa el valor deseado que se aplicará en la próxima
operación (antes, si el motor estaba ocupado, se conservaba el último aplicado).

| Comprobación | Resultado |
|---|---|
| `dotnet build src/Lector.Cli/Lector.Cli.csproj -warnaserror` | ✅ 0 errores, 0 advertencias |
| `Lector.Cli.Tests` | ✅ 99/99 |

No hay prueba determinista nueva de la carrera: retener la compuerta desde las pruebas exigiría una
costura de prueba en el adaptador, y se prefirió no añadirla. La cubren las suites existentes, como
se documentó para otras correcciones internas.

## Contraste final de documentación y verificación (2026-12-21)

Cierre documental de la jornada, sin cambios de comportamiento:

- `SECURITY_AUDIT.md`: sección final con el cierre de I-05, I-06, I-09 y B-08, la
  decisión sobre M-03, la revisión profunda de CLI/App, los setters SAPI bajo la
  compuerta y los riesgos residuales vigentes (R-03, R-04, R-07, R-08 y R-10); R-09
  queda anotado como cerrado (acciones de CI por SHA).
- `docs/arquitectura/ADR-0001-stack-y-arquitectura.md`: la actualización del 2026-12-21
  recuerda que la compilación MAUI para Windows y Android está verificada con
  `-warnaserror` y que la nota original sobre workloads describe el entorno del
  2026-11-21.
- `src/Lector.App/AppShell.xaml`: el comentario de cabecera deja de decir que las
  páginas son singleton; ahora refleja las páginas por ventana (transient) de la
  revisión profunda.

| Comprobación | Resultado |
|---|---|
| `Lector.Core.Tests` | ✅ 761/761 |
| `Lector.Infrastructure.Tests` | ✅ 206/206 |
| `Lector.Cli.Tests` | ✅ 99/99 |
| `Lector.App.Tests` | ✅ 148/148 |
| `Lector.Integration.Core` (clase A) | ✅ 21/21 |
| Total | ✅ **1235/1235** (re-ejecutado en esta máquina) |
| `Lector.Integration.Windows` (clases B/D, SAPI y MediaPlayer reales) | ✅ 31/31 (re-ejecutado en esta máquina) |
| `scripts/comprobar-capas.ps1` | ✅ EXIT=0 |
| `Lector.App` Windows Release `-warnaserror` | ✅ 0 errores, 0 advertencias (re-verificado en esta máquina) |
| `Lector.App` Android Debug `-warnaserror` | ✅ 0 errores, 0 advertencias (registrado en la sección anterior del 2026-12-21) |

Sigue pendiente solo lo que exige hardware o escucha humana: R-10 (validación en Android
real; `adb devices` vacío y sin emulador instalado) y la evaluación perceptual.

## Corrección documental: SQLite cifrado y CVE-2025-6965 (2026-12-21)

Corrección de documentación, sin cambios de código ni de dependencias:

- **R-11 (abierto):** el cifrado en reposo (R-06) usa
  `SQLitePCLRaw.bundle_e_sqlcipher` 2.1.11; su binario nativo contiene SQLite
  **3.39.2** (verificado en `e_sqlcipher.dll` win-x64 y `libe_sqlcipher.so` Android
  arm64), anterior a 3.50.2 y afectado por **CVE-2025-6965**. El paquete está
  obsoleto («Legacy» en NuGet; última versión 2.1.11, 2025-03-07) y sin
  mantenimiento.
- **Riesgo real bajo hoy:** todas las consultas son fijas y parametrizadas; la CVE
  exige una consulta agregada malformada. Lo grave era que `SECURITY_AUDIT.md`
  (F-08) y el informe del 2026-12-19 afirmaban que la CVE estaba corregida citando
  `e_sqlite3` 3.53.3, que no es el motor distribuido.
- **Corregido:** [`../SECURITY_AUDIT.md`](../SECURITY_AUDIT.md) (resumen, F-08,
  sección del 2026-12-19 y sección final), informe
  [`informes/auditoria-integral-seguridad-2026-12-19.md`](informes/auditoria-integral-seguridad-2026-12-19.md),
  [`cambios-aplicados.md`](cambios-aplicados.md), esta sección, comentario de
  `src/Lector.Infrastructure/Lector.Infrastructure.csproj`, `ADR-0001` e índice de
  informes. Informe nuevo:
  [`informes/correccion-sqlite-cve-2025-6965-2026-12-21.md`](informes/correccion-sqlite-cve-2025-6965-2026-12-21.md).
- **Pendiente:** migrar a SQLCipher de Zetetic (NuGet oficial, de pago si se usan los
  binarios comerciales) o compilar SQLite3MC o SQLCipher desde fuente con SQLite
  ≥ 3.50.2, y probar la migración con una base existente en Windows y Android.
- **Verificación:** inspección de cadenas de versión en los binarios nativos
  (Windows x64 y Android arm64) y contraste con NVD y NuGet; sin cambios de código,
  no se re-ejecutaron las suites.

Queda pendiente R-10 (hardware/escucha humana) y ahora también R-11 (migración de la
dependencia nativa); el resto de riesgos aceptados no cambia.

## Recuperación cuando la clave del almacén no coincide (2026-12-22)

Corrección del hallazgo de severidad alta «sin recuperación si la clave no coincide»: si se
pierde o reemplaza la clave (`lector.key` en Windows, `SecureStorage` en Android), la app
generaba otra en silencio y `LocalStore` lanzaba `InvalidDataException` en el constructor; la
app fallaba en cada arranque sin manejador. Detalle completo:
[`informes/recuperacion-clave-almacen-2026-12-22.md`](informes/recuperacion-clave-almacen-2026-12-22.md).

| Área | Cambio |
|---|---|
| Excepción | `StorageKeyMismatchException` (Shared, deriva de `InvalidOperationException` porque `InvalidDataException` es sellado) y `UserFacingErrors` conserva su mensaje. |
| Almacén | `LocalStore` la lanza al fallar el testigo de clave; sin testigo, solo aparta como corrupta si una copia se valida con la clave actual y, si no, informa clave no válida sin tocar archivos. |
| Recuperación | `IStorageRecovery` (Core) y `LocalStoreRecovery` (Infrastructure) mueven base, `-wal`, `-shm`, `-journal`, `.keycheck` y copias `.bak-*` a `lector.db.keymismatch-<fecha>` sin borrar nada, con rollback si falla un movimiento. |
| Pantalla | `StorageRecoveryViewModel` y `RecoveryPage`: explican el problema, apartan la base fuera del hilo de UI, muestran errores con reintento y permiten salir sin cambios. |
| Arranque | `App` resuelve las preferencias de forma diferida, captura `StorageKeyMismatchException` en `CreateWindow` y, tras apartar, resuelve un almacén nuevo y sustituye la página de la ventana. `MauiProgram` registra el contrato y la implementación (la UI no referencia Infrastructure). |
| Pruebas | +13 (5 de cuarentena/clave en Infrastructure, 7 del ViewModel en App, 1 de mensaje en Core); actualizada la prueba de clave equivocada al nuevo tipo de excepción. |

| Comprobación | Resultado |
|---|---|
| `Lector.Core.Tests` | ✅ 762/762 (antes 761; +1) |
| `Lector.Infrastructure.Tests` | ✅ 211/211 (antes 206; +5) |
| `Lector.Cli.Tests` | ✅ 99/99 |
| `Lector.App.Tests` | ✅ 155/155 (antes 148; +7) |
| `Lector.Integration.Core` | ✅ 21/21 |
| Total | ✅ **1248/1248** (antes 1235; +13, ninguna prueba eliminada) |
| `scripts/comprobar-capas.ps1` | ✅ EXIT=0 |
| `Lector.App` Windows Release `-warnaserror` | ✅ 0 errores, 0 advertencias (re-verificado el 2026-12-22) |
| `Lector.App` Android Debug `-warnaserror` | ✅ 0 errores, 0 advertencias (re-verificado el 2026-12-22) |

La pantalla de recuperación no se ha probado aún en un dispositivo o emulador Android real
(sigue pendiente R-10); la compilación MAUI y las pruebas del ViewModel la cubren hasta ahí.
R-10 y R-11 siguen abiertos y no cambian con esta corrección.

## Arranque de la app Windows sin Windows App Runtime (2026-12-23)

Primera ejecución real de la app de Windows en este equipo. Informe completo:
[`informes/arranque-windows-2026-12-23.md`](informes/arranque-windows-2026-12-23.md).

| Área | Resultado |
|---|---|
| Fallo previo | El proceso terminaba al arrancar (`0xE0434352`) por `COMException 0x80040154` en el `DeploymentManager` del Windows App SDK: el DDLM exige elevación o licencia de desarrollador aunque el runtime por usuario esté instalado. |
| Cambio | `WindowsAppSDKSelfContained=true` para el TFM de Windows en `Lector.App.csproj`: el Windows App SDK viaja con la app y la publicación del instalador (ya autocontenida en .NET) queda autónoma. Android no cambia. |
| Arranque tras el cambio | ✅ La ventana «Lector Inteligente» (1202×660) aparece y el proceso permanece vivo (antes moría al arrancar). |
| Interfaz | ⚠️ El contenido MAUI no se pinta en este equipo: UI Automation solo ve la barra de título y la isla de contenido está vacía. Reproducido con una plantilla `dotnet new maui` oficial, así que es limitación del entorno: Windows 10 Enterprise LTSC build 17763, por debajo del mínimo declarado 10.0.19041.0. |
| MAUI | La instrumentación temporal (revertida) mostró `WindowHandler`, `PageHandler` con `page.Parent=Window` y `Activated`: la app enlaza su página correctamente. |

| Comprobación | Resultado |
|---|---|
| `Lector.App` Windows Debug `-warnaserror` | ✅ 0 errores, 0 advertencias |
| `Lector.App` Android Debug `-warnaserror` (tras limpiar `bin/obj` con artefactos corruptos) | ✅ 0 errores, 0 advertencias |
| Ejecución de la app (Debug) | ✅ Ventana abierta y proceso vivo |
| Publicación del instalador (Release, autocontenida, sin `-r win-x64`) | ✅ Arranca sin `DOTNET_ROOT`; los 10 módulos del Windows App SDK se cargan desde la carpeta publicada |
| `scripts/cobertura.ps1` | ✅ 12863/15024 líneas (85.6 %); la CLI es el módulo más bajo (71.2 %) |

Sigue pendiente lo que exige hardware o un sistema soportado: validación en Android real y
visual de Windows (R-10) y evaluación perceptual del audio.

## Cierre de R-11: SQLite3MC 2.8.0 y SQLite 3.54.1 (2026-12-23)

R-11 queda cerrado. Informe completo:
[`informes/cierre-r11-sqlite3mc-2026-12-23.md`](informes/cierre-r11-sqlite3mc-2026-12-23.md).

| Área | Resultado |
|---|---|
| Dependencia | `SQLite3MC.PCLRaw.bundle` 2.8.0 (`.lib`, `.provider` 2.8.0; `SQLitePCLRaw.core` 3.0.2) sustituye a `SQLitePCLRaw.bundle_e_sqlcipher` 2.1.11; sin `e_sqlcipher` en csproj ni lock |
| Motor nativo | SQLite **3.54.1** en `sqlite3mc.dll` win-x64 y `libsqlite3mc.so` Android arm64/arm/x64/x86; posterior a 3.50.2 (CVE-2025-6965 corregida) |
| Formato | SQLCipher 4 (`PRAGMA cipher = 'sqlcipher{legacy=4}'`, clave cruda de 32 bytes): las bases cifradas existentes se abren sin migración |
| Guardas en CI | `NativeEngine_IsAtLeastTheVersionThatFixesCve2025_6965` y `EncryptedStore_UsesSqlCipherFourFormat` en `EncryptedStoreTests` |
| Documentación | `SECURITY_AUDIT.md`, `README.md`, `ADR-0001`, `cambios-aplicados.md`, índice de informes y este registro; los informes del 2026-12-21 y 2026-12-22 quedan intactos como históricos |

| Comprobación (2026-12-23/24) | Resultado |
|---|---|
| `scripts/verificar.ps1` (restauración bloqueada de 14 proyectos, compilaciones `-warnaserror`, 6 suites, cargas y guards) | ✅ completo; la primera pasada se interrumpió por un reinicio del entorno y se completó tras limpiar `bin/obj` con bytes NUL en `tests/Lector.Integration.Support` |
| `Lector.Core.Tests` | ✅ 762/762 |
| `Lector.Infrastructure.Tests` | ✅ **213/213** (antes 211; +2 guardas de R-11) |
| `Lector.Cli.Tests` | ✅ 99/99 |
| `Lector.App.Tests` | ✅ 155/155 |
| `Lector.Integration.Core` (clase A) | ✅ 21/21 |
| Total | ✅ **1250/1250** (antes 1248; +2, ninguna eliminada) |
| `Lector.Integration.Windows` (clase B) | ✅ 22/22 |
| `Lector.App` Windows / Android Debug `-warnaserror` | ✅ 0 errores, 0 advertencias |
| `scripts/comprobar-capas.ps1` | ✅ EXIT=0 |

R-11 deja de estar abierto. Sigue pendiente solo lo que exige hardware o escucha humana:
R-10 (validación en Android real y visual de Windows) y la evaluación perceptual del audio.

## Pendientes internos de fase 1 y descomposición de LocalStore (2026-12-24)

| Área | Cambio |
|---|---|
| Seguridad de clave | `LocalStore` lanza `StorageKeyMismatchException` sin mover archivos; `IStorageRecovery` y `LocalStoreRecovery` apartan base, `-wal`, `-shm`, diario, testigo y copias a `lector.db.keymismatch-<fecha>`; `RecoveryPage` y `StorageRecoveryViewModel` ofrecen apartar o salir sin cambios. |
| Motor nativo | `SQLite3MC.PCLRaw.bundle` 2.8.0 con SQLite 3.54.1 y formato SQLCipher 4; guardas de regresión en `EncryptedStoreTests`. |
| Windows y distribución | `WindowsAppSDKSelfContained=true`; `MinVersion=10.0.19041` en el instalador (alineado con la app); `scripts/publicar-windows.ps1` (publicación, Inno Setup opcional, firma Authenticode opcional y huella SHA-256); `scripts/comprobar-vulnerabilidades.ps1` integrado en CI y en `verificar.ps1`. |
| Arquitectura | `LocalStore` pasa de ~880 a 218 líneas y delega en colaboradores internos `Database/`, `Security/` y `Repositories/` sin cambiar su contrato público ni sus constantes (ADR-0004). |
| Documentación | Nuevos `ARCHITECTURE.md`, `SECURITY.md`, `TESTING.md`, `RELEASE.md`, `DATABASE.md`, `CHANGELOG.md` y ADR-0004; informes fechados de recuperación, R-11 y arranque Windows; índices actualizados. |

| Comprobación (2026-12-24) | Resultado |
|---|---|
| `Lector.Infrastructure.Tests` | ✅ 213/213 (incluye cifrado, recuperación y concurrencia tras dividir `LocalStore`) |
| `Lector.App.Tests` | ✅ 155/155 (tras limpiar `bin/obj` con artefactos NUL) |
| `Lector.Cli.Tests` | ✅ 99/99 (tras limpiar `bin/obj` con `xunit.runner.json` corrupto) |
| `dotnet build src/Lector.Cli` | ✅ 0 errores, 0 advertencias (`-warnaserror`) |
| `scripts/comprobar-vulnerabilidades.ps1` | ✅ 14 proyectos sin vulnerabilidades NuGet conocidas |
| `scripts/comprobar-capas.ps1` | ✅ EXIT=0 |

Sin cambios en los límites de hardware: R-10 (Android real y validación visual de
Windows; este host es build 17763, inferior al mínimo 19041), evaluación perceptual
del audio e instalador Inno (`ISCC.exe` no está instalado en este entorno).

