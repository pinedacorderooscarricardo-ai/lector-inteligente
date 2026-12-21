# Cierre de riesgos residuales R-01, R-02 y R-05 (2026-12-21)

**Contexto:** la auditoría integral de seguridad y robustez del 2026-12-19 dejó
documentados cinco riesgos residuales. Este informe cubre los tres que podían
corregirse sin hardware ni decisiones de producto; R-06 (cifrado en reposo) y R-10
(validación en Android real) siguen abiertos.

**Commits:**
- `43c0596` — R-01 y mantenimiento (CI fijado por SHA, limpieza del repositorio).
- `0ea17c6` — R-02, R-05 y actualización de esta documentación.

El registro cronológico por secciones está en
[`../estado-de-etapas.md`](../estado-de-etapas.md); el resumen de seguridad, en
[`../../SECURITY_AUDIT.md`](../../SECURITY_AUDIT.md).

## R-01 — ventana de pausa al inicio de fragmento (corregido)

Una pausa pedida mientras el fragmento se preparaba podía no encontrar audio
sonando: el fragmento se reproducía entero con el estado ya en `Paused`. Tres piezas
lo cierran:

- `PlaybackStateMachine.TryMarkPlaying`: transición atómica a `Playing` que no
  invierte una pausa pedida antes.
- El consumidor usa esa transición antes de publicar `Playing`.
- `WindowsAudioOutput` y `AndroidAudioOutput` registran la petición de pausa y la
  aplican justo después de arrancar el reproductor.

**Evidencia:** nueva prueba en `PlaybackStateMachineTests` (Core 760/760) y nueva
prueba D-05 de pausa diferida en `Lector.Integration.Windows` (31/31, adaptadores
SAPI/MediaPlayer reales, clases B/D).

## R-02 — espera sin cota del worker al detener (corregido)

`SpeechPlaybackEngine` esperaba al worker de la sesión detenida sin plazo: un
proveedor que ignora la cancelación colgaba la detención.

- La espera está acotada por `WorkerStopTimeout` (15 s por defecto; propiedad
  interna para que las pruebas la acorten).
- Si el plazo expira, el worker queda en cuarentena (`_abandonedWorker`) y las
  lecturas nuevas se rechazan con `InvalidOperationException` («La lectura anterior
  aún se está cerrando; espera a que termine e inténtalo de nuevo.»): nunca hay dos
  dueños del sintetizador. Se reporta un `SpeechError` recuperable y una continuación
  observa el final (incluida una excepción) para retirar la cuarentena.
- `DisposeAsync` conserva la espera sin plazo en ese caso: la raíz de composición
  libera la salida y el sintetizador justo después de liberar el motor.

**Evidencia:** `tests/Lector.Core.Tests/PlaybackWorkerStopTests.cs` con un proveedor
que ignora el token a propósito: la detención tarda menos de 5 s, se rechaza la
lectura nueva mientras el worker sigue vivo y se acepta cuando termina de verdad.
`PauseGateTests` pasó de una guarda de 2 s (falló una vez bajo carga) a la del kit
(`SkipTestKit.Timeout`, 10 s). Core 761/761.

## R-05 — copias de seguridad con historial borrado (corregido)

Las copias `.bak-*` de SQLite conservaban el historial que el usuario acababa de
borrar.

- `LocalStore.DeleteReadingHistory` y `ClearReadingHistory` eliminan las copias tras
  el borrado (`DeleteBackups`).
- Las copias se regeneran en la próxima apertura; un fallo al borrar una copia se
  registra como advertencia de diagnóstico sin deshacer el borrado pedido.

**Evidencia:** nueva prueba
`PersistenceIntegrityTests.DeletingHistoryAlsoDeletesBackupsThatCouldRetainIt`
(abre el almacén dos veces para que exista copia, borra una entrada y comprueba que
no quedan copias; repite con el borrado total). Infrastructure 196/196.

## Verificación (2026-12-21)

| Comprobación | Resultado |
|---|---|
| Suites rápidas Core / Infrastructure / CLI / App / Integración Core | ✅ **761 + 196 + 96 + 146 + 21 = 1220/1220** (ejecutadas en esta máquina) |
| Integración Windows (SAPI y MediaPlayer reales, clases B/D) | ✅ 31/31 (registrado en `estado-de-etapas.md`; requiere endpoint de audio) |
| `Lector.App` Android `-warnaserror` | ✅ 0 advertencias, 0 errores (registrado en `estado-de-etapas.md`) |
| `Lector.App` Windows Release `-warnaserror` | ✅ 0 advertencias, 0 errores (2026-12-20, XamlC incluido) |

## Documentación actualizada en la misma sesión

- `README.md`: cifras de las suites y total a 1220 (antes 1217).
- `SECURITY_AUDIT.md`: sección de cierre de R-01/R-02/R-05 (las secciones fechadas
  anteriores se conservan intactas).
- `docs/estado-de-etapas.md`: secciones de R-01, R-02 y R-05 e índice de secciones.
- `docs/README.md` y `docs/arquitectura/pruebas.md`: fechas de revisión.

## Pendiente (no cubierto)

- **R-06:** cifrado de la base en reposo: decisión de producto.
- **R-10:** validación en Android real: sin dispositivo autorizado ni emulador.
- Evaluación perceptual (inteligibilidad, naturalidad, silencios audibles): requiere
  escucha humana.
