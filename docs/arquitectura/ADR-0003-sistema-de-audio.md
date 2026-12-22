# ADR-0003: Sistema de audio continuo sin Internet

- **Estado:** Aceptado (implementado y compilado para Android/Windows; prueba en dispositivo pendiente)
- **Fecha:** 2026-11-21
- **Contexto:** FASE 2 y FASE 3 del documento maestro

## Contexto

`ITextToSpeech` de MAUI solo reproduce directamente y no expone búfer de audio,
posición ni pausa fiable. El motor avanzado `SpeechPlaybackEngine` (cola con
pregeneración) estaba desconectado y `MauiSpeechEngine.SynthesizeAsync` lanzaba
`NotSupportedException`. La pausa del motor usado cancelaba el fragmento en curso.

## Decisión

1. **Windows:** `IPlatformAudioSynthesizer` se implementa con
   `Windows.Media.SpeechSynthesis.SpeechSynthesizer.SynthesizeTextToStreamAsync`.
   El audio se devuelve como `System.IO.Stream` sobre el `IRandomAccessStream`
   nativo, sin archivos temporales. `SpeechSynthesizerOptions.AppendedSilence` se
   fija en `SpeechAppendedSilence.Min` (el mínimo que admite WinRT, no cero) para
   reducir el silencio artificial añadido tras cada síntesis.
   `PunctuationSilence` **no se modifica**: es una pausa lingüística exigida por la
   puntuación del texto (corrección de PROMPT 03; ver enmienda al final).
   La salida usa `Windows.Media.Playback.MediaPlayer`, que expone posición real,
   pausa y reanudación.
2. **Android:** `TextToSpeech` no ofrece búfer, por lo que se usa
   `SynthesizeToFile` en la carpeta de caché de la app. El archivo se entrega como
   `TempAudioFileStream` (se borra al liberarse) y se barren los huérfanos al
   arrancar. La cola acotada limita el número de temporales vivos a
   `PrefetchFragments + 1`. La salida usa `MediaPlayer` con ruta de archivo
   (compatible desde API 21). Las voces con `IsNetworkConnectionRequired` no se
   presentan como locales.
3. **Núcleo:** se conecta `SpeechPlaybackEngine`: un productor (síntesis) y un
   consumidor (audio) comunicados por un canal acotado, con drenaje y liberación de
   todos los streams al detener. `StopAsync` es totalmente asíncrono (sin
   `GetAwaiter().GetResult()`).
4. **Pausa:** el motor de streams pausa el reproductor conservando posición; el
   motor directo (fallback) usa pausa *diferida* al límite del fragmento y nunca
   llama a `Stop()` al pausar.
5. **Voces:** una voz solo se marca offline tras sintetizar una muestra corta con
   esa voz concreta; el resultado se cachea por motor+voz.

## Actualización (2026-11-21, segunda revisión)

- Android reutiliza un único `MediaPlayer` (`Stop + Reset + PrepareAsync`) en lugar de
  crear y liberar uno por fragmento. Los listeners se crean una vez. El volumen se lee de
  `IPlatformAudioSynthesizer.Volume` en cada fragmento, porque `TextToSpeech` no puede
  aplicarlo al búfer.
- Windows libera la copia intermedia del stream al cambiar de fragmento.
- Se evaluó `MediaPlayer.SetNextMediaPlayer` (Android) y `MediaPlaybackList` (Windows)
  para eliminar por completo el hueco entre fragmentos. No se implementan sin compilación
  ni prueba en dispositivo: la máquina de estados nativa adicional es un riesgo mayor que
  la latencia residual de `PrepareAsync`. La decisión queda registrada y pendiente de
  validación real, no documentada como implementada.

## Consecuencias

- Positivo: una sola secuencia de reproducción, sin reconstrucción de streams,
  con pregeneración limitada y libera cuando se detiene.
- Positivo: velocidad, tono y volumen aplicados en los adaptadores nativos
  (`SpeakingRate`/`AudioPitch`/`AudioVolume`; `SetSpeechRate`/`SetPitch`).
- Negativo: Android depende de un archivo temporal por fragmento, acotado y
  autolimpiable; no es un búfer en memoria.
- Negativo: los adaptadores nativos no se han compilado ni probado en dispositivo
  porque este entorno no tiene workloads MAUI/Android ni JDK. No se declaran
  terminados.

## Enmienda (PROMPT 03, 2026-11-21)

- Se sustituye la máquina de estados implícita por `PlaybackStateMachine` con
  generación por sesión y estados explícitos (`Initializing`, `Buffering`,
  `Stopping`, `Completed`, `Error`). `Completed` solo se publica si no queda audio
  en la cola.
