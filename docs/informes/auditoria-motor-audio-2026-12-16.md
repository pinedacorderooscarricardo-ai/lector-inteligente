# Auditoría y modernización del motor de audio — PROMPT 09 (2026-12-16)

Alcance: motor de audio del Lector Inteligente en `src/Lector.Core/Speech`,
adaptadores nativos de `src/Lector.App/Speech`, motor SAPI y composition root de
`src/Lector.Cli`, y pruebas asociadas. El árbol de trabajo ya contenía refactorizaciones
sin confirmar de sesiones anteriores (identidad de sesión con dueño único
`PlaybackSessionHandle`, coordinación por motor, adaptadores Android/Windows, división
de `VoiceManager`); no se revirtió ninguna de ellas. Esta auditoría se centra en los
riesgos reales que quedaban en esos límites y no duplica motores ni introduce
dependencias circulares.

---

## 1. Diagnóstico inicial

- El motor con búfer (`SpeechPlaybackEngine`) y el motor directo
  (`DirectSpeechPlaybackEngine`) ya compartían el mismo flujo de lectura para texto y
  código, con productor/consumidor, canal acotado, prefetch adaptativo y una sesión
  (`PlaybackSessionHandle`) dueña del CTS, la generación y la reserva del sintetizador.
  Los arreglos de concurrencia previos (intercambios atómicos de `_lifetime`, liberación
  segura de recursos, tolerancia a `ObjectDisposedException`) se conservaron intactos.
- La auditoría encontró defectos concretos en los bordes del sistema, no en la
  arquitectura central:
  1. El motor SAPI de la CLI arrancaba con volumen y tono `0.0` (en vez de los valores
     neutros `1.0`), de modo que capturar el estado y restaurarlo tras verificar una voz
     podía dejar SAPI en silencio. Además `SetRate`/`SetVolume`/`SetPitch` aceptaban
     `NaN`/infinito y `RestoreStateAsync` aplicaba la voz y los parámetros en dos tramos
     separados por la compuerta; enumerar voces no compartía la compuerta con
     seleccionar/sintetizar.
  2. El motor directo validaba la petición (`SpeechRequest.Validate`) dentro del worker,
     después de crear la sesión y reservar el sintetizador, publicando estados
     `Preparing`/`Playing` antes de fallar en cada fragmento.
  3. Al drenar el canal, `SpeechPlaybackEngine` ignoraba con `Debug.WriteLine` los fallos
     al liberar streams descartados, sin reportarlos como error recuperable.
  4. En los adaptadores nativos, `AndroidAudioOutput` no cerraba de forma determinista su
     `StreamMediaDataSource`, y `StopAsync` podía perder su aviso si `PlayAsync` aún no
     había instalado las tareas de finalización (bloqueo o arranque de un fragmento ya
     detenido). Los caminos de error de `PlayAsync` y `DisposeAsync` podían saltarse la
     liberación de fuente/búfer/compuerta.
  5. `Program.CleanupAsync` encadenaba las paradas y liberaciones en un `finally`; la
     primera excepción impedía ejecutar los pasos restantes y podía ocultar el error
     original de `Main`.
- No había dispositivo Android/emulador ni `adb` disponible en el entorno, y no existe
  captura acústica de audio real; las pruebas de continuidad auditiva siguen siendo
  responsabilidad de la validación en dispositivo.

---

## 2. Problemas confirmados

