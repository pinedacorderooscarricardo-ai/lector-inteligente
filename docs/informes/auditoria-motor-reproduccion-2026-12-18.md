# Auditoría integral del motor de reproducción (2026-12-18)

Alcance: `SpeechPlaybackEngine`, `DirectSpeechPlaybackEngine`, `MauiSpeechEngine`,
`SapiSpeechEngine`, `PlaybackSession`, `CliPlaybackCoordinator`, la máquina de
estados, el prefetch adaptativo, la pausa compartida, la identidad de sesión y los
adaptadores nativos de `Lector.App/Speech` (Android/Windows). El árbol de trabajo
contenía cambios de otros frentes (resegmentación de saltos, procesamiento de
texto, documentos) que **no se revirtieron** y sobre los que esta auditoría no
intervino.

## 1. Problemas encontrados

| ID | Componente | Problema | Causa raíz | Estado |
|---|---|---|---|---|
| R1 | `WindowsAudioOutput.PlayAsync` | Una parada concurrente podía convertir una detención limpia en `NullReferenceException`: la espera leía el campo `_ended` después de `await`s, y `StopAsync`/`MediaFailed` lo completan y anulan antes de tomar la compuerta. | La referencia del TCS de fin solo existía en el campo compartido; entre instalarlo y esperarlo podía anularse. | Corregido: referencia local del TCS (el campo solo se usa para completarlo desde otro hilo) y el TCS anterior se completa al reemplazarlo. |
| R2 | `WindowsAudioOutput.PauseAsync` / `ResumeAsync` | Falso fallo intermitente: `MediaPlayer.Pause()`/`Play()` no cambian `PlaybackState` de forma síncrona, y leerlo justo después declaraba «no se pudo pausar». Evidencia: D-02 falló en la ejecución completa de integración (`InvalidOperationException: El reproductor de Windows no pudo pausar…`) y pasó al reejecutarse aislado. | El adaptador exigía el estado final en el instante siguiente a la llamada. | Corregido: confirmación por evento `PlaybackSession.PlaybackStateChanged` con plazo acotado (5 s), sin sondeo. `_pausedByUs` solo se marca si la pausa es real y el fragmento no había terminado. |
| R3 | `SpeechPlaybackEngine.StopCoreAsync` / `DirectSpeechPlaybackEngine.StopCoreAsync` | El estado terminal `Stopped` podía publicarse dos veces: si el worker ya lo había emitido (cancelación del token del llamador) y `StopAsync` llegaba después, `TryTransition(generation, Stopped)` devolvía `true` porque el estado ya era el destino y volvía a emitir el evento. | La comprobación de transición no distinguía «cerró ahora» de «ya estaba cerrado». | Corregido con `PlaybackStateMachine.TryCompleteStop`: solo acepta el paso real `Stopping → Stopped`; el segundo camino no republica. |
| R4 | Ambos motores, fallo de configuración en `PlayCoreAsync` | Si `SetRate/SetVolume/SetPitch` falla, nadie llega a poseer el worker y la petición y los segmentos del documento quedaban retenidos hasta la siguiente reproducción. | La limpieza de referencias vivía solo en el `finally` del worker y en `StopCoreAsync`. | Corregido: la rama de fallo suelta `_activeRequest`, `_activeSegments` y `_activeCallerToken` bajo `_sync`. |
| R5 | `PlaybackSessionHandle.Cancel` | Un callback registrado por un proveedor nativo que lanza convertía `Cancel()` en `AggregateException` (la cancelación agrega las excepciones de los callbacks), abortando la limpieza de `Stop`/`Dispose`. | Solo se toleraba `ObjectDisposedException`. | Corregido: se tolera también `AggregateException`; la cancelación siempre se completa. |
| R6 | `DirectSpeechPlaybackEngine.PauseAsync`/`ResumeAsync` | Ignoraban el token del llamador: un `ResumeAsync` con token ya cancelado reanudaba silenciosamente, a diferencia del motor con búfer (que conserva `Paused`). | Falta de comprobación de cancelación en la entrada. | Corregido: ambos métodos lanzan `OperationCanceledException` con token cancelado y no alteran el estado. |
| R7 | Observabilidad (ambos motores) | Solo se registraban errores; no había rastro de creación de sesión, pausa, reanudación, detención, finalización ni correlación por sesión. | El sink de diagnóstico se usaba únicamente en el embudo de errores. | Corregido: diagnóstico estructurado con `[sesión {generación}]` como identificador de correlación, sin registrar nunca el texto del usuario. |