- Se añade `AdaptivePrefetchController`: el número de fragmentos preparados se
  adapta a `ceil(Ts/Tp)` dentro de 1…8, con el canal acotado como límite duro.
- La cancelación del token del llamador también detiene la salida y la síntesis
  nativas; antes solo cancelaba los `await`.
- Los errores de `MediaPlayer` (Android `OnError`, Windows `MediaFailed`) se
  propagan al motor en lugar de interpretarse como finalización correcta.
- Detalle completo y mediciones: [`../informes/motor-audio-continuo.md`](../informes/motor-audio-continuo.md).

## Enmienda (2026-12-14): coordinación entre reproducción y catálogo de voces

- `SpeechPlaybackEngine` y `DirectSpeechPlaybackEngine` reservan el sintetizador
  durante toda la sesión de lectura mediante `ISpeechEngineCoordinator`. La
  reserva se libera al completar, detener o fallar la sesión; un identificador de
  generación impide que una sesión antigua libere la reserva de una nueva.
- La coordinación es por motor (`SemaphoreSlim` por identificador), no global:
  dos sintetizadores distintos siguen trabajando en paralelo. No se usa `lock`
  alrededor de esperas asíncronas.
- Enumerar y verificar voces espera de forma asíncrona y cancelable a que termine
  la lectura. Dos comprobaciones simultáneas de la misma voz se serializan y
  reutilizan la caché, sin duplicar la síntesis.
- Cambiar de voz o aplicar un perfil durante una lectura se rechaza con
  `SpeechEngineBusyException`; la interfaz muestra «Detén la lectura para cambiar
  la voz» o «Detén la lectura para aplicar un perfil». La lectura no se detiene
  automáticamente. La voz solo se persiste después de aplicarse correctamente en
  el motor, y la selección visual se revierte si la operación no llegó a aplicarse.
- Esta política no altera la reproducción en curso ni requiere detenerla para
  verificar el catálogo; las esperas se resuelven al liberar la reserva.

## Enmienda (2026-12-15): identidad de sesión con dueño único y generación observable

- Cada sesión de reproducción es un objeto (`PlaybackSessionHandle`, interno a
  Core): posee su generación, su `CancellationTokenSource` enlazado y la reserva
  de `ISpeechEngineCoordinator` tomada al arrancar. Cancelar/liberar es
  exactamente una vez (intercambio atómico, tolerante a `ObjectDisposedException`),
  así que el cierre tardío de una sesión vieja no puede tocar el CTS, la reserva
  ni el worker de la nueva. Sustituye a los campos sueltos duplicados en ambos
  motores. La propiedad de los recursos inyectados no cambia (composition root).
- `PlaybackStatus` lleva ahora `SessionGeneration` (aditivo, 0 sin sesión):
  emitido por `SpeechPlaybackEngine` y `DirectSpeechPlaybackEngine`, permite a
  UI/CLI descartar por identidad los estados de generaciones superadas en vez de
  solo por heurística temporal.
- El pipeline productor/consumidor no abandona tareas: la cancelación cruzada se
  resuelve con `Task.WhenAny` sobre el handle y ambas mitades se observan con
  `Task.WhenAll`; el búfer de audio permanece acotado por el prefetch
  (backpressure verificada). La lista de segmentos sigue siendo O(n) sobre el
  texto ya en memoria: segmentación en streaming queda como deuda anotada.
- Reintentos (`RetryPolicy` compartida): cancelación del llamador terminal y
  silenciosa —también durante el backoff, devolviendo sin resultado—; cancelación
  ajena terminal pero reportada; fallos permanentes (`ArgumentException`,
  `NotSupportedException`) sin reintentar. Siempre acotados por `maxRetries`.
- Adaptadores de plataforma (`Lector.App/Speech`, `SapiSpeechEngine` en CLI)
  comparten primitivas de liberación segura, copia de streams y rotación del
  token de parada dentro de cada ensamblado; no se expone API pública nueva en
  Core para ello. El contrato `ISpeechEngine` fija por XML-doc que la síntesis
  debe honrar el token sobre el nativo y que `Stop()` es repetible. Detalle y
  verificación en `docs/informes/refactor-motor-audio.md`.

## Enmienda (2026-12-16): auditoría PROMPT 09 (bordes de validación, estado y limpieza)

- **Validación temprana en el motor directo:** `DirectSpeechPlaybackEngine` valida
  la petición antes de crear la sesión o reservar el sintetizador; un parámetro
  inválido falla desde `PlayAsync` sin publicar `Preparing`/`Playing` ni dejar una
  reserva huérfana. El texto vacío sigue terminando en `Idle`.
- **Estado SAPI atómico:** el motor SAPI de la CLI inicializa volumen y tono en el
  neutro `1.0`, ignora valores no finitos y aplica voz/velocidad/volumen/tono en
  una sola sección bajo la misma compuerta que usa la enumeración de voces.
