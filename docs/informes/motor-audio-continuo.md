# Motor de reproducción continua — rediseño interno y optimización (PROMPT 03)

**Fecha:** 2026-11-21
**Alcance:** motor de reproducción, cola, pregeneración, salidas nativas, estados,
temporales, mediciones y pruebas. No se reconstruyó el proyecto ni se eliminaron
funcionalidades.

---

## 1. Arquitectura anterior

El motor ya disponía de una estructura productor/consumidor correcta en lo esencial
(`SpeechPlaybackEngine` con `System.Threading.Channels` acotado). El flujo era:

```
Texto -> segmentador -> productor (SynthesizeAsync) -> canal acotado
       -> consumidor (IAudioOutput.PlayAsync) -> MediaPlayer nativo
```

Puntos fuertes conservados:

- Un único productor y un único consumidor: nunca compiten dos lecturas por el dispositivo.
- Canal acotado a `PrefetchFragments + 1`: límite duro de streams/archivos temporales vivos.
- Reintentos de síntesis, cancelación por `CancellationToken` y drenaje de streams no reproducidos.
- `AndroidAudioOutput` reutilizaba un `MediaPlayer` (`Stop + Reset`) en lugar de recrearlo.
- `WindowsAudioOutput` liberaba la copia `MemoryStream` al cambiar de fragmento.
- `Lector.Core` no contiene referencias a Android ni Windows; la inyección de dependencias
  de `MauiProgram` no se modificó.

### Diagnóstico inicial (auditoría previa, FASE 2)

La auditoría anterior había identificado y corregido las causas obvias de interrupción
en el extremo nativo: reconstrucción del `MediaPlayer` en Android, fuga de la copia del
búfer en Windows, listeners Java acumulados, diccionarios no concurrentes, init fallido
permanente y volumen no propagado. Esas correcciones se mantienen.

---

## 2. Problemas detectados en esta fase

| ID | Problema | Gravedad | Estado |
|---|---|---|---|
| P-01 | `PlayAsync` no estaba serializado: dos llamadas concurrentes podían crear dos generadores y dos trabajadores solapados. | Alta | Corregido |
| P-02 | No existía separación entre finalización natural y detención: ambos usaban `Stopped`. Imposible saber si quedaba audio pendiente. | Alta | Corregido |
| P-03 | La cancelación del token del llamador no detenía la salida nativa: solo cancelaba el `await`; el reproductor podía quedar en `Started`/`Prepared`. | Alta | Corregido |
| P-04 | No se llamaba a `ISpeechEngine.Stop()` al detener el motor con búfer (solo lo hacía el motor directo). Android/Windows podían seguir sintetizando. | Alta | Corregido |
| P-05 | No había noción de generación: un evento tardío del worker anterior podía publicar progreso/estado de una lectura ya descartada. | Media | Corregido |
| P-06 | El buffer era fijo: no se adaptaba a la relación entre velocidad de síntesis y duración de reproducción. | Media | Corregido |
| P-07 | No había métricas de latencia, intervalo entre fragmentos ni pico de cola: no se podía medir nada sin instrumentación ad hoc. | Media | Corregido |
| P-08 | `AndroidAudioOutput` trataba un error del `MediaPlayer` como finalización correcta (`Complete()`), ocultando fallos de reproducción. | Alta | Corregido |
| P-09 | `StopAsync` de las salidas nativas esperaba el semáforo antes de despertar un `PlayAsync` que sostenía ese semáforo: bloqueo mutuo latente si se detenía sin cancelar primero. | Alta | Corregido |
| P-10 | `WindowsSpeechSynthesizer` ponía `PunctuationSilence = 0`: eliminaba pausas lingüísticas reales, no huecos de implementación. | Media | Corregido |
| P-11 | Unity de formatos: no se inspeccionaban cabeceras WAV, por lo que no se podía detectar un cambio de frecuencia/canales entre fragmentos. | Media | Parcial (detección) |
| P-12 | `WindowsAudioOutput` no liberaba el `MediaSource` anterior al cambiar de fragmento. | Media | Corregido |
| P-13 | `TempAudioFileStream` no exponía el número de temporales vivos ni los bytes acumulados. | Baja | Corregido |
| P-14 | Un fragmento podía retirarse de la cola y cancelarse antes de entrar en su bloqueo `finally`, quedando su stream sin liberar (detectado por prueba de estrés). | Alta | Corregido |
| P-15 | La cancelación por token del llamador intentaba `Playing -> Stopped` sin pasar por `Stopping`; la máquina rechazaba la transición y el motor nunca publicaba el estado final. | Alta | Corregido |
| P-16 | Pausa diferida sobre el último fragmento: el estado quedaba en `Paused` porque `Paused -> Completed` no es válida. | Media | Corregido |

