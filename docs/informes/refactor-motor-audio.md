# Refactor del motor de audio — PROMPT 3 (parte CORE + CLI)

Fecha: 2026-12-15 · Alcance ejecutado: `src/Lector.Core/Speech/**`,
`src/Lector.Core/Abstractions/SpeechInterfaces.cs` (solo revisión),
`src/Lector.Core/Abstractions/SpeechEngineCoordinator.cs` (solo revisión),
`src/Lector.Cli/{CliPlaybackCoordinator,PlaybackSession,CliState,CliStatusFormatter}.cs`
y los tests de audio de Core/CLI. No se ha tocado `Lector.App`, `SapiSpeechEngine.cs`,
`Program.cs`, `Lector.Infrastructure/Voice`, `Lector.Presentation` ni
`Lector.Core/CodeAnalysis`.

> Nota de atribución: al comenzar esta sesión el árbol ya traía cambios sin
> commitear de prompts anteriores en `SpeechPlaybackEngine.cs` y
> `DirectSpeechPlaybackEngine.cs` (la reserva `ISpeechEngineCoordinator` tomada
> durante la sesión) y los dos `SpeechEngineCoordinator.cs` sin rastrear. Este
> informe describe el estado final y marca qué parte es de este refactor; el
> diff contra HEAD mezcla ambas cosas.

## 1. Problemas encontrados (con evidencia)

1. **Duplicación real en la propiedad de sesión.** Ambos motores guardaban el
   `CancellationTokenSource` enlazado y la reserva del sintetizador en campos
   sueltos (`_lifetime`, `_engineLease`, `_leaseGeneration`) y repetían la misma
   lógica de intercambio atómico, cancelación tolerante a liberación y
   `ReleaseLease(generation)` reflexiva por comparación de generación. La
   identidad de la sesión vivía repartida entre Play/Stop/finally del worker.
2. **Posible publicación tardía en el motor directo.** `DirectSpeechPlaybackEngine`
   hacía la transición de estado y el `Publish(...)` (actualizar contadores +
   evento) en dos pasos no atómicos y sin serializar Pause/Resume con
   `_sessionGate` (a propósito, para no bloquear un Resume concurrente con un
   Stop). Una pausa de la sesión vieja podía sobrescribir texto/contadores y
   publicar `Paused` sobre la sesión nueva o tras `Stopping`.
3. **Evento `Playing` tardío en el motor con búfer.** En `ConsumeAsync`, si la
   pausa no estaba activa se llamaba a `TryTransition(Playing)` y se publicaba
   `RaiseStatus(Playing)` incondicionalmente: si la detención ganaba la carrera
   (`Stopping`), la transición fallaba pero el evento `Playing` se emitía
   igualmente, mostrando un estado que el motor no tenía.
4. **Tareas de vigía abandonadas.** `RunPipelineAsync` lanzaba dos
   `ContinueWith` con descarte (`_ = producer.ContinueWith(...)`) para cruzar la
   cancelación productor↔consumidor, y leía el CTS de la sesión desde el campo
   compartido `_lifetime` en vez de recibirlo como identidad.
5. **Reintentos sin distinción temporal/permanente y backoff con fuga de OCE.**
   `RetryPolicy` reintentaba también errores imposibles de arreglar repitiendo
   la petición (argumento inválido; `PlatformNotSupportedException` del motor
   MAUI sin adaptador nativo) y, si el llamador cancelaba durante el backoff de
   50 ms, la `OperationCanceledException` escapaba como si fuera un fallo del
   fragmento en vez del contrato de cancelación (null/silencioso).
6. **CLI: el coordinador perdía los fallos en silencio.**
   `CliPlaybackCoordinator.Clear` borraba `_current` también cuando la tarea de
   fondo fallaba, así que un `WaitAsync()` posterior devolvía una tarea
   completada y la excepción quedaba además sin observar.