| ID | Componente | Problema confirmado | Causa raíz | Estado |
|---|---|---|---|---|
| P1 | `SapiSpeechEngine` | `CaptureState()` devolvía `Volume = 0.0` y `Pitch = 0.0` en un motor nuevo; restaurar tras verificar una voz silenciaba SAPI. | Campos `_volume` y `_pitch` sin inicializar con los valores neutros del contrato (`1.0`). | Corregido y cubierto con prueba. |
| P2 | `SapiSpeechEngine` | `SetRate`/`SetVolume`/`SetPitch` aceptaban `NaN` o infinito; la conversión a entero podía fallar o dejar estado inválido. | Las comparaciones de rango no rechazan `NaN` por sí solas. | Corregido con `double.IsFinite`. |
| P3 | `SapiSpeechEngine` | `RestoreStateAsync` podía dejar voz y parámetros aplicados a medias ante una síntesis concurrente o una espera cancelada. | Seleccionaba la voz bajo la compuerta y escribía los parámetros después, fuera de ella, sin comprobar liberación/cancelación dentro de la sección crítica. | Corregido: una sola toma de compuerta, comprobaciones de liberado/cancelación dentro y neutralización de valores no finitos. |
| P4 | `SapiSpeechEngine` | Enumerar voces podía solaparse con seleccionar o sintetizar sobre el mismo `SpeechSynthesizer`, que no es seguro para uso concurrente. | `GetAvailableVoicesAsync` no tomaba `_gate`. | Corregido: enumeración bajo la misma compuerta, con comprobaciones de liberado y cancelación. |
| P5 | `DirectSpeechPlaybackEngine` | Una petición con `Rate`/`Volume`/`Pitch` inválidos fallaba tarde, tras crear sesión y reservar el motor, publicando estados transitorios y fallando fragmento a fragmento. | Validación dentro del bucle del worker en vez de en la entrada de `PlayAsync`. | Corregido: validación síncrona antes de crear sesión/reserva; el texto vacío conserva la salida `Idle`. |
| P6 | `SpeechPlaybackEngine` | Fallos al liberar un stream descartado del canal se perdían en `Debug.WriteLine`. | `DrainAsync` no reportaba el error. | Corregido: se reporta `SpeechError` recuperable y se continúa drenando. |
| P7 | `AndroidAudioOutput` | El `StreamMediaDataSource` (y la copia en memoria que posee) no se cerraba de forma determinista al detener/liberar o fallar. | La fuente no se rastreaba como recurso propio del adaptador. | Corregido: campo `_dataSource`, cierre atómico en `finally` de `StopInternal`, en el `catch` de `PlayAsync` y en `DisposeAsync`. |
| P8 | `AndroidAudioOutput` / `WindowsAudioOutput` | `StopAsync` podía ejecutarse antes de que `PlayAsync` instalara sus tareas de finalización; `Complete()` no las veía y `PlayAsync` quedaba esperando o iniciaba audio ya detenido. | No existía un testigo de versión que cubriera la ventana entre la compuerta y la instalación de las tareas. | Corregido con `_stopVersion` incremental y comprobaciones tras cada espera. |
| P9 | `AndroidAudioOutput` / `WindowsAudioOutput` | Un fallo en `PlayAsync` o en un paso de `DisposeAsync` podía dejar fuente, búfer, reproductor o compuerta sin liberar. | Limpieza repartida fuera de `finally`/anidada de forma incompleta. | Corregido: limpieza en `finally` y `try/finally` anidados en ambos adaptadores. |
| P10 | `Program` (CLI) | Un error al detener o liberar un recurso impedía ejecutar los pasos restantes de limpieza y podía sustituir al error original de `Main`. | Pasos secuenciales sin captura individual dentro del `finally`. | Corregido: `RunCleanupStepsAsync` ejecuta todos los pasos y reporta cada fallo sin propagarlo; `ReportCleanupError` tolera fallos del sink de diagnóstico. |
| P11 | `SpeechPlaybackEngine` / `DirectSpeechPlaybackEngine` | Tras detener o finalizar una lectura, ambos motores seguían reteniendo `_activeRequest` y `_activeSegments` (la petición y el texto segmentado completo del documento) hasta la siguiente reproducción o la liberación del motor. | Al detener, `StopCoreAsync` intercambiaba la sesión antes de que el `finally` del worker comprobara su identidad, de modo que la limpieza condicional no se ejecutaba. | Corregido: `StopCoreAsync` y el `finally` de finalización sueltan petición, segmentos y token del llamador; los saltos capturan lo necesario antes de detener. Cubierto por 4 pruebas nuevas. |
| P12 | `WindowsSpeechSynthesizer` / `AndroidSpeechSynthesizer` / `MauiSpeechEngine` | `SetRate`/`SetVolume`/`SetPitch` y `RestoreStateAsync` aceptaban `NaN`/infinito (`Math.Clamp` deja pasar `NaN`) y los adaptadores nativos no revalidaban motor liberado ni cancelación dentro de la compuerta. | Mismo patrón de estado sin saneado y restauración en dos fases corregido en SAPI (P2/P3), aún presente en los sintetizadores de plataforma. | Corregido: solo valores finitos; no finitos → neutro `1.0` al restaurar; comprobaciones de liberado/cancelación antes y dentro de la compuerta; voz y parámetros aplicados de forma coherente. |