---

## 3. Causas raíz

1. **La cola garantizaba disponibilidad, no continuidad observable.** Existía pregeneración,
   pero el estado no distinguía "estoy llenando la cola" de "estoy sonando", por lo que
   cualquier espera de síntesis era invisible y cualquier fallback parecía un bloqueo.
2. **La cancelación se modeló solo como cancelación de tareas**, no como cancelación de
   recursos nativos. En Android/Windows la operación nativa tiene su propio ciclo de vida.
3. **El estado era una variable compartida sin generación**, así que no había forma de
   impedir que un fragmento antiguo publicara progreso sobre una lectura nueva.
4. **El buffering estaba acoplado a la capacidad del canal**, sin señal de cuándo
   conviene sintetizar más ni cuándo dejar de hacerlo.
5. **Los adaptadores nativos no notificaban errores al motor**: un `OnError` de Android
   se convertía en "fragmento terminado" y un `MediaFailed` de Windows no tenía handler.
6. **La propiedad de cada stream no estaba delimitada desde el momento exacto del
   `TryRead`**: la cancelación entre la lectura y el `try/finally` dejaba un stream
   huérfano. El poseedor debe establecerse antes de cualquier punto de cancelación.

---

## 4. Arquitectura corregida

Separación de responsabilidades (sin cambiar la arquitectura general):

| Responsabilidad | Componente |
|---|---|
| A. Procesamiento lingüístico | `TextProcessor` / `CodeReadingEngine` (sin cambios) |
| B. Segmentación | `LinguisticSegmenter` (sin cambios: nunca parte palabras) |
| C. Síntesis | `ISpeechEngine` / adaptadores nativos |
| D. Preparación del audio | `ProduceAsync` + `AudioProbe` / `WavFormatInspector` |
| E. Cola de reproducción | `Channel<PreparedFragment>` acotado + `AdaptivePrefetchController` |
| F. Salida de audio | `IAudioOutput` → `AndroidAudioOutput` / `WindowsAudioOutput` |
| G. Control de estados | `PlaybackStateMachine` con generación |

Archivos nuevos en `Lector.Core`:

- `Speech/PlaybackStateMachine.cs`
- `Speech/AdaptivePrefetchController.cs`
- `Audio/WavFormatInspector.cs`

Archivos nuevos en `Lector.Shared`:

- `Models/PlaybackMetrics.cs`

Cambios de contrato (adiciones, sin eliminaciones):

- `PlaybackState`: nuevos valores `Initializing`, `Buffering`, `Stopping`, `Completed`,
  `Error`. Los valores existentes conservan su numeración.
- `IPlaybackMetricsProvider` (nueva interfaz opcional): no se añade a
  `ISpeechPlaybackEngine` para no romper implementaciones existentes.

---

## 5. Estrategia de buffering

**Límite duro:** `Channel.CreateBounded(PrefetchFragments + 1)` con `FullMode.Wait`.
El número de streams/archivos temporales vivos está acotado por esa capacidad.

**Límite adaptativo:** `AdaptivePrefetchController` mantiene un objetivo `target` entre
1 y 8. El productor, antes de sintetizar, espera (de forma asíncrona, sin `Task.Delay`)
a que la cola baje de `target`; el consumidor le avisa al retirar cada fragmento.

Regla: con síntesis de `Ts` y reproducción de `Tp`, hacen falta al menos
`ceil(Ts / Tp)` fragmentos preparados para que el consumidor no espere. Se añade uno
de margen cuando `Ts > Tp`. La razón se suaviza con media exponencial (`alpha = 0.25`)
para no oscilar por un fragmento atípico.

**No se generan todos los fragmentos de un documento extenso**: el productor avanza
solo a medida que el consumidor libera plazas. La prueba
`Playback_LongDocumentIsProcessedProgressivelyWithBoundedMemory` verifica 800 palabras
con pico de cola ≤ 3.

