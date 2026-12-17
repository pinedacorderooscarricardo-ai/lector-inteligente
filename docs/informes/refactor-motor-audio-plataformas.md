# Refactor del motor de audio — parte de PLATAFORMAS (PROMPT 3)

Informe parcial de la parte de plataformas. El informe principal
(`refactor-motor-audio.md`) es de otro agente y no se ha tocado.

Alcance de esta parte: adaptadores Android/Windows de
`src/Lector.App/Speech/`, el motor SAPI de CLI
(`src/Lector.Cli/SapiSpeechEngine.cs`) y la coordinación de voces en
`src/Lector.Infrastructure/Voice/`. No se han tocado
`src/Lector.Core/Speech/**`, `src/Lector.Core/Abstractions/**`,
`src/Lector.Presentation/**`, `MauiProgram.cs`, `Program.cs` (CLI),
`CliPlaybackCoordinator.cs` ni `PlaybackSession.cs`.

Nota sobre el estado del repo: el árbol de trabajo ya traía cambios sin
confirmar de sesiones anteriores (p. ej. la división de `VoiceManager` en
`VoiceCatalogReader`/`VoiceEngineRegistry`/`VoicePersistence`/
`VoiceVerificationService` y las pruebas `EngineCoordinationTests`). Este
informe describe solo los cambios hechos en esta sesión sobre esa base.

---

## 1. Problemas encontrados por plataforma

### Común (App, Android + Windows)

- **Liberación de la compuerta por operación copiada tres veces y ausente en
  un adaptador.** `AndroidSpeechSynthesizer`, `AndroidAudioOutput` y
  `WindowsAudioOutput` tenían cada uno su propio `ReleaseGateSafe()`
  (idéntico). `WindowsSpeechSynthesizer` ni siquiera lo tenía: liberaba con
  `_gate.Release()` a pelo en cuatro sitios, de modo que un `DisposeAsync`
  concurrente sustituía el error real de la operación por
  `ObjectDisposedException`.
- **Copia de streams no buscables duplicada.** La salida de Android copiaba
  el fragmento a memoria para `MediaDataSource` y la de Windows tenía su
  propio `CopyAsync` con la misma semántica (copia independiente; si falla o
  se cancela, la copia parcial se libera y no queda asignada).

### MauiSpeechEngine (fallback MAUI + delegación al nativo)

- **Carrera en el token de parada del fallback.** `Stop()` intercambiaba la
  fuente, la cancelaba **y la liberaba** fuera del cerrojo, mientras que una
  lectura directa en curso capturaba `FallbackStopToken` y creaba su token
  enlazado sin cerrojo: si `Stop()` liberaba la fuente entre la captura y el
  enlace, la lectura fallaba con `ObjectDisposedException` en vez de
  cancelarse limpiamente.
- **`DisposeAsync` resucitaba el CTS.** Tras liberar, cualquier `Stop()`
  creaba una fuente nueva que nadie liberaba; y el motor no tenía marca de
  liberado: las entradas públicas seguían operando tras `Dispose`.
- **`RestoreStateAsync` seleccionaba la voz dos veces.** Si el adaptador
  nativo era `ISpeechEngineStateKeeper`, ya restauraba la voz (Android, por
  ejemplo, conserva la actual si la pedida ya no existe en vez de lanzar); el
  motor repetía después `SelectVoiceAsync` con otra política, que sí lanzaba
  sobre esa misma voz y dejaba la restauración a medias (sin aplicar
  velocidad/volumen/tono). Esto afectaba a la restauración tras una prueba de
  voz de `VoiceManager`.

### WindowsSpeechSynthesizer

- Liberaciones de compuerta sin proteger (ver “Común”).
- **Gestión manual de fuentes retiradas duplicada** con el fallback de MAUI:
  lista de CTS retirados + contador de síntesis activas bajo un cerrojo
  propio, con la liberación repartida entre `Stop()`, el `finally` de
  síntesis y `DisposeAsync`.