---

## 3. Problemas potenciales descartados o aplazados

- **Valores `NaN`/liberado en `RestoreStateAsync` de los sintetizadores de plataforma**
  (`WindowsSpeechSynthesizer`/`AndroidSpeechSynthesizer`/`MauiSpeechEngine`): en una
  primera pasada se revisaron y aplazaron; en la segunda pasada de verificación se
  endurecieron finalmente (P12) y se compilaron para Windows y Android. Su
  comportamiento nativo en dispositivo sigue sin validación acústica.
- **`VoiceVerificationService` aún cachea como verificada una voz cuando falla la
  restauración del estado**: comportamiento conocido y documentado; no se modificó en
  esta pasada para no cambiar la política de catálogo sin validación de dispositivo.
- **`RaiseStatus` y generación en el momento de emitir**: un suscriptor podría observar
  un estado de una generación ya superada; ya está mitigado en UI/CLI con
  `SessionGeneration` y queda como deuda.
- **Invocación de eventos de suscriptores (`Safe`) que absorbe excepciones**: decisión
  deliberada para no tumbar la reproducción por un suscriptor; se mantiene.
- **`PauseAsync`/`ResumeAsync` del motor directo fuera de `_sessionGate`**: revisado,
  no se tocó; el motor directo sigue usando su propia disciplina y pruebas.
- **Duplicación del pipeline de utterances en Android** (`Synthesize`/`Speak`): se
  consideró extraerlo, pero sin compilación/prueba en dispositivo el riesgo supera el
  beneficio; queda documentado.
- **Segmentación O(n) sobre el texto en memoria**: no se introdujo segmentación en
  streaming; queda como deuda de rendimiento para documentos enormes.
- **`SetNextMediaPlayer` (Android) / `MediaPlaybackList` (Windows) para eliminar el
  hueco entre fragmentos**: descartado sin medición acústica en dispositivo; el hueco
  residual de `PrepareAsync` no se declara eliminado.
- **Tono en SAPI 5**: `SpeechSynthesizer` no expone control de tono; el valor se conserva
  en el estado pero no se aplica a la síntesis (limitación documentada, no se simula).
- **Voz offline sin verificación real**: no se marcó ninguna voz como offline sin la
  síntesis de muestra correspondiente; no se añadieron afirmaciones nuevas de offline.

---

## 4. Causas raíz

1. **Estado inicial implícito en lugar del contrato**: los campos de estado de SAPI se
   apoyaban en el valor por defecto de C# (`0.0`), que no coincide con el neutro del
   contrato (`1.0`). El mismo patrón de "aplicar en dos fases" permitió observar estados
   parciales.
2. **Validación en la capa equivocada**: validar dentro del worker convertía un error de
   parámetros del llamador en una sesión fallida con eventos y reserva de motor.
3. **Errores de limpieza tratados como ruido**: `Debug.WriteLine` no es un canal de
   reporte observable; los fallos de liberación de recursos deben clasificarse como
   recuperables y notificarse.
4. **Carreras de ciclo de vida nativo**: los adaptadores reutilizan un reproductor y
   esperan callbacks nativos; sin un testigo de versión, una parada concurrente con la
   instalación de listeners/TCS se pierde. La propiedad de fuentes nativas (como el
   `MediaDataSource`) debe ser explícita y liberarse en `finally` para sobrevivir a
   excepciones nativas.
5. **`finally` no tolerante a fallos**: una secuencia de limpieza dentro de un único
   `try` hace que el primer error cancele el resto y sustituya la excepción original.