7. **CLI: arranque por Buffering no reconocido.** `PlaybackSession` solo
   consideraba «arrancada» la sesión tras `Initializing|Preparing|Playing`; un
   motor con síntesis lenta que muestra `Buffering` antes del primer `Playing`
   habría visto descartado su estado terminal hasta el timeout.
8. **Sin duplicidad real de tipos en los dos `SpeechEngineCoordinator.cs`.**
   Verificado: `Abstractions/SpeechEngineCoordinator.cs` contiene el enum
   `SpeechEngineVoiceAccess` y la interfaz `ISpeechEngineCoordinator`;
   `Speech/SpeechEngineCoordinator.cs` contiene la clase implementadora
   `SpeechEngineCoordinator : ISpeechEngineCoordinator`. Nombres de archivo
   coincidentes, tipos distintos y complementarios. No se ha unificado nada
   porque no había duplicación que eliminar; solo se documenta aquí.

## 2. Duplicación eliminada y componentes

| Antes | Después |
|---|---|
| `_lifetime/_engineLease/_leaseGeneration` + `ReleaseLease(long)` repetido en ambos motores | Nuevo `PlaybackSessionHandle` (interno, `Speech/PlaybackSessionHandle.cs`): posee generación, token capturado una vez, CTS y reserva; `Cancel()`/`DisposeLifetime()`/`ReleaseLease()` con intercambio atómico exactamente-una-vez. La identidad es el objeto: liberar la sesión vieja no puede tocar la nueva. |
| `RunPipelineAsync` leía `_lifetime` del campo y usaba dos `ContinueWith` descartados | El handle y los segmentos viajan como parámetros al pipeline. La cancelación cruzada se resuelve con `Task.WhenAny` + `session.Cancel()` solo si la primera mitad terminó mal; ambas mitades se observan siempre con `Task.WhenAll`. Sin tareas abandonadas. |
| Campo compartido `_segments` leído por el productor al arrancar | Los segmentos viajan como parámetro a `ProduceAsync`; el campo desaparece (el motor ya no retiene los textos de la última lectura en un campo). |
| `Transition` + `Publish` en dos pasos (Direct) | `PublishTransition` único: transición + instantánea visible + evento bajo `_publishSync`. Aplica a `Transition` y a `TryFinishAndPublish`. |
| Clasificación de reintentabilidad repetida/implícita | `RetryPolicy.IsPermanent` único (`ArgumentException`, `NotSupportedException` incl. `PlatformNotSupportedException`); `SynthesisRetry` lo usa para marcar `IsRecoverable`. |

Componente nuevo: `src/Lector.Core/Speech/PlaybackSessionHandle.cs`.
Componentes modificados: `SpeechPlaybackEngine.cs`, `DirectSpeechPlaybackEngine.cs`,
`RetryPolicy.cs`, `SynthesisRetry.cs`, `src/Lector.Cli/CliPlaybackCoordinator.cs`,
`src/Lector.Cli/PlaybackSession.cs`.
Revisados sin cambios: `PlaybackStateMachine.cs`, `PauseGate.cs` (solo tests
añadidos), `PlaybackCursor.cs`, `PlaybackProgress.cs`, `PlaybackMetricsRecorder.cs`,
`AdaptivePrefetchController.cs`, `LinguisticSegmenter.cs` (su diff previo de una
línea no es de esta sesión), `SpeechInterfaces.cs`, ambos
`SpeechEngineCoordinator.cs`, `CliState.cs`, `CliStatusFormatter.cs` (delegación
correcta en `PlaybackStatusFormatter.Full` de Shared; `CliState.From` recrea por
comando solo las preferencias persistentes, que es su contrato documentado) y
`Audio/**` (sin cambios: los streams ya se liberan en consumidor/drenado).

No se ha creado ninguna abstracción universal entre motores: el con búfer sigue
con canal acotado + prefetch adaptativo y pausa física de la salida; el directo
sigue con pausa diferida en el límite del fragmento y un solo intento por
fragmento (reintentar podría repetir en voz alta lo ya oído). Solo se comparte
la propiedad de sesión, que es identidad, no comportamiento.