## 2. Causas raíz verificadas

1. **Estado compartido esperado por el hilo equivocado** (R1, R2): adaptadores que
   asumían que una llamada nativa deja su estado visible al regresar. `MediaPlayer`
   aplica pausa/reanudación de forma asíncrona y notifica por evento.
2. **Transiciones idempotentes confundidas con cierres nuevos** (R3): `TryTransition`
   devuelve `true` también cuando el estado ya era el destino, lo que es correcto para
   transiciones intermedias pero no para publicar un terminal una sola vez.
3. **Referencias de sesión limpiadas solo en el camino feliz** (R4): la retención del
   documento se resolvía en el `finally` del worker, que no existe si el fallo ocurre
   antes de poseerlo.
4. **Contratos de cancelación heterogéneos** (R5, R6): la cancelación es limpieza y no
   debe propagar fallos de terceros; la pausa/reanudación debe responder al token del
   llamador igual en ambos motores.
5. **Diagnóstico limitado a errores** (R7): sin eventos de ciclo de vida no se puede
   reconstruir el orden de los acontecimientos de una sesión fallida.

## 3. Archivos modificados

Código:

| Archivo | Cambio |
|---|---|
| `src/Lector.App/Speech/WindowsAudioOutput.cs` | TCS de fin con referencia local (R1); confirmación por evento de pausa/reanudación con plazo (R2). |
| `src/Lector.Core/Speech/PlaybackStateMachine.cs` | `TryCompleteStop`: cierre terminal único (R3). |
| `src/Lector.Core/Speech/PlaybackSessionHandle.cs` | `Cancel` tolera callbacks que lanzan (R5). |
| `src/Lector.Core/Speech/SpeechPlaybackEngine.cs` | `TryCompleteStop` en la parada (R3); limpieza en fallo de configuración (R4); diagnóstico estructurado y errores de salida por el embudo común (R7). |
| `src/Lector.Core/Speech/DirectSpeechPlaybackEngine.cs` | Cancelación de Pause/Resume (R6); `TryCompleteStop` (R3); limpieza en fallo de configuración (R4); diagnóstico estructurado (R7). |

Pruebas:

| Archivo | Cambio |
|---|---|
| `tests/Lector.Core.Tests/PlaybackLifecycleHardeningTests.cs` | Nuevo: 5 regresiones de R3–R6. |
| `tests/Lector.Core.Tests/PlaybackDiagnosticsTests.cs` | Nuevo: 4 pruebas de R7 (ciclo de vida con generación, sin texto del usuario, advertencias/errores en fallo de síntesis). |
| `tests/Lector.Core.Tests/SkipTestKit.cs` | Gancho opcional `OnSetRate` en los motores simulados para provocar el fallo de configuración (R4). |

Documentación:

| Archivo | Cambio |
|---|---|
| `docs/informes/auditoria-motor-reproduccion-2026-12-18.md` | Este informe. |
| `docs/arquitectura/ADR-0003-sistema-de-audio.md` | Enmienda 2026-12-18 con las decisiones de esta auditoría. |
| `docs/estado-de-etapas.md` | Sección nueva con la evidencia de esta pasada. |

## 4. Correcciones implementadas

1. **Espera de fin de fragmento segura** (R1): `PlayAsync` conserva el
   `TaskCompletionSource` localmente y espera esa referencia; `StopAsync`,
   `MediaFailed` y la cancelación del token pueden completarlo y anular el campo sin
   provocar `NullReferenceException`. Al instalar uno nuevo se completa el anterior.
2. **Pausa/reanudación confirmada por evento** (R2): se espera
   `PlaybackStateChanged` hasta `Paused`/`None` (o `Playing` al reanudar) con plazo de
   5 s; un plazo vencido sí es un fallo real. La marca `_pausedByUs` solo se activa
   con pausa confirmada y fragmento aún pendiente (no se repite audio ya terminado).
3. **Cierre terminal único** (R3): `TryCompleteStop` sustituye a la transición a
   `Stopped` en las paradas de ambos motores; el worker y `StopAsync` no duplican el
   evento.
4. **Limpieza en el fallo de configuración** (R4): la sesión se cancela y libera y se
   sueltan petición/segmentos/token antes de publicar el estado de error.