**Política de temporales:** `TempAudioFileStream` usa `FileOptions.DeleteOnClose`,
elimina el archivo también en `Dispose`, expone `ActiveCount`/`ActiveBytes` y el
sintetizador de Android ejecuta `CleanupStale` al iniciar (1 hora de antigüedad).

---

## 6. Sistema de estados

```
Idle -> Initializing -> Preparing -> Buffering <-> Playing -> Completed
                                         |          |
                                         +-> Paused --+
                                         +-> Stopping -> Stopped
                                         +-> Error / Failed
Stopped | Completed | Error | Failed -> Initializing (nueva lectura)
```

Reglas aplicadas:

- `TryBegin` solo desde Idle/terminal e incrementa la generación: dos lecturas
  incompatibles no pueden coexistir.
- Toda transición lleva la generación; un evento tardío se descarta.
- `Completed` solo si `played == totalFragments` **y** la cola está vacía. Si falta
  audio o hubo error de salida, el estado es `Error`.
- `Stopping` es observable mientras se cancelan síntesis y salida.
- `Stopped` significa detención explícita; `Completed`, finalización natural.
- `DirectSpeechPlaybackEngine` (fallback) también publica `Completed` al terminar.

---

## 7. Cambios Android

- `OnError` ahora **falla** la tarea de reproducción en vez de señalar "completado":
  el motor emite `SpeechError` y pasa a `Error`.
- `StopAsync` despierta la espera activa **antes** de tomar el semáforo: elimina el
  bloqueo mutuo con un `PlayAsync` que sostiene el gate.
- `PlayAsync` mantiene un único `MediaPlayer` reutilizado, reasigna listeners tras
  `Reset` y conserva la comprobación de cancelación durante `PrepareAsync`.
- Instrumentación: `LastPrepareDuration`, `LastStartLatency`, `PlaybackErrors`.
- Se mantiene la ruta por archivo temporal (API 21+). `MediaDataSource` sigue
  requiriendo API 23; el sintetizador usa siempre `TempAudioFileStream`, por lo que
  la ruta soportada en el mínimo de la app no cambia.

**No implementado:** `MediaPlayer.SetNextMediaPlayer` (handoff sin hueco entre dos
reproductores). Requiere una máquina de estados nativa adicional que no se puede
compilar ni validar sin carga Android/JDK y dispositivo; hacerlo a ciegas sacrificaría
estabilidad. Queda preparado como trabajo de validación (sección 11).

---

## 8. Cambios Windows

- Handler de `MediaFailed`: antes un fallo del reproductor dejaba la tarea colgada.
- `StopAsync` despierta la espera antes de tomar el semáforo (mismo motivo que Android).
- El `MediaSource` anterior se libera al cambiar de fragmento.
- Instrumentación: `LastPrepareDuration`, `LastStartLatency`, `PlaybackErrors`.
- `PunctuationSilence` ya no se anula: se conservan las pausas de puntuación.
  `AppendedSilence` sigue en cero porque ese silencio sí es artificial y por fragmento.
- Se mantiene `MediaPlayer` persistente y `PlaybackSession` para posición/pausa.

**No implementado:** `MediaPlaybackList` con preloaded sources para transición sin
hueco. Misma justificación que Android: sin dispositivo no se puede medir y validar.

---

## 9. Mediciones

### 9.1 Instrumentación implementada (evidencia real en simulación)

`PlaybackMetrics` (expuesto por `IPlaybackMetricsProvider.CurrentMetrics`) registra:

- latencia hasta el primer fragmento (`TimeToFirstFragment`);
- tiempo total de síntesis y de reproducción;
- intervalo entre fragmentos (`MaxInterFragmentGap` y `AverageInterFragmentGap`, medidos con reloj real);
- tiempo de respuesta a detención (`StopResponseTime`);
- pico de fragmentos en cola y de streams activos;
- contadores de sintetizados, reproducidos, omitidos y cambios de formato;
- objetivo adaptativo vigente.

Además, los adaptadores nativos exponen latencia de preparación y de inicio.

### 9.2 Resultados obtenidos