- **`DisposeAsync` esperaba la compuerta sin límite** (`_gate.WaitAsync()`):
  una síntesis nativa colgada eternizaba el cierre. Android ya acotaba esta
  espera (2 s); Windows no.

### AndroidSpeechSynthesizer / AndroidAudioOutput

- Misma liberación de compuerta copiada (resuelto con la primitiva común).
- `AndroidAudioOutput` asignaba `_prepared`/`_ended` con asignación simple
  mientras los listeners nativos los leen en otros hilos con
  `Interlocked.Exchange` (la salida de Windows ya lo hacía atómico).
- No se tocó el pipeline de utterances (Synthesize/Speak): comparten ~40
  líneas pero difieren en el registro de huérfanos y en la gracia de parada
  nativa; extraerlo sin poder compilar ni probar en dispositivo se consideró
  riesgo > beneficio. Queda como deuda documentada (§7).

### SapiSpeechEngine (CLI, Windows)

- Segundo sistema de liberación de compuerta: `SelectVoiceAsync` y
  `SynthesizeAsync` liberaban a pelo; solo `SpeakAsync` toleraba el
  `ObjectDisposedException`.
- **`DisposeAsync` liberaba el sintetizador sin esperar la compuerta**: una
  lectura en curso podía operar sobre un SAPI ya liberado o enmascarar su
  error al liberar.
- Sin marca de liberado en las entradas; `SetRate`/`SetVolume`/`Stop()` solo
  toleraban `InvalidOperationException` (tras liberar, SAPI puede lanzar
  `ObjectDisposedException`).
- El `finally` de `SynthesizeAsync` restablecía la salida de audio sobre el
  sintetizador sin tolerar una liberación en paralelo (el adaptador Windows
  de la App sí lo toleraba).

### VoiceManager / coordinación (lo que ya existía)

Ya existía y se ha conservado tal cual:

- `SpeechEngineCoordinator` (Core) con reserva por motor: la reproducción
  mantiene la reserva toda la sesión; la verificación de voz usa
  `WaitForPlayback` (espera sin interrumpir; nunca detiene la lectura); el
  cambio de voz y el perfil usan `FailIfPlaybackActive` (rechazo inmediato
  con `SpeechEngineBusyException`, sin esperar ni mutar). La prueba restaura
  el estado previo con token propio. Probado por las 10 pruebas previas de
  `EngineCoordinationTests`.
- **Hueco encontrado:** `SelectDefaultAsync` enumeraba primero vía
  `GetVoicesAsync`, cuya enumeración adquiere la reserva con
  `WaitForPlayback`: durante una lectura larga, seleccionar la voz por
  defecto **bloqueaba al llamador hasta que terminara la lectura**, a
  diferencia de `SelectAvailableAsync`, que se pospone enseguida. `GetVoices`
  por sí solo sigue esperando por diseño (la capa de presentación ya evita
  llamarlo en reproducción); el cambio se limitó a `SelectDefaultAsync` (§3).

---

## 2. Duplicaciones eliminadas (solo responsabilidad realmente común)

Tres primitivas nuevas en `src/Lector.App/Speech/` (sin `#if`, mismo
ensamblado App para ambos TFMs):

| Primitiva | Antes | Ahora |
|---|---|---|
| `PlatformGate.ReleaseQuietly(SemaphoreSlim)` | 3 copias de `ReleaseGateSafe()` + liberaciones a pelo en Windows | Una implementación; `WindowsSpeechSynthesizer` la adopta en sus 4 liberaciones |
| `SpeechStreamCopier.CopyToMemoryAsync(Stream, ct)` | Copia inline en AndroidAudioOutput + `CopyAsync` privado en WindowsAudioOutput | Una implementación usada por ambas salidas |
| `RotatingStopTokenSource` (con `Lease`) | Rotación manual en `WindowsSpeechSynthesizer` y versión con carrera en el fallback de `MauiSpeechEngine` | Una implementación: captura atómica token+uso, fuente retirada liberada solo al caer el último uso, sin resurrección tras `Dispose` |