---

## 5. Arquitectura antes y después

La arquitectura no cambia de forma: se mantienen un único motor con búfer y un único
motor directo para texto y código, un `PlaybackSessionHandle` por sesión, reserva por
motor en `ISpeechEngineCoordinator`, adaptadores Android/Windows independientes donde
los mecanismos difieren y el composition root como dueño de las dependencias inyectadas.
Los cambios endurecen los bordes:

| Área | Antes | Después |
|---|---|---|
| Entrada del motor directo | Segmentaba, creaba sesión/reserva y validaba en el worker. | Valida el primer `SpeechRequest` antes de crear sesión o reservar; el vacío termina en `Idle`. |
| Drenaje del canal con búfer | Fallo de `DisposeAsync` de un fragmento descartado solo iba a `Debug`. | Se reporta `SpeechError` recuperable por fragmento y se sigue drenando. |
| Estado SAPI | Defaults `0.0`; parámetros aceptaban `NaN`; restauración en dos fases; enumeración sin compuerta. | Defaults `1.0`; solo valores finitos; restauración atómica bajo una compuerta; enumeración bajo la misma compuerta. |
| Salida Android | Fuente de datos sin dueño explícito; parada concurrente podía perderse; limpieza parcial en errores. | `_dataSource` rastreado y cerrado en `finally`/error/liberación; `_stopVersion` cubre la ventana de parada; `PlayAsync` y `DisposeAsync` limpian todo. |
| Salida Windows | Parada concurrente podía perderse; limpieza de fuente/búfer dependía del flujo normal. | `_stopVersion`; `StopInternal` limpia fuente y búfer en `finally`; `PlayAsync` limpia en `catch`; `DisposeAsync` libera reproductor y compuerta en `finally` anidados. |
| Limpieza CLI | Secuencia en un `finally`; el primer fallo saltaba el resto y podía tapar el error original. | `RunCleanupStepsAsync` ejecuta los cinco pasos, reporta cada error con diagnóstico y stderr de respaldo, y nunca propaga desde la limpieza. |
| Referencias de sesión | Al detener o finalizar, los motores retenían la petición y los segmentos del documento hasta la siguiente lectura. | `StopCoreAsync` y el `finally` de finalización liberan petición, segmentos y token del llamador. |
| Estado de sintetizadores de plataforma | `NaN`/infinito llegaban a nativos; restauración sin revalidar liberado/cancelación. | Solo valores finitos; restauración saneada y revalidada dentro de la compuerta en Windows, Android y MAUI. |

Flujo de reproducción (sin cambios de diseño): petición → segmentación lingüística →
sesión con generación/CTS/reserva → síntesis con reintentos y prefetch acotado →
salida nativa → estados con `SessionGeneration` → liberación única de recursos.
Los adaptadores siguen separados porque Android usa `MediaPlayer` sobre archivo o
`MediaDataSource` y Windows usa `MediaPlayer` WinRT sobre `MediaSource`/stream; no se
creó ningún motor de reproducción paralelo.

---

## 6. Archivos modificados

### Código