| Métrica | Valor | Condiciones |
|---|---|---|
| Pruebas automatizadas `Lector.Core.Tests` | **149/149** | `net10.0`, sintetizador y salida simulados |
| Latencia de stop (prueba `Playback_StopCancelsSynthesisAndReleasesEveryPrefetchedStream`) | < 500 ms (umbral asertado) | fragmento simulado de 120 ms, 4+ pregenerados |
| Pico de cola en documento de 800 palabras | ≤ 3 (asertado) | `PrefetchFragments = 2`, capacidad 3 |
| Streams liberados | 100 % (asertado) | `DisposedStreams == SynthesisCount` |

### 9.2.1 Objetivos medibles (línea base → objetivo)

| Métrica | Línea base (FASE 2) | Objetivo de esta fase | Estado |
|---|---|---|---|
| Latencia de stop (simulación) | No medida | < 500 ms | ✅ asertado |
| Pico de fragmentos preparados | No medido (cola fija) | ≤ `PrefetchFragments + 1` | ✅ asertado |
| Fragmentos sintetizados = reproducidos | Verificado cualitativamente | Igualdad exacta | ✅ asertado |
| Streams liberados | Verificado cualitativamente | 100 % | ✅ asertado |
| Silencio entre fragmentos en dispositivo | No medido | Definir tras primera captura; objetivo < 50 ms fuera de pausas lingüísticas | ⚠️ pendiente |
| Latencia `PrepareAsync` / arranque | No medida | Reducir respecto a la línea base medida en dispositivo | ⚠️ pendiente |
| Memoria en lectura de 2000 palabras | No medida | Sin crecimiento lineal; pico de cola acotado | ⚠️ pendiente en dispositivo |

**No se han medido silencios acústicos reales, ni latencia de `PrepareAsync`, ni
consumo de memoria en dispositivo.** En este entorno no hay cargas MAUI/Android ni
dispositivo; por tanto **no se declara la reproducción como "gapless"**. Los números
anteriores son de lógica de motor con reproductores simulados, no de audio real.

### 9.3 Procedimiento de medición en dispositivo (preparado, pendiente de ejecutar)

1. Compilar con cargas `maui`/`android` y SDK de Windows disponibles.
2. Reproducir un texto de ~2000 palabras con `PrefetchFragments = 2`; capturar la salida
   con un grabador de pantalla/loopback.
3. Analizar la forma de onda: detectar silencios > 50 ms entre fragmentos y comparar
   con las pausas esperadas por puntuación.
4. Registrar `TimeToFirstFragment`, `MaxInterFragmentGap`, `StopResponseTime`,
   `LastPrepareDuration` y `LastStartLatency` de cada plataforma.
5. Repetir con código fuente, cambio de voz y modo offline; comparar ambas plataformas.
6. Anotar resultados reales en este documento antes de dar por cerrada la fase.

---

## 10. Pruebas

Añadidas en `tests/Lector.Core.Tests/ContinuousPlaybackTests.cs` (18 pruebas):

- orden y integridad con estado `Completed`;
- emisión de `Initializing`/`Buffering`/`Playing`;
- pausa/reanudación sin repetición ni pérdida (salida simulada que bloquea de verdad
  mientras está en pausa);
- detención: cancelación de síntesis nativa, respuesta rápida y liberación de todos
  los streams pregenerados;
- nueva lectura: ningún fragmento de la lectura anterior puede sonar después;
- errores de salida: estado `Error` y evento, nunca `Completed` limpio;
- documento extenso: procesamiento progresivo y memoria acotada;
- máquina de estados: transiciones inválidas y generaciones obsoletas;
- buffering adaptativo: subida/bajada del objetivo y espera despertada por consumo;
- cancelación por token del llamador: detiene salida/síntesis y libera cada stream;
- dos `PlayAsync` concurrentes: un solo productor, una sola generación activa;
- pausa durante `Buffering` y reanudación sin cambio de sesión;
- pausa diferida sobre el último fragmento: termina en `Completed`, no queda en `Paused`;
- registro de métricas en condiciones controladas (impresas con `ITestOutputHelper`);
- `WavFormatInspector` y contabilidad de `TempAudioFileStream`.

Se actualizaron 4 aserciones del fichero existente que esperaban `Stopped` tras una
finalización natural; ahora comprueban estado terminal (`Completed`/`Stopped`).

**Pruebas simuladas ≠ pruebas de audio real.** Ninguna de estas pruebas verifica
propiedades acústicas; la validación acústica sigue pendiente.