Lo que **no** se unificó, a propósito:

- El pipeline de síntesis de Android (SynthesizeToFile vs Speak) y el de
  Windows (WinRT vs SAPI): son responsabilidades de cada sistema.
- `SapiSpeechEngine` (CLI) no puede usar las primitivas de `Lector.App`
  (otro ensamblado). Aplicarle la misma disciplina exigiría una API pública
  nueva en Core/Infrastructure solo para esto: se documenta en §8 y se
  aplicó localmente la misma semántica (release seguro + dispose acotado).

---

## 3. Cambios por archivo

### Nuevos

- `src/Lector.App/Speech/PlatformGate.cs` — liberación segura de compuerta.
- `src/Lector.App/Speech/SpeechStreamCopier.cs` — copia a memoria con
  liberación de la copia parcial si falla/cancela.
- `src/Lector.App/Speech/RotatingStopTokenSource.cs` —
  `Acquire()` devuelve una `Lease` (token capturado + uso registrado);
  `Stop()` rota y cancela la vigente; las retiradas se liberan al llegar a
  cero usos; `Dispose()` no deja resucitar la fuente y las leases en curso
  retrasan la liberación al terminar.

### `MauiSpeechEngine.cs`

- Fallback de parada sobre `RotatingStopTokenSource`: la lectura directa
  toma una lease y crea su token enlazado desde ella; `Stop()` ya no libera
  la fuente en uso.
- Marca `_disposed` + guardas `ObjectDisposedException.ThrowIf` en
  `GetAvailableVoicesAsync`, `SelectVoiceAsync`, `SynthesizeAsync` y
  `SpeakAsync`; `DisposeAsync` idempotente (Interlocked) que detiene y
  libera lo propio (el adaptador nativo sigue siendo del composition root,
  como antes).
- `RestoreStateAsync`: si el adaptador nativo restauró, no se repite la
  selección; `_voiceId` refleja la voz real del adaptador.

### `WindowsSpeechSynthesizer.cs` (#if WINDOWS)

- Fuera `_stopSync`, `_retiredStopSources`, `_synthesisActive` y `_stopCts`:
  la síntesis toma `Lease` de `_stopTokens` y la libera en el `finally`
  (donde antes se drenaba la lista de retiradas a mano).
- Liberaciones de compuerta vía `PlatformGate.ReleaseQuietly` (antes podían
  enmascarar el error de la operación).
- `DisposeAsync` con espera acotada a la compuerta (2 s, como Android): si
  una síntesis sigue colgada tras el plazo, se libera igualmente y la
  operación en curso falla en vez de colgar el cierre. Las fuentes de parada
  pasan a ser responsabilidad de `RotatingStopTokenSource.Dispose()`.

### `AndroidSpeechSynthesizer.cs` (#if ANDROID)

- Solo adopción de `PlatformGate.ReleaseQuietly` (5 sitios) y borrado de su
  copia local de `ReleaseGateSafe`. Sin cambios de comportamiento.

### `AndroidAudioOutput.cs` (#if ANDROID)

- Copia de stream no buscable vía `SpeechStreamCopier`.
- Asignación de `_prepared`/`_ended` con `Interlocked.Exchange` (como en
  Windows) en vez de asignación simple.
- Liberaciones vía `PlatformGate`.

### `WindowsAudioOutput.cs` (#if WINDOWS)

- Borrado de `CopyAsync` privado (ahora `SpeechStreamCopier`; la garantía
  “la copia fallida no queda asignada” queda en el helper).
- Liberaciones vía `PlatformGate`.

### `SapiSpeechEngine.cs` (CLI; no se elimina ni se sustituye)