| Archivo | Cambio |
|---|---|
| `src/Lector.Cli/SapiSpeechEngine.cs` | Defaults neutros, guardas `double.IsFinite`, `RestoreStateAsync` atómica con comprobaciones de liberado/cancelación, enumeración de voces bajo compuerta. |
| `src/Lector.Core/Speech/DirectSpeechPlaybackEngine.cs` | Validación previa de la petición antes de crear sesión/reserva; salida `Idle` del texto vacío con contadores reiniciados. |
| `src/Lector.Core/Speech/SpeechPlaybackEngine.cs` | `DrainAsync` reporta como `SpeechError` recuperable los fallos al liberar streams descartados. |
| `src/Lector.App/Speech/AndroidAudioOutput.cs` | Propiedad y cierre de `_dataSource`; testigo `_stopVersion`; limpieza en `catch`/`finally`; `DisposeAsync` con `try/finally` anidados. |
| `src/Lector.App/Speech/WindowsAudioOutput.cs` | Testigo `_stopVersion`; limpieza de fuente/búfer en `finally`; `catch` de `PlayAsync`; `DisposeAsync` garantiza reproductor y compuerta. |
| `src/Lector.Cli/Program.cs` | `CleanupAsync` sobre `RunCleanupStepsAsync`; reporte de errores de limpieza sin propagación y con respaldo por stderr. |
| `src/Lector.Cli/Lector.Cli.csproj` | `InternalsVisibleTo` para `Lector.Cli.Tests` (probar la secuencia de limpieza). |
| `src/Lector.Core/Speech/SpeechPlaybackEngine.cs` | Además de P6: `StopCoreAsync` y el `finally` de finalización sueltan `_activeRequest`, `_activeSegments` y `_activeCallerToken` (P11). |
| `src/Lector.Core/Speech/DirectSpeechPlaybackEngine.cs` | Además de P5: limpieza de petición/segmentos/token al detener y al finalizar (P11). |
| `src/Lector.App/Speech/WindowsSpeechSynthesizer.cs` | Saneado de `SetRate`/`SetVolume`/`SetPitch`; `RestoreStateAsync` valida liberado/cancelación antes y dentro de `_gate` y neutraliza no finitos (P12). |
| `src/Lector.App/Speech/AndroidSpeechSynthesizer.cs` | Saneado de parámetros; `RestoreStateAsync` valida liberado/cancelación dentro de `_gate` y neutraliza no finitos para voz/velocidad/tono/volumen (P12). |
| `src/Lector.App/Speech/MauiSpeechEngine.cs` | Saneado de `SetRate`/`SetVolume`/`SetPitch` y de la restauración de estado (P12). |

### Pruebas nuevas

| Archivo | Cobertura |
|---|---|
| `tests/Lector.Core.Tests/DirectSpeechPlaybackValidationTests.cs` | 7 casos teóricos de parámetros inválidos (fallo síncrono sin sesión) + texto vacío termina en `Idle`. |
| `tests/Lector.Core.Tests/PlaybackCleanupReportingTests.cs` | Un stream descartado que falla al liberarse se reporta como error recuperable y no impide completar la limpieza. |
| `tests/Lector.Cli.Tests/SapiSpeechEngineStateTests.cs` | Defaults neutros, neutralización de valores no finitos al restaurar, `ObjectDisposedException` al restaurar/enumerar tras liberar (guardadas por Windows y disponibilidad SAPI real). |
| `tests/Lector.Cli.Tests/CleanupStepsTests.cs` | La limpieza continúa tras fallos, reporta cada error con su mensaje y no reporta nada cuando todo va bien. |
| `tests/Lector.Core.Tests/PlaybackReadingRetentionTests.cs` | 4 pruebas: ambos motores sueltan petición y segmentos al completar y al detener, y los conservan mientras la lectura sigue activa. |

### Documentación

| Archivo | Cambio |
|---|---|
| `docs/informes/auditoria-motor-audio-2026-12-16.md` | Este informe. |
| `docs/arquitectura/ADR-0003-sistema-de-audio.md` | Enmienda con las decisiones de validación temprana, reporte de errores de limpieza y protocolo de parada de adaptadores. |
| `README.md` | Cifras de pruebas re-medidas. |
| `docs/estado-de-etapas.md` | Sección nueva con la evidencia de esta pasada. |

---

## 7. Correcciones implementadas

1. **SAPI (CLI)** — `_volume` y `_pitch` se inicializan en `1.0`; `SetRate`,
   `SetVolume`, `SetPitch` ignoran valores no finitos; `RestoreStateAsync` toma `_gate`
   una sola vez, revalida `_disposed` y cancelación dentro, normaliza `Rate` a
   `[0.1, 5.0]`, `Volume` a `[0.0, 1.0]` y `Pitch` a `[0.0, 2.0]` (no finitos → `1.0`) y
   aplica voz y parámetros juntos; `GetAvailableVoicesAsync` toma la misma compuerta y
   comprueba cancelación en la enumeración. `DisposeAsync` conserva la espera acotada de
   2 s y la liberación segura de la compuerta.