## 3. Arquitectura final

### Sesiones
- Como máximo una sesión activa por motor (invariante previo que se conserva):
  `PlayAsync` toma `_sessionGate`, ejecuta `StopCoreAsync` (que espera al worker
  anterior) y solo entonces crea recursos.
- Cada sesión es un `PlaybackSessionHandle` con generación monótona de
  `PlaybackStateMachine`, token enlazado al del llamador y reserva del
  coordinador por `ISpeechEngine.Id` durante toda la lectura.
- El pipeline recibe **por parámetro** canal, segmentos, handle y token: ningún
  camino lee campos «de la sesión vigente» desde un worker que podría ser viejo.
- Los `finally` retiran `_session`/`_worker` solo si siguen siendo los de su
  sesión (`ReferenceEquals`); un late-finish no borra ni libera lo de la sesión
  nueva. CTS y reserva se liberan exactamente una vez (intercambio atómico
  dentro del handle) participen quien participen: Stop, finally del pipeline,
  fallo de configuración o Dispose.
- Cursor/métricas/prefetch siguen siendo por-motor y se reinician por sesión
  bajo la serialización anterior. Es correcto mientras haya una sesión activa;
  ver deuda técnica (§8).

### Búferes y backpressure
- Canal SSE acotado por sesión: capacidad `clamp(PrefetchFragments,1,8)+1`
  (máx. 9 fragmentos) más el objetivo adaptativo (`AdaptivePrefetchController`,
  1..8) que frena al productor antes de sintetizar. Doble límite: el adaptativo
  evita pregenerar de más; el canal es el límite duro de memoria de audio.
- Con el consumidor bloqueado en el primer fragmento y prefetch=2, el número de
  síntesis se estabiliza exactamente en 3 (1 sonando + 2 en cola): probado de
  forma determinista en `Buffered_BlockedConsumer_BoundsSynthesisAndStopIsPrompt`
  (señal al sintetizar el 3.º; al parar, el contador sigue siendo 3).
- Todos los streams se liberan: el que suena en el `finally` del consumidor,
  los pregenerados en el drenado del `finally` del pipeline, y el sintetizado
  cuyo `WriteAsync` falla en el `catch` del productor. Los tests comparan
  creados == liberados en stop, cancelación y errores.
- El documento largo existente (800 palabras) sigue pasando:
  `PrefetchPeak ≤ 3` y `ActiveAudioStreamsPeak ≤ PrefetchPeak + 1`.

### Cancelación (dueño único del CTS)
- El CTS enlazado nace en `PlayAsync`, se entrega al handle dentro del propio
  handle y solo el handle la cancela/libera. Nadie más llama a `Dispose` sobre
  él; `Cancel()` captura `ObjectDisposedException` de la carrera con la
  liberación.
- Stop del usuario: `StopCoreAsync` intercambia el handle a null, cancela,
  abre la `PauseGate`, llama a `_engine.Stop()` (para el nativo), detiene la
  salida con `CancellationToken.None` (la limpieza no hereda cancelaciones),
  espera al worker y libera handle. Sin `.Wait()`/`.Result` ni `lock` con await
  en todo `Speech/**` ni en los archivos CLI tocados (verificado por grep).
- Cancelación del llamador: el token enlazado cancela síntesis y consumo; la
  limpieza de la sesión abortada detiene motor y salida, y el estado cierra en
  `Stopped` pasando por `Stopping`. Si la síntesis ignora el token, el contrato
  exige que el motor lo honre (SAPI/Android/Windows lo registran ellos mismos:
  verificado leyendo sus implementaciones, sin tocarlas). Por eso el Core **no**
  registra un segundo callback que llame a `_engine.Stop()` al cancelar: sería
  doble-stop sobre motores que ya se auto-cancelan con el token.
- Cancelación ajena al token (timeout interno del motor): terminal sin
  reintento, pero reportada; nunca se confunde con la del llamador.