- Liberación segura de la compuerta en todas las operaciones.
- `DisposeAsync`: detiene, espera la compuerta con cota de 2 s y libera el
  sintetizador con la compuerta tomada (o tras el plazo, como último
  recurso).
- Guardas de liberado en `GetAvailableVoicesAsync`, `SelectVoiceAsync`,
  `SynthesizeAsync` y `SpeakAsync`.
- `SetRate`/`SetVolume`/`Stop()` toleran también `ObjectDisposedException`.
- El restablecimiento de salida del `finally` de síntesis tolera
  `InvalidOperationException`/`ObjectDisposedException` (liberación en
  paralelo), igual que el adaptador Windows de la App.

### `VoiceManager.cs` (cambio mínimo, sin reescritura)

- `SelectDefaultAsync` comprueba antes de enumerar si algún motor registrado
  tiene reproducción activa y lanza `SpeechEngineBusyException` enseguida,
  igual que `SelectAvailableAsync`. Sin este corte, la enumeración esperaba
  la reserva de reproducción durante toda la lectura.
  `SpeechEngineBusyException` ya se importaba; son 6 líneas. La garantía de
  fondo no cambia: la reserva `FailIfPlaybackActive` de
  `SelectAvailableAsync` sigue siendo quien impide mutar una sesión activa.

---

## 4. Sincronización con VoiceManager: qué existía y qué se tocó

Existía (y no se ha duplicado con un segundo sistema de locking):

- Un único coordinador por motor (`ISpeechEngineCoordinator`, Core) usado
  por `SpeechPlaybackEngine`, `DirectSpeechPlaybackEngine` y `VoiceManager`.
  Los adaptadores de plataforma **no** añaden su propio lock entre
  reproducción y voces: su semáforo interno solo serializa el propio
  sintetizador nativo (que no es reentrante), y el coordinador decide el
  orden entre sesiones.
- Verificación de voz (`WaitForPlayback`): espera asíncrona y cancelable; no
  interrumpe la reproducción; restaura voz/velocidad/volumen/tono con token
  propio aunque el llamador cancele; no cachea fallos no concluyentes.
- Cambio de voz/perfil (`FailIfPlaybackActive` + re-chequeo tras la espera):
  nunca muta una sesión activa; si la lectura empezó entre medias, se
  pospone sin retener la compuerta.

Se tocó solo lo descrito en §3 para `VoiceManager` (rechazo temprano en
`SelectDefaultAsync`) y las pruebas de coordinación (§6). Los adaptadores
siguen serializando con su semáforo solo sus propias operaciones nativas;
no se añadió ningún lock global.

Verificación de sincronización: las pruebas de §6 cubren cambio de voz
durante reproducción (rechazo sin tocar el motor), verificación que espera
sin interrumpir, cancelación de la espera y cancelación a mitad de la
síntesis de prueba con restauración del estado, y aplicación de perfil
durante reproducción.

---

## 5. Errores y su propagación

Sin cambios de contrato; se homogeneiza el tratamiento en los adaptadores:

- **Cancelación del llamador:** se propaga como `OperationCanceledException`
  con el token del llamador siempre que el adaptador puede atribuirla
  (SAPI CLI en `SynthesizeAsync` distingue token propio/ajeno; `SpeakAsync`
  conserva su semántica documentada anterior). `MauiSpeechEngine` sigue sin
  envolver las cancelaciones en `ErrorOccurred`.
- **Fallo temporal del nativo** (callback de error de Android, error de
  WinRT/SAPI, timeout de utterance): se propaga como la excepción original
  (`InvalidOperationException`/`TimeoutException` según el adaptador). Es el
  `SpeechPlaybackEngine` (Core) quien decide reintentos acotados por
  fragmento; los adaptadores no reintentan nada por su cuenta.