2. **Validación temprana del motor directo** — `PlayCoreAsync` segmenta y, si hay
   fragmentos, valida el primer `SpeechRequest` antes de crear el CTS o pedir la reserva;
   un error de parámetros sale de `PlayAsync` sin estados transitorios ni reserva
   huérfana. El texto vacío reinicia contadores y publica `Idle`.
3. **Reporte de liberación de búfer** — `DrainAsync` captura la excepción de
   `DisposeAsync` de cada fragmento descartado y llama a `ReportError` con un
   `SpeechError` recuperable; el drenaje y la limpieza de sesión continúan.
4. **Salida Android** — `_dataSource` se guarda al asignarlo al reproductor; si
   `SetDataSource` falla se cierra de inmediato; `StopInternal` libera el temporal de
   respaldo y la fuente en `finally` después de `Reset`/`Release`; `PlayAsync` captura
   `_stopVersion` antes de la compuerta y lo comprueba tras cada espera, limpiando si hubo
   parada; el `catch` general llama a `StopInternal`; `DisposeAsync` libera reproductor,
   temporales/fuente, listeners y compuerta con `try/finally` anidados.
5. **Salida Windows** — mismo protocolo `_stopVersion` para la ventana entre la compuerta
   y la instalación del TCS; `StopInternal` libera fuente y búfer propio en `finally`;
   `PlayAsync` limpia en `catch`; `DisposeAsync` libera el reproductor y la compuerta
   aunque falle el primero.
6. **Limpieza de la CLI** — `CleanupAsync` delega en `RunCleanupStepsAsync` con cinco
   pasos (detener reproducción si está ocupada, liberar reproductor, liberar motor SAPI,
   liberar servicios SQLite, limpiar pools). Cada paso se ejecuta aunque falle el anterior;
   `ReportCleanupError` registra en diagnóstico y, si el sink falla, escribe en stderr sin
   propagar. El error original de `Main` nunca se sustituye por uno de limpieza.
7. **Retención de lectura en ambos motores (P11, segunda pasada)** — `StopCoreAsync` de
   `SpeechPlaybackEngine` y `DirectSpeechPlaybackEngine` limpia `_activeRequest`,
   `_activeSegments` y `_activeCallerToken` bajo `_sync` tras publicar el estado terminal;
   el `finally` de finalización natural hace lo mismo si la sesión sigue siendo la vigente.
   Un documento extenso ya no queda retenido hasta la siguiente reproducción. Los saltos
   capturan petición/token/segmentos antes de detener, por lo que la navegación no cambia.
8. **Estado de sintetizadores de plataforma (P12, segunda pasada)** —
   `WindowsSpeechSynthesizer`, `AndroidSpeechSynthesizer` y `MauiSpeechEngine` ignoran
   valores no finitos en `SetRate`/`SetVolume`/`SetPitch`; `RestoreStateAsync` convierte
   no finitos al neutro `1.0`, valida `ObjectDisposedException` y cancelación antes de la
   compuerta y los revalida dentro de ella (Windows y Android), y aplica voz y parámetros
   sin dejar estado parcial por una espera cancelada. En Android el volumen saneado se
   asigna bajo la misma compuerta antes de tocar el TTS nativo.

---

## 8. Pruebas automatizadas ejecutadas y resultados

Todas las cifras finales se midieron el 2026-12-16 con el SDK 10.0.404 en la segunda
pasada de verificación, después del último cambio de código (incluidas las pruebas de
saltos y navegación de PROMPT 11 que ya estaban en el árbol). Comandos ejecutados (con el
SDK del perfil en `PATH`):

| Suite | Comando | Resultado |
|---|---|---|
| Core | `dotnet test tests/Lector.Core.Tests/Lector.Core.Tests.csproj` | ✅ **629/629** (32 s) |
| Infrastructure | `dotnet test tests/Lector.Infrastructure.Tests/Lector.Infrastructure.Tests.csproj` | ✅ **169/169** (1 m 31 s) |
| CLI | `dotnet test tests/Lector.Cli.Tests/Lector.Cli.Tests.csproj` | ✅ **34/34** (11 s) |
| App (presentación, sin UI real) | `dotnet test tests/Lector.App.Tests/Lector.App.Tests.csproj` | ✅ **145/145** (4 s) |
| **Total** | | ✅ **977/977** |