### Transiciones de estado
- La tabla de `PlaybackStateMachine` no cambia. Se corrige la emisión:
  el consumidor con búfer solo publica `Playing` si la máquina aceptó la
  transición o ya estaba en `Playing`; y si `PauseCoreAsync` pausó físicamente
  pero la transición a `Paused` ya no aplica (la sesión terminó entre medias),
  reabre su compuerta con `OpenIfCurrent(version)` para no dejarla cerrada.
- En Direct, transición+instantánea+evento son atómicos bajo `_publishSync`
  (orden de locks único `_publishSync → _sync`; los suscriptores se invocan
  dentro de ese lock reentrante y no deben bloquearse esperando al motor).
  Pause sigue sin tomar `_sessionGate` a propósito (un `Resume` concurrente con
  un `Stop` debe volver enseguida, no encolar tras él; el test existente
  `DirectPlayback_StopAndResumeConcurrently_NeverPublishesPlayingAfterStopped`
  cubre exactamente esa ventana y sigue pasando).

### Recuperación / reintentos
- Síntesis (motor con búfer): 1 + 2 reintentos acotados con backoff lineal
  50/100 ms. Permanente (`ArgumentException`, `NotSupportedException`/
  `PlatformNotSupportedException`): 1 intento, error no recuperable. Cancelación
  del llamador (también durante el backoff): terminal, silenciosa, devuelve null.
  Cancelación ajena: terminal, sin reintento, reportada. Agotados los intentos
  el fragmento se salta, se cuenta en `SkippedFragments` y la sesión termina en
  `Error`, nunca en `Completed` falso.
- Directo: 0 reintentos por fragmento a propósito (ver §2); el fallo se salta y
  el cierre es `Failed`.
- Salida de audio: un fallo por fragmento se reporta y marca la sesión; el
  cierre es `Error`. Un `Dispose` de stream que lanza se reporta y no pierde el
  resto de fragmentos.

## 4. CLI

- `CliPlaybackCoordinator`: si la operación de fondo falla, la tarea se retiene
  en `_current` (`IsCompleted == true`, luego `IsBusy == false` y se puede
  arrancar otra) y su `Exception` se lee en la continuación de limpieza. Un
  `WaitAsync()` posterior propaga el fallo real en vez de éxito silencioso.
- `PlaybackSession`: `Buffering` y `Paused` también marcan arranque real de la
  sesión. El timeout sigue deteniendo la reproducción con
  `StopAsync(CancellationToken.None)`.
- Compatibilidad: sin cambios de API pública en Core/CLI. Los constructores de
  ambos motores ya aceptaban el coordinador opcional (trabajo previo en el
  árbol); `ISpeechPlaybackEngine`, `PlaybackRequest` y `PlaybackStatus` no
  cambian. `Program.cs` no necesita cambios para compilar; ver §7.

## 5. Pruebas ejecutadas (resultados literales)

Comandos con `dotnet` en `%LOCALAPPDATA%\Microsoft\dotnet` y
`--artifacts-path` en temp para aislar `obj/bin` de los agentes en paralelo
(ver §9). Nunca se ejecutó build/restore de la solución completa.

### Antes (baseline, árbol al empezar la sesión)
- Core dirigido (ContinuousPlayback + PauseGate + SynthesisRetry +
  SegmenterAndPlayback): **Superado: 57, Con error: 0, Total: 57** (34 s).
- CLI completa: **Superado: 25, Con error: 0, Total: 25** (842 ms).

### Después
- Core dirigido (el mismo filtro + `AudioRefactorConcurrencyTests`):
  **Superado: 70, Con error: 0, Omitido: 0, Total: 70** (27 s; la primera
  corrida completa tras el refactor dio 69/69 y la última, con el test extra de
  `PlatformNotSupported`, 70/70).