5. **Cancelación robusta de sesión** (R5): `Cancel` absorbe `AggregateException` de
   callbacks ajenos.
6. **Contrato de Pause/Resume del motor directo** (R6): el token cancelado lanza
   `OperationCanceledException` y deja el estado en `Paused`.
7. **Diagnóstico estructurado** (R7): cada entrada usa la generación de sesión como
   correlación; se registran inicio, pausa, reanudación, fragmentos (Debug), detención
   con latencia, finalización, cancelación de pipeline y errores con su gravedad
   recuperable/no recuperable. Nunca se registra el texto del usuario.

## 5. Pruebas añadidas

- `StateMachine_TryCompleteStopClosesARealStopExactlyOnce`: sin detención no cierra;
  `Stopping → Stopped` una sola vez; generación antigua rechazada.
- `SessionHandle_CancelToleratesAThrowingRegistration`: un callback ajeno que lanza
  no impide cancelar.
- `Direct_ResumeWithCanceledToken_ThrowsAndKeepsPaused`: el resume cancelado conserva
  `Paused` y un intento posterior reanuda.
- `Buffered_ConfigurationFailure_ReleasesSessionReferences` y
  `Direct_ConfigurationFailure_ReleasesSessionReferences`: tras el fallo de
  configuración no quedan petición ni segmentos retenidos.
- `Buffered_PlayToCompletion_LogsLifecycleWithGenerationAndWithoutUserText`,
  `Buffered_Stop_LogsStopWithoutDuplicatingTheTerminalState`,
  `Direct_PauseResumeAndCompletion_LogLifecycle`,
  `Buffered_SynthesisFailures_AreLoggedAsWarningsOrErrorsWithoutUserText`.

## 6. Pruebas ejecutadas y resultados

(Línea base antes de los cambios: Core 652/652, App 145/145, CLI 84/84,
Integración Windows 29/30 con D-02 intermitente.)

<!-- RESULTADOS -->
Mediciones finales del 2026-12-18, con el SDK 10.0.404, sobre el árbol definitivo
(después del último cambio de código):

| Suite | Comando | Resultado |
|---|---|---|
| Core | `dotnet test tests/Lector.Core.Tests` | ✅ **661/661** (652 de línea base + 9 nuevas) |
| CLI | `dotnet test tests/Lector.Cli.Tests` | ✅ **84/84** |
| App (presentación, sin UI real) | `dotnet test tests/Lector.App.Tests` | ✅ **145/145** |
| Infrastructure | `dotnet test tests/Lector.Infrastructure.Tests` | ✅ **182/182** |
| Integración núcleo (clase A) | `dotnet test tests/Lector.Integration.Core` | ✅ **21/21** |
| Integración Windows (clases B y D, SAPI/WinRT/MediaPlayer reales + loopback) | `dotnet test tests/Lector.Integration.Windows` | ✅ **30/30** |
| **Total** | | ✅ **1123/1123** |

Ninguna prueba se eliminó: todas las cifras de línea base se conservan y las
nuevas se suman.

Compilaciones y guardas:

| Comprobación | Resultado |
|---|---|
| `Lector.App` Windows (`-f net10.0-windows10.0.19041.0 -c Debug -warnaserror`) | ✅ 0 advertencias, 0 errores |
| `Lector.App` Android (`-f net10.0-android -c Debug -warnaserror`, JDK 17 + Android SDK del perfil) | ✅ 0 advertencias, 0 errores |

Integración real de esta pasada (Windows, con endpoint de audio virtual):

- La suite completa de Windows quedó **30/30** (antes 29/30 por el falso fallo
  intermitente de D-02). D-01…D-04 (`WindowsAudioOutput` real con `MediaPlayer`)
  pasan tras la corrección R2 y cubren reproducción, pausa/reanudación con
  posición real, parada y asincronía.
- La captura loopback WASAPI (D-20/D-21) sigue verde: señal real en el endpoint,
  sin exigir ausencia de discontinuidades del entorno virtual.
- Android real: **no ejecutado** (sin dispositivo ni emulador). Solo compilación.

## 7. Problemas que permanecen pendientes