- **Errores de limpieza observables:** los fallos al liberar streams descartados en
  `SpeechPlaybackEngine.DrainAsync` se reportan como `SpeechError` recuperable; la
  limpieza del proceso CLI se ejecuta paso a paso, reporta cada error y nunca
  propaga uno secundario que oculte el error original.
- **Parada de adaptadores nativos:** Android y Windows usan un testigo de versión
  (`_stopVersion`) que cubre la ventana entre la compuerta y la instalación de las
  tareas de finalización; `AndroidAudioOutput` rastrea y cierra su
  `StreamMediaDataSource` en `finally`/error/liberación. La propiedad de los
  recursos no cambia (el llamador conserva su stream; el adaptador libera solo lo
  que crea). La validación acústica en dispositivo sigue pendiente y no se declara
  reproducción sin huecos.
- **Referencias de sesión:** al detener o finalizar una lectura, ambos motores sueltan
  `_activeRequest`, `_activeSegments` y el token del llamador para no retener el
  documento hasta la siguiente reproducción; los saltos capturan lo necesario antes
  de detener.
- **Estado de sintetizadores de plataforma:** Windows, Android y el respaldo MAUI
  ignoran valores no finitos y sanean la restauración de estado (no finito → `1.0`);
  Windows y Android revalidan motor liberado y cancelación dentro de la compuerta.
  Detalle en `docs/informes/auditoria-motor-audio-2026-12-16.md`.

## Enmienda (2026-12-18): auditoría integral del motor de reproducción

- **Confirmación de pausa/reanudación en la salida Windows:** `MediaPlayer` aplica
  ambos cambios de forma asíncrona; el adaptador espera el evento
  `PlaybackSession.PlaybackStateChanged` (con plazo de 5 s) en vez de leer el estado
  inmediatamente. `_pausedByUs` solo se marca con pausa confirmada y fragmento aún
  pendiente. La espera de fin de fragmento usa una referencia local del TCS: una
  parada concurrente no puede convertir la detención en `NullReferenceException`.
- **Cierre terminal único:** `PlaybackStateMachine.TryCompleteStop` solo acepta el
  paso real `Stopping → Stopped`; el worker y `StopAsync` no duplican la notificación
  del estado terminal.
- **Cancelación de sesión como limpieza:** `PlaybackSessionHandle.Cancel` absorbe
  `ObjectDisposedException` y `AggregateException` de callbacks ajenos; la
  cancelación siempre se completa.
- **Contrato homogéneo de Pause/Resume:** el motor directo respeta el token del
  llamador (cancelado → `OperationCanceledException`, estado conservado en `Paused`),
  como el motor con búfer.
- **Observabilidad correlada:** ambos motores registran el ciclo de vida con
  `[sesión {generación}]` en el `IDiagnosticsSink`, con gravedad por tipo de evento y
  sin registrar nunca el texto del usuario.
- **Ventana conocida pausa/inicio:** si la pausa aterriza cuando el consumidor ya
  pasó la compuerta y la salida aún prepara el fragmento, ese fragmento puede sonar
  entero con el estado ya en `Paused`. Se documenta como riesgo residual; no se
  oculta con esperas artificiales y cerrarla exige un protocolo motor-salida que no
  puede validarse acústicamente en este equipo.
  Detalle en `docs/informes/auditoria-motor-reproduccion-2026-12-18.md`.

## Enmienda (2026-12-21): cierre de R-01 y R-02

- **R-01 (ventana pausa/inicio de fragmento): cerrada.** `PlaybackStateMachine.TryMarkPlaying`
  hace atómica la transición y no invierte una pausa pedida durante la preparación; el
  consumidor la usa antes de publicar `Playing` y las salidas nativas de Windows/Android
  registran la petición de pausa y la aplican justo después de arrancar el reproductor.
- **R-02 (espera del worker al detener): acotada** con `WorkerStopTimeout` (15 s por
  defecto). Si expira porque un proveedor ignora la cancelación, el worker queda en
  cuarentena y las lecturas nuevas se rechazan hasta que termine, sin dos dueños del
  sintetizador; `DisposeAsync` conserva la espera sin plazo porque el composition root
  libera el motor justo después.
- **Setters de SAPI:** `SapiSpeechEngine.SetRate/SetVolume` ya no escriben en el
  sintetizador fuera de la compuerta; guardan el valor deseado y se aplica bajo la
  compuerta al inicio de cada síntesis o lectura (mismo patrón que
  `WindowsSpeechSynthesizer` de la app).
- Detalle y evidencia: `docs/informes/cierre-riesgos-2026-12-21.md` y
  [`../estado-de-etapas.md`](../estado-de-etapas.md).