- **Fallo permanente de inicialización** (sin backend Windows, TTS de
  Android que no arranca): `NotSupportedException` con causa interna en
  Windows; `InvalidOperationException` en Android. Tras el cambio, un fallo
  de enumeración de un motor no oculta a los demás (probado, §6).
- **Liberación en paralelo:** desde esta sesión, liberar un adaptador ya no
  sustituye el resultado de una operación en curso por
  `ObjectDisposedException` de la compuerta (release seguro en todos los
  adaptadores y en el SAPI de CLI). Los `DisposeAsync` siguen siendo
  idempotentes (Interlocked) y con espera acotada donde el nativo puede
  colgar (Android ya lo hacía; Windows App y CLI ahora también).
- **Eventos tardíos de sesión antigua:** la garantía vive en Core
  (generación/lease por sesión en `SpeechPlaybackEngine` y
  `DirectSpeechPlaybackEngine`, fuera de mi alcance): un callback nativo que
  llega tras el `Stop()` produce un audio que el pipeline ya cancelado
  descarta sin publicar `Completed` ni liberar la reserva de la sesión
  nueva. Cubierto por pruebas con dobles en §6 (la parte de plataforma es
  que `Stop()` del adaptador libera el callback en curso, también con éxito
  tardío, en vez de dejar la síntesis colgada).

No hay `.Result`/`.Wait()` ni `lock` alrededor de `await` en los archivos
tocados (semáforos asíncronos + cerrojos solo para estado síncrono breve, sin
esperas dentro).

---

## 6. Resultados reales de pruebas (ejecutadas en esta máquina)

Entorno de ejecución: `dotnet` 10.0.404 desde
`%LOCALAPPDATA%\Microsoft\dotnet` (no está en el PATH de esta sesión). Otros
agentes compilaron en paralelo sobre el mismo árbol; para no colisionar se
usó `--artifacts-path` aislado (`%LOCALAPPDATA%\Temp\opencode\plataformas-artifacts`).
Hubo colisiones reales que se resolvieron reintentando (§6.1).

### 6.1 `tests/Lector.Infrastructure.Tests` — `EngineCoordinationTests`

10 pruebas preexistentes conservadas + 5 nuevas:

- `SelectDefault_DuringPlayback_IsRejectedPromptly_WithoutEnumeratingOrMutating`
- `SelectVoice_CancelledWhileProbeHoldsEngine_DoesNotMutateOrPersist`
- `Probe_CancelledDuringSynthesis_RestoresStateAndReleasesEngine`
- `ApplyProfile_DuringPlayback_RejectedWithoutMutatingEngine_ThenAppliesAfterStop`
- `BrokenEngineEnumeration_DoesNotHideHealthyEngineOrHoldLease`

Resultado literal (filtrado):
`Correctas! - Con error: 0, Superado: 15, Omitido: 0, Total: 15`
Suite completa del proyecto: **166/166** (`Superado: 166, Con error: 0`).

Notas honestas de desarrollo:

- Una primera versión de `ApplyProfile_...` falló por error del propio test
  (el perfil no estaba guardado y `GetActiveProfile()` no podía resolverlo:
  aplicar marca el activo, no guarda el perfil). Corregido el test
  (`SaveProfile` previo), no el producto.
- Una ejecución inicial falló en los 15 tests con `FileNotFoundException`
  sobre `Lector.Core` por compilación concurrente de otro agente sobre el
  mismo proyecto; tras esperar a que terminara y usar artifacts aislado,
  pasó. Se reintentó y se reporta aquí.

### 6.2 `tests/Lector.App.Tests` — nuevo `PlatformSpeechRefactorTests.cs`

Este proyecto referencia Core/Presentation/Shared, **no** `Lector.App`:
los adaptadores MAUI no son instanciables aquí. Por eso el archivo ejercita
los motores de reproducción y el coordinador **reales** de Core con un doble
(`GatedPlatformEngine`) que imita la semántica del adaptador (síntesis que
termina tarde tras `Stop()`, cancelación a mitad de síntesis, fallo
permanente de inicialización). No es audio físico y no se presenta como
evidencia de dispositivo.