Nota: la primera pasada de esta auditoría reportó 924/924 (Core 580, Infrastructure 169,
CLI 34, App 141) antes de que la sesión de PROMPT 11 añadiera 49 pruebas (45 Core + 4 App).
La segunda pasada añadió las 4 pruebas de `PlaybackReadingRetentionTests` (Core):
625 + 4 = 629; 629 + 169 + 34 + 145 = 977.

Guardas y compilaciones:

| Comprobación | Resultado |
|---|---|
| `scripts/comprobar-capas.ps1` | ✅ EXIT=0 en la segunda pasada (límites de UI, pureza de presentación, CLI y grafo de referencias) |
| `Lector.App` Windows (`-f net10.0-windows10.0.19041.0 -c Debug -warnaserror`) | ✅ 0 errores, 0 advertencias en la segunda pasada tras P12 (2 m) |
| `Lector.App` Android (`-f net10.0-android -c Debug -warnaserror`) | ✅ 0 errores, 0 advertencias en la segunda pasada tras P12 (2 m 18 s); primera compilación completa: 15 m 06 s |

Nota sobre el primer intento Android: falló con `XAPRAS7009` ("PE image does not have
metadata") al procesar ensamblados intermedios. Se limpiaron únicamente las carpetas
generadas `src/Lector.App/obj/Debug/net10.0-android` y `bin/Debug/net10.0-android` y la
recompilación terminó con 0 errores y 0 advertencias; el fallo era de artefactos
corruptos por el reinicio del entorno, no del código.

Cobertura de los escenarios exigidos por PROMPT 09 (pruebas simuladas, no acústicas):
texto corto y largo, muchos fragmentos, pausa/reanudación repetida, cancelación en todos
los estados, cambio de voz, reinicio tras detener, fallos de síntesis, liberación de
recursos, concurrencia, finalización inesperada del proveedor y sesiones largas ya están
cubiertos por las suites existentes (`ContinuousPlaybackTests`,
`AudioRefactorConcurrencyTests`, `PlaybackSkipTests`, `SegmenterAndPlaybackTests`,
`EngineCoordinationTests`, entre otras). La primera pasada añadió 15 pruebas:

- `DirectSpeechPlaybackValidationTests`: 7 casos teóricos de parámetros inválidos que
  fallan antes de crear sesión/reserva + texto vacío que termina en `Idle`.
- `PlaybackCleanupReportingTests`: un fragmento descartado cuyo `DisposeAsync` falla se
  reporta como `SpeechError` recuperable y la parada se completa.
- `SapiSpeechEngineStateTests`: defaults neutros, neutralización de valores no finitos y
  `ObjectDisposedException` tras liberar (4 pruebas, guardadas por Windows y SAPI real).
- `CleanupStepsTests`: la limpieza continúa tras fallos y reporta cada uno; sin fallos no
  reporta (2 pruebas).

La segunda pasada añadió 4 pruebas de retención de lectura (`PlaybackReadingRetentionTests`):
ambos motores conservan petición y segmentos durante la lectura activa y los sueltan al
completar y al detener.

Relación con la línea base: la cifra real de Core al inicio de la primera pasada era 571
(el README aún mostraba 566 por refactorizaciones previas) y llegó a 580 (+9); CLI pasó
de 28 a 34 (+6). Después, PROMPT 11 sumó 49 pruebas (Core 625, App 145). La segunda pasada
sumó 4 en Core (629). Infrastructure (169) y App (145) incluyen pruebas de esas
refactorizaciones previas que ya estaban en el árbol de trabajo. No se eliminó ninguna
prueba.

---

## 9. Validación en dispositivo real

### Android

- **Estado: PENDIENTE.** En el entorno no hay `adb` en `PATH` ni dispositivo/emulador
  conectado. No se instaló ni ejecutó la app, y no hay medición acústica.
- Queda pendiente el checklist de `scripts/validacion-audio-dispositivo.ps1`: texto corto
  y largo, código fuente, muchos fragmentos, pausa/reanudación repetida, cancelación en
  todos los estados, cambio de voz, reinicio tras detener, fallo de síntesis, liberación
  de recursos, sesión larga y medición de silencios acústicos > 50 ms.
- La compilación Android con `-warnaserror` terminó con **0 errores y 0 advertencias**,
  tanto en la primera pasada como en la segunda tras P12 (sección 8), pero compilar no
  valida el comportamiento acústico ni de ciclo de vida nativo. No hay `adb` ni
  dispositivo/emulador para instalar y ejecutar la app.

### Windows

- **Estado de audio acústico: PENDIENTE.** No se realizó captura de bucle/loopback ni
  medición de intervalos entre fragmentos. No se declara reproducción "sin huecos"
  (*gapless*).
- La compilación Windows con `-warnaserror` terminó con **0 errores y 0 advertencias**
  (sección 8). Las 4 pruebas SAPI de la CLI se ejecutaron en este host Windows (34/34 de
  la suite CLI) y validan estado, restauración y liberación, no la continuidad acústica.
- Queda pendiente el mismo checklist en la app Windows sin empaquetar (*unpackaged*),
  que requiere Windows App Runtime 1.8 y `DOTNET_ROOT`.

---

## 10. Deuda técnica restante

- P12 (saneado/restauración de estado en sintetizadores de plataforma) está corregido y
  compilado, pero no existe validación en dispositivo del comportamiento nativo resultante
  (ni de sus voces/parámetros tras liberar o cancelar).
- `VoiceVerificationService`: una voz puede quedar cacheada como verificada si la
  restauración del estado falla después de la síntesis de muestra.
- `RaiseStatus`: el estado podría emitirse con una generación ya superada; la UI/CLI lo
  filtran por `SessionGeneration`.
- `DirectSpeechPlaybackEngine.PauseAsync`/`ResumeAsync` no pasan por `_sessionGate`.
- `Safe` absorbe excepciones de suscriptores de eventos (comportamiento deliberado).
- Pipeline de utterances duplicado en `AndroidSpeechSynthesizer` (`Synthesize`/`Speak`).
- Segmentación en lista O(n) sobre el texto ya en memoria; sin segmentación en streaming.
- Sin eliminación del hueco entre fragmentos (`SetNextMediaPlayer`/`MediaPlaybackList`
  no adoptados sin dispositivo); sin métricas acústicas reales en Android ni Windows.
- Los adaptadores de `Lector.App` no tienen pruebas unitarias propias en
  `Lector.App.Tests` (solo compilación e inspección); los cambios P12 y la limpieza de
  adaptadores están compilados, pero la validación de carreras nativas requiere
  dispositivo o pruebas instrumentadas.
- Las pruebas SAPI se omiten silenciosamente si el host no tiene SAPI disponible (xUnit 2
  no permite omisión dinámica desde el cuerpo); en un host Windows con SAPI se ejecutan.
- `ReportCleanupError` usa el sink de diagnóstico existente; no hay un test de integración
  del proceso CLI completo que provoque fallos reales en cada paso de limpieza.

---

## 11. Conclusión

Los doce problemas confirmados —diez en la primera pasada y dos en la segunda pasada de
verificación independiente— quedan corregidos en código y, en el caso de Core y CLI,
respaldados por pruebas de regresión nuevas. La arquitectura de reproducción no se
duplicó ni se sustituyó: se reforzaron la validación de entrada, la atomicidad del estado
SAPI y de los sintetizadores de plataforma, el reporte de errores de limpieza, la
propiedad de recursos nativos, la limpieza de referencias de sesión al detener/finalizar
y la limpieza ante fallos en los adaptadores y en el composition root de la CLI.

Queda explícitamente pendiente la validación en dispositivo real Android y Windows
(incluida toda medición acústica de continuidad), así como la deuda técnica enumerada.
Nada de lo pendiente se declara resuelto.