---

## 11. Limitaciones

1. Sin cargas MAUI/Android ni JDK: `Lector.App` no se compila en este entorno. Los
   cambios nativos se revisaron estáticamente; la compilación de plataforma está pendiente.
2. Sin captura de audio real: no se afirma ausencia de silencios entre fragmentos.
3. `SetNextMediaPlayer` / `MediaPlaybackList` no implementados (riesgo > beneficio sin
   validación). El diseño actual minimiza la latencia reutilizando reproductor y
   pregenerando, pero la transición no es estrictamente *gapless* a nivel de API nativa.
4. `WavFormatInspector` detecta cambios de formato WAV y los registra; las salidas
   nativas decodifican cada fragmento por separado, por lo que no se concatenan
   buffers incompatibles. No se normaliza audio (sin dependencias externas y para no
   recortar sílabas ni silencios lingüísticos).
5. El buffers adaptativo acota el objetivo a 8; en documentos con síntesis muy lenta
   puede no ser suficiente para eliminar esperas, pero nunca crece sin límite.
6. `PlaybackMetrics.MaxInterFragmentGap` se mide con reloj de sistema en el motor;
   no mide el silencio acústico del dispositivo.

---

## 12. Informe final (resumen)

**A. Diagnóstico inicial.** Cola productor/consumidor ya correcta, con mejoras nativas
de la fase anterior; faltaban control de sesiones, estados terminales explícitos,
adaptación del buffer e instrumentación.

**B. Problemas encontrados.** 16 incidencias (P-01…P-16), detalladas en la sección 2.

**C. Causas raíz.** Cancelación sin recursos nativos, estado sin generación, buffer
fijo y errores del reproductor tratados como éxito.

**D. Arquitectura implementada.** Generación + máquina de estados + cola acotada con
objetivo adaptativo + métricas + adaptadores nativos endurecidos.

**E. Archivos modificados.** Ver sección 13.

**F. Pruebas anteriores y posteriores.** Antes 131/131; después 149/149 en
`Lector.Core.Tests`.

**G. Mediciones de rendimiento.** Instrumentación real en el motor; umbrales
verificados en simulación. Sin mediciones acústicas (sección 9).

**H. Resultados Android.** Cambios implementados y revisión estática; **sin
compilación ni prueba en dispositivo**.

**I. Resultados Windows.** Igual: cambios implementados, sin compilación de plataforma.

**J. Problemas pendientes.** Handoff nativo sin hueco, compilación MAUI, pruebas en
dispositivo y captura/análisis de audio.

**K. Recomendaciones técnicas.** Instalar workloads y validar en dispositivo antes de
declarar "gapless"; si se mide un hueco > 50 ms, evaluar `SetNextMediaPlayer` en Android
y `MediaPlaybackList` en Windows con la máquina de estados nativa correspondiente;
mantener `AppendedSilence = 0` y no tocar `PunctuationSilence`.

---

## 13. Archivos modificados

```
src/Lector.Shared/Enums/Enumerations.cs
src/Lector.Shared/Models/PlaybackMetrics.cs                    (nuevo)
src/Lector.Core/Abstractions/SpeechInterfaces.cs
src/Lector.Core/Audio/TempAudioFileStream.cs
src/Lector.Core/Audio/WavFormatInspector.cs                    (nuevo)
src/Lector.Core/Speech/SpeechPlaybackEngine.cs
src/Lector.Core/Speech/DirectSpeechPlaybackEngine.cs
src/Lector.Core/Speech/PlaybackStateMachine.cs                 (nuevo)
src/Lector.Core/Speech/AdaptivePrefetchController.cs           (nuevo)
src/Lector.App/Speech/AndroidAudioOutput.cs
src/Lector.App/Speech/WindowsAudioOutput.cs
src/Lector.App/Speech/WindowsSpeechSynthesizer.cs
src/Lector.App/ViewModels/MainViewModel.cs
tests/Lector.Core.Tests/SegmenterAndPlaybackTests.cs
tests/Lector.Core.Tests/ContinuousPlaybackTests.cs             (nuevo)
docs/estado-de-etapas.md
docs/informes/motor-audio-continuo.md                          (nuevo)
scripts/validacion-audio-dispositivo.ps1                       (nuevo)
```