- CLI completa (`tests/Lector.Cli.Tests`): **Superado: 27, Con error: 0,
  Omitido: 0, Total: 27** (693 ms en la corrida con 27; 8 s en la última
  repetición tras el cambio de `RetryPolicy`, con recompilación).

Pruebas nuevas (13; se conservan todas las existentes):
- `tests/Lector.Core.Tests/AudioRefactorConcurrencyTests.cs` (9, archivo nuevo):
  liberación exactamente-una-vez del handle; liberación tardía de la sesión
  vieja no toca la nueva; cancelación del llamador durante la síntesis (para,
  libera reserva y streams); stop con reproducción bloqueada sin eventos
  `Playing` tras `Stopped` y sesión nueva limpia; consumidor bloqueado acota la
  síntesis a exactamente 3 con prefetch=2; fallos de síntesis siempre
  (3 intentos acotados, reserva liberada); fallos de salida (Error, streams
  liberados); Direct: stop durante Speak bloqueado sin `Playing` tardío;
  Direct: cancelación durante Speak y Stop/Dispose repetidos idempotentes.
- `PauseGateTests` (+1): un waiter que abarca un segundo cierre solo lo libera
  la apertura vigente.
- `SynthesisRetryTests` (+3): `ArgumentOutOfRangeException` permanente (1
  intento, no recuperable); `PlatformNotSupportedException` permanente;
  cancelación durante el backoff devuelve null sin propagar.
- `PlaybackSessionTests` CLI (+1): `Buffering` cuenta como arranque y el
  `Completed` siguiente se acepta.
- `CliPlaybackCoordinatorTests` (+1): la operación fallida se retiene para
  `WaitAsync` (propaga `InvalidOperationException`) y el coordinador acepta
  trabajo nuevo.

Sincronización de las pruebas nuevas: `TaskCompletionSource`/señales y dobles
con compuerta; no se usa `Task.Delay` como sincronización entre productor y
consumidor (los únicos temporizadores son guardas `WaitAsync(10–15 s)` de
aserción). Un fallo inicial de dos tests Direct fue del doble simulado (su
`Stop()` liberaba la señal antes del primer Speak, porque el propio `PlayAsync`
llama a `Stop()` sobre la sesión anterior): corregido el doble, no el motor.

## 6. Mediciones antes/después (solo simuladas, con condiciones)

No hay ninguna medición de audio físico: todo es con dobles en estos tests.

| Medición simulada | Antes | Después | Condiciones |
|---|---:|---:|---|
| Tests Core dirigidos verdes | 57/57 | 70/70 | Mismo filtro + 13 tests nuevos después |
| Tests CLI verdes | 25/25 | 27/27 | Suite completa del proyecto |
| Stop «pronto» (umbral de test existente `< 500 ms`) | Pasa (`Playback_StopCancelsPromptly`, `Playback_StopIsAsynchronousAndPrompt`) | Pasa (mismos tests) | Salida simulada con delays de 200/800 ms por fragmento; no capturé el ms literal, solo el umbral |
| Síntesis con consumidor bloqueado, prefetch=2 | Sin test directo; tests de pico existentes ≤ 3 en canal | Exactamente 3 síntesis (1 sonando + 2 en cola) con un documento de >20 fragmentos y el primer Play bloqueado por señal; `PrefetchPeak ≤ 3` | Determinista por TCS, no por tiempos |
| Reintentos ante fallo permanente de síntesis | 3 intentos (1+2) siempre | 1 intento (`ArgumentException`, `PlatformNotSupportedException`) | `SynthesisRetryTests` nuevos |
| Documento extenso (800 palabras) | `PrefetchPeak ≤ 3`, streams activos ≤ prefetch+1 | Igual (test existente verde) | Síntesis 1 ms / salida 1 ms simuladas |

Los tests nuevos imprimen en `ITestOutputHelper` los ms de stop y los conteos
en las condiciones simuladas descritas; el resumen de consola no los incluye y
por eso este informe no inventa cifras de ms antes/después.

## 7. Cambios de interfaz que necesita el integrador (NO hechos aquí)

