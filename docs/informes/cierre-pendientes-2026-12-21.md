# Cierre de pendientes internos del informe 2026-12-20 (2026-12-21)

**Contexto:** el informe [`auditoria-correccion-2026-12-20.md`](auditoria-correccion-2026-12-20.md)
dejó cinco pendientes internos sin dependencia de hardware (I-05, I-06, I-09, M-03 y B-08).
Esta sesión los revisa contra el árbol vigente: cuatro quedan cerrados con pruebas y
M-03 se resuelve como decisión documentada.

**Registro cronológico:** [`../estado-de-etapas.md`](../estado-de-etapas.md). El resumen de
seguridad vigente, en [`../../SECURITY_AUDIT.md`](../../SECURITY_AUDIT.md).

## I-09 — cola de preferencias ilimitada y cierre con 5 s frente a `busy_timeout` de 30 s (corregido)

- `PreferencesStoreAdapter` usa un canal **acotado** (`DefaultQueueCapacity` = 64): si el
  almacén está bloqueado, el productor espera hueco con `WriteAsync` en lugar de acumular
  escrituras sin tope. Al liberarse, las escrituras se aplican en orden FIFO como antes.
- `IPreferencesStore.FlushTimeout` (miembro por defecto, 35 s) declara el plazo de un volcado
  síncrono; el adaptador lo calcula como `LocalStore.BusyTimeoutMilliseconds` (30 s) + 5 s.
  Lo usan `App.FlushPendingWrites` (suspensión/cierre) y `PreferencesStoreAdapter.Dispose`.
  Antes ambos usaban 5 s fijos: si otra conexión retenía el bloqueo hasta el límite de
  SQLite, la última preferencia se perdía.
- **Evidencia:** `PreferencesStoreAdapter_FlushTimeoutCoversBusyTimeout` y
  `PreferencesStoreAdapter_BoundsQueuedWrites` (con el bloqueo de escritura retenido por
  otra conexión, la cola no supera su capacidad y el productor espera).

## I-06 — parser de contenido PDF sin máquina de estados (corregido)

- `ScanContent` salta los comentarios `%` hasta el final de la línea y los datos binarios de
  las imágenes en línea (`BI … ID … EI`, con `EI` delimitado por espacios en blanco).
- `ParseContent` es ahora una **máquina de estados de operandos**: cada operador consume los
  suyos y solo se narra el texto mostrado por `Tj`, `TJ`, `'` y `"`. Antes cualquier cadena
  suelta (un comentario, bytes de una imagen o el operando de otro operador) se narraba como
  si fuera texto.
- **Evidencia:** `DocumentImporter_PdfOnlyNarratesTextShownByTextOperators` (comentario,
  imagen en línea, cadena operando de `m` y array `TJ` en el mismo documento).

## I-05 — PDF: mapa de fuentes global por nombre de recurso (corregido)

- `FontMaps.ByContentObject` asocia cada flujo de `/Contents` a los recursos `/Font` de su
  página. `/Resources` se hereda por `/Parent` (tope de 32 niveles para cortar ciclos) y puede
  estar en línea o ser una referencia.
- Un nombre de fuente presente en la página pero sin CMap se registra como `null`: esa
  página no cae al mapa global de otra. Sin árbol de páginas se conserva el mapa global
  (PDF mínimos como los de las pruebas existentes).
- **Evidencia:** `DocumentImporter_PdfUsesEachPageFontResources` (dos páginas reutilizan
  `/F1` para una fuente estándar y una Type0). Se comprobó que la prueba **falla sin la
  corrección** y pasa con ella.

## B-08 — `SymbolProcessor`: asignaciones dobles por token (resuelto)

`Transform` resuelve la definición del catálogo **una sola vez** por token y la reutiliza en
todas las ramas (antes se consultaba hasta tres veces el mismo carácter); el tipo del token
también se asigna una sola vez. Sin cambio de comportamiento: lo fijan las pruebas
existentes del procesador de símbolos.

## M-03 — estadísticas del editor: debounce real (no adoptado)

La memoización ya está hecha: `MainViewModel.EnsureStats` cachea el cálculo por versión del
texto y del documento importado. Un debounce real exige una abstracción de temporizador en
`Lector.Presentation`; no se añade porque no hay un problema medible que lo justifique
(las estadísticas ya no se recalculan por getter). Queda como decisión documentada.

## Revisión profunda de Lector.Cli y code-behind de Lector.App (2026-12-21)

El informe del 2026-12-20 dejó incompleta la revisión profunda de la CLI y del code-behind
de la app. Se completó en solo lectura por ámbitos (subagentes) y cada hallazgo se verificó
contra el código antes de corregirlo.

### Corregidos