1. **Ventana pausa/inicio de fragmento (motor con búfer).** Intercalado real
   documentado: el consumidor comprueba la compuerta de pausa, y justo después
   `PauseAsync` cierra la compuerta y ejecuta `_output.PauseAsync` antes de que el
   consumidor llegue al `Start()` del reproductor (la preparación nativa puede tardar
   decenas de ms). La pausa física no encuentra audio sonando y el fragmento en
   vuelo se reproduce entero mientras el estado ya es `Paused`; el siguiente queda
   bloqueado en la compuerta. Cerrarlo del todo exige un protocolo de mano entre
   motor y salida (o cancelar la preparación y repetir el fragmento), lo que cambia
   semántica que no puede validarse acústicamente aquí. No se ocultó con esperas.
2. **Bloqueo del patrón combinado pausa + salto + cancelación + reinicio.** Fue un
   incidente registrado en la suite de integración previa (host de pruebas
   bloqueado, `blame-hang` a los 5 min). No se reprodujo en esta sesión y no hay
   volcado de pila que lo explique; las rutas individuales están verdes. Investigarlo
   con volcado es lo que falta.
3. **Android real.** Sin dispositivo ni emulador: `AndroidSpeechSynthesizer` y
   `AndroidAudioOutput` solo se han validado por compilación e inspección, nunca con
   el TTS nativo.
4. **Validación perceptual/acústica.** No se evalúa inteligibilidad ni naturalidad;
   requiere escucha humana.
5. **Ciclo de vida de la app MAUI** (segundo plano, suspensión, desconexión de
   audio): no ejecutable en este equipo.
6. **`DirectSpeechPlaybackEngine.PauseAsync`/`ResumeAsync` fuera de `_sessionGate`.**
   Se revisó de nuevo: las comprobaciones de generación, la versión de la compuerta y
   la atomicidad transición+evento evitan estados invertidos; sigue como deuda
   aceptada (serializarlos exige revisar el reentrancia de los suscriptores).
7. **Compilación Release de `Lector.App`.** Esta auditoría validó Debug con
   `-warnaserror` en Windows y Android (0 advertencias). La línea base del 2026-12-18
   registra 168 errores XamlC (`XC0022`/`XC0618`) preexistentes en Release,
   ajenos al motor de reproducción y no corregidos aquí.

## 8. Riesgos técnicos residuales

- La confirmación de pausa/reanudación de Windows añade un plazo de 5 s como cota
  máxima en hardware anómalo; con el endpoint virtual las pruebas D-02/D-03/D-04
  pasan.
- La corrección R1 (referencia local del TCS) elimina el `NullReferenceException`
  por construcción, pero la carrera exacta no se puede provocar de forma determinista
  desde una prueba; su comportamiento se cubre con D-03 (Stop concurrente).
- Las pruebas de integración de Windows dependen del endpoint de audio virtual del
  equipo: registran discontinuidades y latencias del entorno, no calidad de audio.
- Un fallo de un callback de cancelación ajeno ahora se absorbe: no se oculta en un
  diagnóstico (el provider debe registrar el suyo), pero tampoco puede tumbar la
  limpieza.
- Los motores de voz pueden ignorar la cancelación en un caso patológico (SAPI
  colgado): `StopAsync` espera al worker sin límite porque un cierre parcial dejaría
  dos sesiones tocando el mismo sintetizador. Es el riesgo preexistente que hay que
  investigar con volcado (punto 2 de pendientes).

## 9. Comparación antes/después

| Aspecto | Antes | Después |
|---|---|---|
| Espera de fin de fragmento (Windows) | Campo `_ended` releído tras `await`s: un Stop concurrente podía dar `NullReferenceException`. | Referencia local del TCS: la parada se ve como parada o cancelación, nunca como NRE. |
| Pausa/reanudación (Windows) | Comprobación inmediata de `PlaybackState`: falsos fallos intermitentes (D-02). | Confirmación por evento con plazo: la pausa se declara cuando el nativo la aplicó. |
| Estado terminal `Stopped` | Podía publicarse dos veces (worker y `StopAsync`). | `TryCompleteStop`: exactamente una vez. |
| Fallo de configuración | Retenía petición y segmentos hasta la siguiente lectura. | Libera sesión, petición, segmentos y token de inmediato. |
| Callback de cancelación que lanza | `AggregateException` abortaba la limpieza. | Se absorbe; la cancelación siempre completa. |
| `Resume` con token cancelado (directo) | Reanudaba en silencio. | Lanza `OperationCanceledException` y conserva `Paused`, como el motor con búfer. |
| Diagnóstico | Solo errores, sin correlación. | Ciclo de vida completo con `[sesión {generación}]`, sin texto del usuario. |