1. **`PlaybackStatus` sin identidad de sesión** (`src/Lector.Shared/Models`,
   fuera de mi propiedad): no lleva generación ni id de sesión. La CLI compensa
   con la heurística `started` (ahora incluyendo `Buffering/Paused`). Para que
   UI/CLI descarten eventos tardíos por identidad y no por heurística hace
   falta añadir un campo aditivo (p. ej. `long SessionGeneration`) a
   `PlaybackStatus` y emitirlo desde ambos motores. Es aditivo y compatible.
2. **Segmentador en streaming** (`ITextSegmenter.Segment` devuelve
   `IReadOnlyList<TextSegment>` y `LinguisticSegmenter` materializa chunks y
   copias del texto del documento entero): el búfer de *audio* ya está acotado,
   pero la lista de segmentos es O(nº de fragmentos) durante la sesión. Un
   documento sin límite exigiría segmentación incremental (interfaz nueva),
   fuera de este refactor.
3. **Contrato explícito en `ISpeechEngine`** (documentar, sin cambiar firmas):
   `SynthesizeAsync`/`SpeakAsync` deben honrar el token cancelando el nativo
   (SAPI/Android/Windows ya lo hacen registrándolo), y `Stop()` debe ser seguro
   ante llamadas repetidas. El Core asume ambas cosas; conviene fijarlas en el
   XML-doc y/o con tests de contrato por plataforma.
4. **`Program.cs` (CLI)**: `RunInteractivePlaybackAsync` ya captura toda
   excepción y la escribe en `Console.Error`; con la retención del coordinador,
   un futuro comando «esperar» o la ruta de salida deberían llamar a
   `WaitAsync()` para surfacing del fallo también por esa vía. Sin cambio
   obligatorio.
5. **Capacidad de pausa en la interfaz** (opcional, patrón `IPlaybackMetricsProvider`):
   la pausa con búfer es física y la directa diferida; si la UI necesita
   distinguirlas, una interfaz opcional de capacidad sería el camino compatible,
   no un contrato único para todos los motores.

## 8. Deuda técnica restante

- Cursor, métricas, `PauseGate`, prefetch y `_producerCompleted/_played/
  _playbackFailed` siguen siendo por motor, reiniciados por sesión. La
  corrección se apoya en el invariante de serialización
  (`_sessionGate` + `StopCoreAsync` espera al worker antes de un nuevo `Play`);
  sesiones concurrentes de verdad exigirían objetos por sesión también ahí.
- `RaiseStatus` del motor con búfer no revalida la generación por sí mismo: la
  garantía de no-eventos-tardíos vive en los llamadores (transiciones
  comprobadas). Endurecerlo exigiría pasar la generación a cada emisión.
- La pausa del motor directo ignora el token del llamador (devuelve tarea
  completada; es diferida por diseño) y no pasa por `_sessionGate`; queda
  cubierta por la atomicidad de publicación y por el test de concurrencia
  Stop/Resume existente.
- La clasificación de permanente es deliberadamente estrecha
  (`ArgumentException`, `NotSupportedException`). Otros fallos de configuración
  permanentes que un motor envuelva en `InvalidOperationException` seguirán
  consumiendo los 2 reintentos acotados por fragmento: coste acotado, sin
  riesgo de corrección.
- `SpeechPlaybackEngine.DisposeAsync` no dispone los objetos inyectados a
  propósito (dueño único: el composition root); ese contrato está probado por
  tests existentes y se mantiene.

## 9. Bloqueos y verificación honesta

- `dotnet` no está en el PATH de esta máquina: se usó
  `%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe` (SDK 10.0.404).
- Los primeros intentos de test contra el `obj/bin` compartido fallaron por
  agentes en paralelo (un `project.assets.json` corrupto a mitad de un restore
  ajeno y, en el reintento, `Lector.Core.Tests.deps.json` en uso), y más tarde
  un error de compilación transitorio en `CodeAnalysis/DeclarationParser.cs`
  (otro agente; prohibido para esta sesión) rompió la compilación de Core en
  dos intentos. Se reintentó una vez en cada caso según lo pedido.