Pruebas (5):

- `OldSession_LateSynthesisAfterStop_DoesNotPublishCompletedOrErrors`
- `Direct_OldSessionLateSpeakAfterStop_DoesNotPublishCompleted`
- `CancellationDuringSynthesis_TerminatesStoppedSilentlyAndReleasesLease`
- `PermanentSynthesisFailure_EndsInErrorWithBoundedAttemptsAndReleasesLease`
- `VoiceOperationDuringPlayback_WaitsWithoutInterruptingAndHonoursCancellation`

Resultado literal (filtrado y suite completa del proyecto):
**5/5** en el filtro; suite completa **`Superado: 134, Con error: 0`**
(incluye las 129 preexistentes).

Nota: una primera versión del doble liberaba su compuerta en cualquier
`Stop()`, incluido el interno de `PlayAsync` (solo): eso falseaba el
escenario de “termina tarde”. El doble ahora solo libera el callback **en
curso**; con ello el escenario tardío es real y pasa en ambos motores.

### 6.3 Compilaciones dirigidas (no builds Android/Windows ni de solución)

- `dotnet build src/Lector.Cli/Lector.Cli.csproj` (net10.0): **correcta,
  0 advertencias, 0 errores**. Verifica `SapiSpeechEngine.cs`.
- Proyecto temporal fuera del repo (en `%TEMP%\opencode\maui-check`)
  enlazando `MauiSpeechEngine.cs`, `IPlatformAudioSynthesizer.cs` y las tres
  primitivas contra `Microsoft.Maui.Controls` 10.0.110 en net10.0:
  **correcta, 0 advertencias, 0 errores**. Verifica el código de
  `MauiSpeechEngine` y las primitivas (no es un build TFM Android/Windows
  de la App).
- Chequeo de sintaxis Roslyn (`csc` sin referencias, símbolos `WINDOWS`/
  `ANDROID` definidos) sobre los cuatro archivos `#if`: sin errores de
  sintaxis (CS1xxx). Los errores semánticos por falta de referencias son
  esperados y no constituyen verificación.

### 6.4 Qué NO se pudo verificar en esta máquina

- **Ningún audio físico**: no se ejecutaron AndroidSpeech*,
  WindowsSpeech*, salidas MediaPlayer/MediaDataSource, MAUI
  `ITextToSpeech` real ni SAPI contra dispositivos/Windows real (solo la
  compilación del CLI). Los resultados de §6.1–6.2 son con dobles.
- **Builds TFM Android (`net10.0-android`) y Windows
  (`net10.0-windows10.0.19041.0`) de `Lector.App`: no ejecutados**, por
  instrucción expresa (integración final del coordinador). La verificación
  semántica de los cuatro archivos `#if` queda pendiente de esa
  integración; los cambios ahí son mecánicos (sustitución por primitivas
  compiladas en §6.3) y se revisaron en diff, pero no se declaran
  compilados.
- Comportamiento del callback `OnError(string, int)` de Android (solo se
  sobrescribe la sobrecarga obsoleta de un argumento): sin dispositivo no
  se puede confirmar qué sobrecarga entrega el runtime actual. No se tocó.

---

## 7. Deuda restante (fuera de esta sesión o bloqueada por dispositivo)

1. **Pipeline de utterance de Android duplicado** (`SynthesizeAsync` vs
   `SpeakAsync`): ~40 líneas comunes con diferencias reales (huérfanos de
   archivo, gracia de parada). Extraer sin build de dispositivo es arriesgado;
   hacerlo junto a la verificación en dispositivo.