| Ámbito | Defecto | Corrección |
|---|---|---|
| CLI · `CliPlaybackCoordinator` | Una parada pedida antes de que la lectura en segundo plano llegara al motor se perdía: `detener`/`salir` esperaban a que acabara el documento entero (hasta el timeout de 30 min). | Cada ejecución tiene su `CancellationTokenSource` y `StopAsync` lo cancela antes de pedir la parada del audio. Prueba: `StopAsync_CancelsOperationThatHasNotReachedTheEngine`. |
| CLI · `CliApplication` | `leer --velocidad 9 hola` avisaba del valor descartado pero salía con código 0; sin comando, la misma línea salía con 1. | El código de salida incluye los errores de opción. Prueba: `Dispatch_InvalidOptionWithCommand_Fails`. |
| CLI · `CliCommandLine.Next` | `--voz -h` consumía `-h` como nombre de voz (la lista de opciones conocidas estaba desincronizada del registro). | Un token que empieza por `-` nunca es valor. Prueba: `ParseOptions_DoesNotConsumeADashTokenAsValue`. |
| App · copias del selector | El barrido diario de `lector-imports` borraba las copias que el historial guarda como origen y reabre. | El barrido conserva las rutas referenciadas por el historial (quedan libres al rotar sus entradas). |
| App · cierre/suspensión | Espera de hasta 2×35 s en el hilo de UI; al suspender no debe bloquearse la interfaz y el resultado de `Wait` se ignoraba. | Suspensión: 5 s acotados y el resto continúa en segundo plano (tarea observada); cierre: `FlushTimeout` completo con aviso por `Trace` si no termina. |
| App · Shell y páginas | Shell y páginas singleton se reutilizaban al recrear la Activity (Android) o abrir otra ventana: visuales atados al handler anterior. | Shell y páginas por ventana (transient); ViewModel y servicios siguen siendo compartidos. |
| App · `MainActivity` | Faltaba `LaunchMode.SingleTop` (la plantilla MAUI lo trae): una segunda Activity no se puede asociar a la ventana existente. | Añadido. |
| App · `IsUnderDirectory` | Solo capturaba `ArgumentException`; `PathTooLongException`, `NotSupportedException` o `SecurityException` abortaban la importación. | Captura ampliada devolviendo `false` (se usa la ruta original). |
| App · `HistoryDateConverter` | Cerca de los extremos, `ToLocalTime()` puede salir del rango y lanzar durante el binding. | Se devuelve vacío ante el valor inválido, como promete su comentario. |

### Revisados y no adoptados

- **CLI · timeout fijo de 30 min por lectura** (R-08 ya aceptado en la auditoría del 2026-12-19):
  en pausa o en documentos largos la sesión se corta y el código de salida sigue siendo 0.
  Cambiarlo (timeout de inactividad, código no exitoso) es una decisión de producto.
- **CLI · `SapiSpeechEngine.SetRate/SetVolume` sin la compuerta**: carrera latente. Un setter
  síncrono no puede tomar la compuerta sin bloquear el llamador; hoy la CLI solo los usa con
  el motor libre.
- **CLI · carrera de `SpeakCompleted` tras cancelar entre la comprobación y `SpeakAsync`**:
  ventana de microsegundos; esperar el evento podría colgar si SAPI no lo emite.
- **CLI · intercalado del prompt con la salida de la lectura en segundo plano**: cosmético;
  exige canalizar toda la salida por un único punto.
- **App · `SecureStorageKeyProvider` con `Task.Run(...).GetResult()`**: es el contrato
  síncrono del puerto `IStorageKeyProvider`; la clave se guarda antes de crear la base y
  `Task.Run` evita el interbloqueo con el contexto de UI.

## Verificación (2026-12-21, en esta máquina)

| Comprobación | Resultado |
|---|---|
| `Lector.Core.Tests` | ✅ 761/761 |
| `Lector.Infrastructure.Tests` | ✅ **206/206** (antes 202; 4 nuevas) |
| `Lector.Cli.Tests` | ✅ **99/99** (antes 96; 3 nuevas) |
| `Lector.App.Tests` | ✅ 148/148 |
| `Lector.Integration.Core` (clase A) | ✅ 21/21 |
| Total | ✅ **1235/1235** (antes 1228; ninguna prueba eliminada) |
| `Lector.App` Windows y Android Debug `-warnaserror` | ✅ 0 errores, 0 advertencias |
| `scripts/comprobar-capas.ps1` | ✅ EXIT=0 |

## Pendiente (no cubierto)

- **R-10:** validación en Android real: sin dispositivo autorizado ni emulador.
- Evaluación perceptual (inteligibilidad, naturalidad, silencios audibles): requiere
  escucha humana.