- La verificación final se ejecutó con `--artifacts-path` bajo
  `%LOCALAPPDATA%\Temp\opencode\audio-final` (build aislado del `obj/bin`
  compartido). Con eso: **Core dirigido 70/70 y CLI 27/27**, resultados
  literales arriba. Tras el reinicio del servidor se detectó un `nuget.g.targets`
  truncado en el directorio de artefactos anterior; se usó un directorio nuevo
  y la corrida fue completa.
- No se hizo restore/build de la solución completa ni objetivos
  Android/Windows: integración final del coordinador.

## 10. Parte de plataformas (agente A3) y resolución del integrador

El detalle completo está en `docs/informes/refactor-motor-audio-plataformas.md`.
Resumen de lo integrado:

- **Primitivas comunes nuevas en `src/Lector.App/Speech/`**:
  `PlatformGate.ReleaseQuietly` (liberación segura; borra 3 copias de
  `ReleaseGateSafe` y cubre el caso de `WindowsSpeechSynthesizer`, que liberaba
  a pelo y podía enmascarar el error real con `ObjectDisposedException`),
  `SpeechStreamCopier.CopyToMemoryAsync` y `RotatingStopTokenSource` con
  `Lease`.
- **`MauiSpeechEngine`**: corregida una carrera del `Stop()` del fallback que
  liberaba la fuente mientras una lectura creaba su token enlazado;
  `RestoreStateAsync` ya no selecciona la voz dos veces ni lanza sobre una voz
  que el adaptador había aceptado conservar.
- **`SapiSpeechEngine` (no eliminado)**: liberación segura en todas las
  operaciones y `DisposeAsync` con espera acotada de 2 s a la compuerta antes
  de liberar el sintetizador.
- **Android**: solo adopción de primitivas; el pipeline
  Synthesize/Speak no se fusionó (diferencias reales de huérfanos/gracia; sin
  dispositivo el riesgo superaba el beneficio — deuda anotada).
- **`VoiceManager`**: la coordinación existente se conservó (sin segundo
  locking); único cambio, `SelectDefaultAsync` ya no enumera bloqueando al
  llamador durante la reproducción — pospone con `SpeechEngineBusyException`.
- Tests de A3 (literales): `EngineCoordinationTests` 15/15, suite
  Infrastructure **166/166**, `PlatformSpeechRefactorTests` 5/5 y suite
  App.Tests **134/134**; build dirigido de CLI y compilación aislada MAUI
  correctos. Sin audio físico en esta máquina.

Resolución del integrador sobre la §7 de este informe (Core+CLI) y la §8 del
informe de plataformas:

1. **`PlaybackStatus.SessionGeneration`** — HECHO: campo aditivo
   (`long SessionGeneration = 0`) en `Lector.Shared/Models/PlaybackModels.cs`,
   emitido por ambos motores (búfer: `Interlocked.Read(ref _generation)`;
   directo: campo `_generation` simétrico). La CLI (`PlaybackSession`)
   descarta estados de generación superada además de la heurística `started`.
   Pruebas nuevas: publicación de generación en ambos motores
   (`AudioRefactorConcurrencyTests`) y filtro en la CLI
   (`PlaybackSessionTests`).
2. **Segmentador en streaming** — DIFERIDO: el búfer de audio ya está acotado
   (prefetch ≤ 3 verificado); la lista de segmentos sigue siendo O(n) sobre el
   texto ya en memoria. Queda como deuda documentada.
3. **Contrato `ISpeechEngine`** — HECHO (documentación): `SynthesizeAsync`
   debe honrar el token cancelando el nativo y propagar
   `OperationCanceledException`; `Stop()` idempotente y seguro en cualquier
   orden. La petición de A3 sobre `Stop()` y trabajo encolado se refleja ahí:
   el token del llamador es la vía de cancelación del trabajo encolado; cambiar
   la semántica de `Stop()` exige decisión de contrato y prueba en dispositivo.