2. **`WindowsSpeechSynthesizer.RestoreStateAsync`** asigna
   `_rate/_volume/_pitch` antes de tomar la compuerta (sin sincronizar con
   una síntesis en curso que lea esos campos vía `Configure*Options`).
   `VoiceManager` lo llama bajo reserva del coordinador, así que en la
   práctica no compite con una lectura; si se llama al adaptador por libre,
   puede mezclar parámetros de un fragmento. Mover la asignación dentro de
   la compuerta es un cambio de 3 líneas, pero no verificado sin build
   Windows: se deja anotado para la integración.
3. **`GetVoicesAsync` (catálogo) sigue esperando** la reserva con
   `WaitForPlayback` durante una lectura: es por diseño (enumerar no debe
   competir con el sintetizador) y la presentación ya lo evita; solo se
   corrigió `SelectDefaultAsync`, que era la vía que bloqueaba sin avisar.
4. **Restauración de estado tras una prueba que falla:** si
   `RestoreStateAsync` de la verificación lanza, se informa por
   `ErrorOccurred` pero el resultado “verificado” se cachea igualmente y el
   motor puede quedar en la voz de prueba. Cambiar esa semántica se sale del
   “cambio mínimo” (habría que propagar el fallo de restauración al
   `VerificationOutcome` en `VoiceVerificationService`).
5. **`Stop()` de Android no despierta las esperas por sí solo:** depende del
   callback nativo tras `Stop()` y, en última instancia, del token del
   llamador/timeout de utterance (30 s) del motor de reproducción. Cambiarlo
   sin dispositivo puede romper el borrado de huérfanos (el archivo puede
   seguir escribiéndose tras un borrado anticipado).
6. `PauseAsync`/`ResumeAsync` de las salidas de audio no toman la compuerta
   de reproducción (la serialización vive en la máquina de estados de
   Core): se conserva el diseño actual.

## 8. Cambios de interfaz Core que se solicitan (no ejecutados)

Ninguno bloqueante para esta parte. Dos peticiones para el integrador:

1. **Primitiva de compuerta compartida para ensamblados CLI ↔ App.** Si se
   quiere eliminar la copia local de la liberación segura en
   `SapiSpeechEngine` (CLI), haría falta exponer un helper mínimo desde un
   ensamblado común (p. ej. `internal` visible vía `InternalsVisibleTo`, o
   un tipo público pequeño en Core). No se hizo por la prohibición de tocar
   Core y por no introducir API pública solo para 6 líneas.
2. **`ISpeechEngine.Stop()` sin token:** los adaptadores cancelan bien el
   trabajo *en curso*, pero no el *encolado* esperando la compuerta interna
   de síntesis (en Windows la lease de parada se toma tras la compuerta; el
   token del llamador sí lo cancela). Si el integrador quiere que un
   `Stop()` encolado nunca llegue a sintetizar, la vía limpia es que la
   operación encolada pase el token de parada a la espera de la compuerta;
   eso cambia la semántica observable de `Stop()` y merece una decisión de
   contrato en Core, no un parche local.

## 9. Archivos tocados en esta sesión

- Nuevos: `src/Lector.App/Speech/PlatformGate.cs`,
  `src/Lector.App/Speech/SpeechStreamCopier.cs`,
  `src/Lector.App/Speech/RotatingStopTokenSource.cs`,
  `tests/Lector.App.Tests/PlatformSpeechRefactorTests.cs`, este informe.
- Modificados: `src/Lector.App/Speech/MauiSpeechEngine.cs`,
  `WindowsSpeechSynthesizer.cs`, `AndroidSpeechSynthesizer.cs`,
  `AndroidAudioOutput.cs`, `WindowsAudioOutput.cs`,
  `src/Lector.Cli/SapiSpeechEngine.cs`,
  `src/Lector.Infrastructure/Voice/VoiceManager.cs` (solo
  `SelectDefaultAsync`),
  `tests/Lector.Infrastructure.Tests/EngineCoordinationTests.cs`
  (5 pruebas nuevas + rearmes en los dobles; ninguna prueba existente
  alterada en su comportamiento).