4. **`Program.cs` (CLI)** — HECHO: `StopPlaybackAsync` espera además a
   `PlaybackCoordinator.WaitAsync()`, así detener/salir aflora la excepción
   real retenida por el coordinador en vez de un éxito silencioso.
5. **Capacidad de pausa física/diferida** — DIFERIDO: sin consumidor actual en
   Presentation; la incoherencia sería inversa (interfaz nueva sin uso).
6. **Primitiva de compuerta CLI↔App** (A3 §8.1) — NO expuesta: no se introduce
   API pública en Core por 6 líneas; la copia local en `SapiSpeechEngine`
   queda documentada.
7. **`WindowsSpeechSynthesizer.RestoreStateAsync`** (A3 §7.2) — HECHO por el
   integrador: la asignación de rate/volumen/pitch se movió dentro de la
   compuerta (restauración atómica también ante cancelación esperando).
8. **`SynthesisRetryTests.cs` corrupto** — RESTAURADO desde `HEAD` (el archivo
   quedó a NULs enteros durante el trabajo paralelo) y recreadas las 3 pruebas
   del PROMPT 3 (permanente `ArgumentException`, permanente
   `PlatformNotSupportedException`, cancelación del llamador durante el
   backoff) contra la semántica actual de `RetryPolicy`.

La verificación integrada completa (`scripts/verificar.ps1`: restore
bloqueado, builds `-warnaserror` incl. Android/Windows, las cuatro suites y
`comprobar-capas.ps1`) consta en el cierre de esta sección tras su ejecución.

## 11. Verificación integrada final (2026-12-15, integrador)

Primera corrida de `scripts/verificar.ps1` (limpia `bin/obj`):

- Restore `--locked-mode`: los 9 proyectos ✅.
- Builds `-warnaserror` con 0 avisos/0 errores: Shared ✅, Core ✅,
  Infrastructure ✅, Presentation ✅, CLI ✅, **Lector.App Windows**
  (`net10.0-windows10.0.19041.0`) ✅ y **Lector.App Android**
  (`net10.0-android`) ✅.
- Pruebas del núcleo: 565/566 — falló solo la prueba nueva del integrador
  `Direct_PublishedStatusesCarrySessionGeneration` por timeout (el doble
  `GatedDirectEngine` bloquea su primer `SpeakAsync` hasta liberarlo y la
  prueba no lo liberaba). El script se detuvo ahí con código 1, sin ejecutar
  el resto.

Corrección: la prueba ahora espera `FirstSpeakStarted` y libera
`ReleaseFirstSpeak` antes de esperar `Completed`. Reejecución dirigida:
**1/1** (475 ms). Como tras la corrida 1 solo cambió código de prueba, los
builds de producción anteriores siguen siendo evidencia válida y no se
repitieron los ~17 min de builds MAUI. Se ejecutaron las cuatro suites
completas y la comprobación de capas, con resultados literales:

| Suite | Resultado |
|---|---|
| `Lector.Core.Tests` | `Con error: 0, Superado: 566, Total: 566` |
| `Lector.Infrastructure.Tests` | `Con error: 0, Superado: 166, Total: 166` |
| `Lector.Cli.Tests` | `Con error: 0, Superado: 28, Total: 28` |
| `Lector.App.Tests` | `Con error: 0, Superado: 134, Total: 134` |

`comprobar-capas.ps1`: límites de la UI ✅, límites de Presentation ✅,
pureza de Presentation sin MAUI ✅, composition root de la CLI ✅, grafo de
`ProjectReference` ✅ — «Comprobación de capas completada».

Total de pruebas en verde: **894** (antes de los tres prompts: 755; ninguna
prueba existente eliminada — el crecimiento neto es +139, todas nuevas o
restauradas tras la corrupción de `SynthesisRetryTests.cs`).
