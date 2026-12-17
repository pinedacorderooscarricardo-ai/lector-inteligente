# Refactor profundo de MainViewModel — informe (PROMPT 2)

Fecha: 2026-12-15 · Alcance ejecutado: `src/Lector.Presentation/**`,
`tests/Lector.App.Tests/{MainViewModel*.cs,CoordinationTests.cs,Fakes.cs}`.
Sin tocar `Lector.Core`, `Lector.Infrastructure`, `Lector.Cli`, `Lector.App/Speech`
ni ningún XAML. `MauiProgram.cs` y `MauiPlatformServices.cs` se auditaron y **no
necesitaron cambios** (la firma pública del ViewModel y el registro DI ya eran
correctos; ver «Cambios DI»).

No se reescribió el ViewModel desde cero: se conserva el mismo constructor, las
mismas 16 propiedades de comandos, todas las propiedades enlazadas y
`LoadVoicesAsync(bool)`. Los únicos cambios de firma son **parámetros opcionales
añadidos al final** (`CancellationToken ct = default`) en coordinadores y dos
métodos nuevos aditivos (`PauseAsync`/`ResumeAsync` en
`PlaybackPresentationCoordinator`, helpers `IsPlayingState`/`IsActiveState`/
`IsPaused` y clamps públicos en `ReaderSettingsCoordinator`): compatibles en
código fuente con todos los llamantes existentes.

---

## 1. Auditoría previa (mapa de responsabilidades)

### Estado antes de empezar

Baseline ejecutada antes de tocar código: **103 tests, 0 errores** (ver §7).
El primer intento de test falló al restaurar con
`'0x00' is an invalid start of a value` en `src/Lector.Core/obj/project.assets.json`
(bloqueo/edición paralela de otro agente sobre el mismo repo); se reintentó una
vez y compiló y pasó. Ese fallo no era de este alcance.

### Los 5 coordinadores: diagnóstico (no se recreó ninguno)

| Coordinador | Líneas antes | Diagnóstico |
|---|---|---|
| `PlaybackPresentationCoordinator` | 66 | Completo para glifo/etiqueta/toggle. Faltaba exponer el criterio de estado como fuente única y delegar pausa/reanudar. |
| `VoicePresentationCoordinator` | 303 | El más completo: carga con compuerta, reconciliación de voz guardada, selección con supersesión. Defectos: duplicaba el criterio «sonando» (y omitía `Initializing` al bloquear la carga), cargas forzadas concurrentes repetían la consulta, y una selección superada mientras se aplicaba anunciaba un éxito obsoleto. |
| `DocumentImportCoordinator` | 76 | Correcto pero sin protección ante resultados obsoletos: un pegado lento podía pisar un texto más nuevo (y viceversa con una importación). |
| `ProfilePresentationCoordinator` | 180 | Correcto; comparte por diseño la compuerta de selección de voces (prestada, no propia). Sin token de cancelación. |
| `ReaderSettingsCoordinator` | 90 | Correcto en carga/validación. Defecto serio: guardados concurrentes de la misma clave (fire-and-forget desde setters/Sliders) podían completar fuera de orden y dejar en disco el valor viejo. Rangos de clamp duplicados con el ViewModel. |

Veredicto: ninguno era un envoltorio vacío; eran parciales en concurrencia,
cancelación y fuente única de criterios. Se completaron, no se recrearon.

### MainViewModel antes (935 líneas)

- **Propiedades públicas:** 16 comandos (`Play, Pause, Resume, Stop, Paste,
  Import, RefreshVoices, ToggleAdvanced, TogglePlayback, New, Save, Duplicate,
  Delete, ApplyProfile, ZoomIn, ZoomOut`), colecciones `Voices`/`Profiles`,
  estado de pantalla (`Text, Status, Progress(_Text), CurrentText, IsBusy,
  ImportError/HasImportError, IsAdvancedExpanded/AdvancedToggleText,
  ShowWelcome, DocumentHeaderTitle/Meta, DocumentStatsText`), preferencias
  enlazadas (`CodeModeEnabled, SymbolsEnabled, SymbolMode, EmojiMode,
  NumberMode, CodeReadingMode, ReadingCulture, OfflineOnly(+Pill),
  ReadingRate/Volume/Pitch, ReaderZoom/FontSize/Text`), voz
  (`SelectedVoiceOption/Details, VoiceStatus`) y perfiles
  (`SelectedProfile/Details, ProfileName, ProfileStatus`), presentación del
  reproductor (`PlayButtonGlyph/Label/Text/Icon` delegando en el coordinador).
- **Dependencias inyectadas:** `ReadingCoordinator`, `ISpeechPlaybackEngine`,
  `IVoiceCatalog`, `IPreferencesStore`, `IDocumentImportService`,
  `IVoiceProfileStore` (obligatorias) + opcionales `pasteText/pickFile`
  delegados, `dispatch`, `isMainThread`, `IClipboardService`,
  `IFilePickerService`, `IUiDispatcher`. Los coordinadores **no** se inyectan:
  el ViewModel los construye (son lógica de presentación pura sobre servicios
  ya inyectados; correcto y sin coste de DI).
- **Eventos/suscripciones:** `catalog.ErrorOccurred`, `playback.StatusChanged`,
  `playback.ErrorOccurred` (delegados guardados para desuscribir) y
  `ReaderSettings.SaveFailed`. `Dispose()` ya desuscribía los cuatro.
- **Operaciones async:** play/pause/resume/stop/toggle, paste, import (con
  `IsBusy`), refresh de voces, selección de voz (desde el setter), cambio de
  `OfflineOnly` (recarga fire-and-forget), guardado de cada preferencia
  (fire-and-forget por setter), aplicar perfil. Todo envuelto en `SafeAsync`.
- **Estado compartido/duplicado detectado:**
  1. Criterio «reproduciendo» repetido en tres sitios con diferencias:
     `PlaybackPresentationCoordinator.IsPlaying` (incluye `Initializing`),
     el motor de `PauseCommand.CanExecute` en el ViewModel (**excluía
     `Initializing`**) y copias privadas en `VoicePresentationCoordinator`
     (su bloqueo de carga también excluía `Initializing`).
  2. Rangos de ajuste (rate/volume/pitch/zoom) escritos dos veces: en los
     setters del ViewModel y en la carga de `ReaderSettingsCoordinator`.
  3. El ViewModel llamaba directamente a `_playback.PauseAsync/ResumeAsync`
     pese a tener ya el coordinador de presentación del reproductor.
- **Concurrencia detectada:**
  1. Ningún comando asíncrono impedía la reentrada: doble clic en
     Importar/Reproducir/Pegar lanzaba la operación dos veces (`Execute` no
     re-chequea `CanExecute` por diseño, y no había otra guarda).
  2. Sin `CancellationToken` en ninguna llamada de Presentation, pese a que
     todos los contratos de Core aceptan `ct`: `Dispose` no cancelaba nada en
     vuelo (una carga de voces o una importación podían tocar la UI cerrada).
  3. Guardados de preferencias fuera de orden (ver tabla de coordinadores).
  4. Pegado/importación sin descarte de resultados obsoletos.
  5. `Play/Pause/Resume/Stop/Toggle` no refrescaban los glifos si la operación
     lanzaba antes de que el motor emitiera `StatusChanged`.
- **Consumidores externos (verificados):** XAML de `MainPage.xaml` y
  `SettingsPage.xaml` (mismos bindings, sin cambios), `MainPage.xaml.cs` y
  `SettingsPage.xaml.cs` (`LoadVoicesAsync()`, `Status`, `VoiceStatus`),
  `MauiProgram.cs` (factoría del ViewModel con servicios de plataforma),
  y las 9 clases de test de `Lector.App.Tests` (103 tests).

### Desacoplamiento MAUI (ya correcto, se mantiene)

`Lector.Presentation.csproj` referencia solo Core+Shared. No hay
`Microsoft.Maui`, `Clipboard`, `MainThread` ni `FilePicker` en Presentation
(verificado por grep): entran por `IClipboardService`, `IFilePickerService`,
`IUiDispatcher` (`Platform/PlatformServices.cs`, 3 interfaces reales y mínimas)
con adaptadores en `Lector.App/Platform/MauiPlatformServices.cs`, e
`ICommand` propio (`ViewModelCommand`) en vez del de MAUI. No se añadió ninguna
interfaz innecesaria.

---

## 2. Problemas originales corregidos

1. **Sin anti-duplicado:** doble ejecución de cualquier comando async duplicaba
   la operación (dos selectores de archivo, dos peticiones de reproducción).
2. **Sin cancelación:** `Dispose` desuscribía pero no cancelaba; ningún token
   llegaba a catálogo/motor/documentos/perfiles/preferencias.
3. **Criterio de estado triplicado y divergente** (incluida la omisión de
   `Initializing` en `PauseCommand` y en el bloqueo de carga de voces).
4. **Resultados obsoletos anunciados:** una selección de voz superada durante su
   aplicación escribía «Voz aplicada» de la voz vieja; un pegado lento pisaba
   texto más nuevo; cargas forzadas concurrentes repetían la verificación.
5. **Guardados de preferencias fuera de orden** al arrastrar Sliders
   (fire-and-forget concurrentes sobre la misma clave).
6. **UI de reproducción sin refrescar** si pause/resume/play/stop lanzaban.
7. **Rangos de clamp duplicados** entre ViewModel y coordinador de ajustes.

## 3. Cambios por componente

### `PlaybackPresentationCoordinator` (66 → 79)
- `IsPlayingState`/`IsActiveState` estáticos: fuente única del criterio;
  `IsPlaying`/`HoldsVoice` delegan en ellos. Nueva `IsPaused`.
- `PauseAsync(ct)`, `ResumeAsync(ct)`, `StopAsync(ct)` y `ToggleAsync(play, ct)`
  propagan el token. El ViewModel ya no toca el motor directamente para estas
  acciones (solo conserva la suscripción a sus eventos).

### `ReaderSettingsCoordinator` (90 → 138)
- `ClampReadingRate/Volume/Pitch/ReaderZoom` públicos: única definición de
  rangos (rechazan NaN/∞ al valor 1.0; zoom redondea a 0.1). Los usa la carga
  y los setters del ViewModel.
- `SaveAsync(key, value, ct)`: escrituras serializadas con compuerta propia y
  versión por clave; un guardado intermedio superado mientras espera se omite.
  La cancelación se propaga (no se traduce a «error al guardar»); el resto de
  fallos sigue yendo a `SaveFailed` sin tumbar la app.
- `ConfigureAwait(false)` solo aquí (sin estado de UI; el fallo se publica por
  evento y el ViewModel lo despacha a su hilo). El resto de Presentation
  mantiene la continuación en el hilo de UI que exige XAML.

### `VoicePresentationCoordinator` (303 → 336)
- Usa los helpers estáticos de estado (fuera las copias privadas).
- El bloqueo de carga usa el criterio completo: con `Initializing` ya no se
  enumeran voces (antes `Initializing` colaba la consulta).
- Cargas concurrentes: si una carga termina mientras otra (también forzada)
  espera la compuerta **y con el mismo filtro offline**, la segunda comparte el
  resultado (`Skipped`) en vez de repetir la síntesis de verificación. Con
  distinto filtro no comparte.
- Selección superada tras aplicar: no anuncia el éxito obsoleto; devuelve
  `Superseded` y la selección vigente aplica y anuncia la suya.
- Token en `LoadAsync`/`ApplyRestoredAsync`/`SelectAsync` (compuerta, catálogo
  y selección); `OperationCanceledException` se propaga, no se disfraza de error.

### `DocumentImportCoordinator` (76 → 120)
- Pegar e importar comparten compuerta + secuencia monotónica: al terminar, si
  llegó una operación más nueva, el resultado tardío se descarta
  (`Unchanged`/`Cancelled`) en vez de pisar el estado vigente.
- Token en ambas; la espera al portapapeles/selector se abandona con
  `WaitAsync(ct)` sin cancelar la tarea nativa subyacente (su resultado
  simplemente no se aplica). La cancelación no se traduce a error de usuario.

### `ProfilePresentationCoordinator` (180 → 186)
- Token en `ApplyAsync` (compuerta prestada y `ApplyProfileAsync`); la
  cancelación se propaga en vez de convertirse en «no se pudo aplicar».
- Documentado que la compuerta de selección es prestada (dueña:
  `VoicePresentationCoordinator`) y aquí nunca se libera ni se dispone.

### `ViewModelCommand` (48 → 67)
- Guarda anti-reentrada para comandos async: mientras una ejecución está en
  vuelo, `Execute` repetidos se ignoran; al completar (éxito o fallo envuelto
  por el creador) vuelve a aceptar. No comprueba `CanExecute` (semántica previa:
  XAML ya lo hace y las pruebas invocan directamente). Los síncronos no cambian.

### `MainViewModel` (935 → 997)
- `CancellationTokenSource _lifetimeCts` creado por el ViewModel (su dueño) y
  cancelado en `Dispose` tras desuscribir los 4 eventos. Se pasa a: guardado de
  las 12 preferencias, selección de voz, aplicar perfil, carga/restauración de
  voces, play (al `ReadingCoordinator`), pause/resume/stop/toggle, paste e
  import. **No se dispone la fuente**: las continuaciones en vuelo aún pueden
  sostener el token y disponerla las haría fallar con
  `ObjectDisposedException` en vez de completar la cancelación; es terminal
  (singleton) y sin handle si nunca se espera sincrónicamente sobre él.
- `PauseCommand`/`ResumeCommand` usan el coordinador; `CanExecute` de pausa usa
  `IsPlaying` (incluye `Initializing`) y el de reanudar `IsPaused`.
- `PauseAsync`/`ResumeAsync`/`StopAsync`/`TogglePlaybackAsync`/`PlayAsync`
  refrescan la UI de reproducción en `finally` (también si lanzan).
- Setters numéricos usan los clamps del coordinador de ajustes.
- `OnPropertyChanged` no notifica tras `Dispose` (los campos siguen cambiando;
  nadie recibe eventos sobre controles cerrados).
- Semáforos de coordinadores tampoco se disponen, deliberadamente: solo se usan
  con `WaitAsync` (no crean handle) y disponerlos con operaciones en vuelo
  rompería esas operaciones; su vida es la del ViewModel singleton. La
  compuerta compartida voz↔perfiles tiene una sola dueña
  (`VoicePresentationCoordinator`).

### Dependencias eliminadas
- El ViewModel ya no llama a `ISpeechPlaybackEngine.PauseAsync/ResumeAsync`
  directamente (vía coordinador único) ni redefine criterios de estado/rangos.
- Ninguna dependencia de constructor se eliminó: la firma se conserva por
  compatibilidad con `MauiProgram` y las pruebas; el catálogo sigue siendo
  necesario en el ViewModel para suscribir errores y para la voz por defecto
  al reproducir (estado vivo que comparte con el coordinador de voces, sin copia).

### Cambios DI
**Ninguno.** La factoría de `MauiProgram.cs` (servicios de plataforma reales) y
los adaptadores de `MauiPlatformServices.cs` eran y siguen siendo correctos; no
se tocaron. El integrador no tiene que resolver nada de DI.

## 4. Archivos

Nuevos (en mi propiedad):
- `tests/Lector.App.Tests/MainViewModelLifecycleTests.cs` (179 líneas, 9 tests)
- `docs/informes/refactor-mainviewmodel.md` (este informe)

Modificados:
- `src/Lector.Presentation/ViewModels/MainViewModel.cs` (935 → 997)
- `src/Lector.Presentation/Coordination/PlaybackPresentationCoordinator.cs` (66 → 79)
- `src/Lector.Presentation/Coordination/VoicePresentationCoordinator.cs` (303 → 336)
- `src/Lector.Presentation/Coordination/DocumentImportCoordinator.cs` (76 → 120)
- `src/Lector.Presentation/Coordination/ProfilePresentationCoordinator.cs` (180 → 186)
- `src/Lector.Presentation/Coordination/ReaderSettingsCoordinator.cs` (90 → 138)
- `src/Lector.Presentation/Input/ViewModelCommand.cs` (48 → 67)
- `tests/Lector.App.Tests/CoordinationTests.cs` (316 → 597; +18 tests)
- `tests/Lector.App.Tests/MainViewModelPlaybackTests.cs` (254 → 292; +2 tests)
- `tests/Lector.App.Tests/Fakes.cs` (318 → 323; `FakePreferences.SetGates`
  por-escritura para poder probar el orden de guardado, conservando `SetGate`)

Sin cambios: `PlatformServices.cs` (27), `GlobalUsings.cs` (3),
`Lector.Presentation.csproj`, todos los XAML, `MauiProgram.cs`,
`MauiPlatformServices.cs`.

## 5. Pruebas añadidas (26; ninguna eliminada: 103 → 129)

De comportamiento, con `TaskCompletionSource` como señal (sin esperas
arbitrarias; el único `Wait.UntilAsync` nuevo repite el patrón acotado ya
existente del repo para continuaciones fire-and-forget):

- **Ciclo de vida (`MainViewModelLifecycleTests`, 9):** Dispose desuscribe
  catálogo y reproductor; Dispose idempotente y sin notificaciones tras el
  cierre; Dispose cancela una carga de voces en vuelo y una importación en
  vuelo (`IsBusy` vuelve a `false`, estado «Operación cancelada.»); doble
  `Execute` de Importar/Pegar/Reproducir/Actualizar-voces en vuelo ejecuta una
  sola vez; tras completar sí puede volver a ejecutar; un fallo async del
  portapapeles se traduce a `Status` sin escapar.
- **Coordinadores (`CoordinationTests`, 18):** clamps compartidos y no-finitos;
  guardados serializados con intermedio obsoleto omitido y último valor en
  disco; guardado con token cancelado no escribe; pegado obsoleto descartado;
  cancelación durante pegado e importación se propaga (no es error de usuario);
  `Initializing` cuenta como sonando y bloquea la carga de voces sin consultar;
  pausa/reanudar/detener delegan con token; cargas forzadas concurrentes
  comparten una consulta (mismo filtro) y no la comparten (distinto filtro);
  selección superada al aplicar no anuncia éxito obsoleto; carga con token
  cancelado no consulta; aplicar perfil con motor ocupado se rechaza igual que
  tocando; aplicar perfil con token cancelado no toca el almacén.
- **ViewModel (`MainViewModelPlaybackTests`, 2):** pausa habilitada en
  `Initializing`; pausa/reanudación refrescan glifos y `CanExecute` sin
  necesidad de evento `StatusChanged`, también ante el fake sin eventos.

La cobertura previa (inicialización y validación de preferencias, perfiles,
play/pause/resume/stop, voces e importación, cancelación simulada,
`PropertyChanged` y marshaling fuera del hilo principal) se conserva intacta
y en verde.

## 6. Líneas antes / después

| Archivo | Antes | Después |
|---|---|---|
| `ViewModels/MainViewModel.cs` | 935 | 997 |
| `Coordination/PlaybackPresentationCoordinator.cs` | 66 | 79 |
| `Coordination/VoicePresentationCoordinator.cs` | 303 | 336 |
| `Coordination/DocumentImportCoordinator.cs` | 76 | 120 |
| `Coordination/ProfilePresentationCoordinator.cs` | 180 | 186 |
| `Coordination/ReaderSettingsCoordinator.cs` | 90 | 138 |
| `Input/ViewModelCommand.cs` | 48 | 67 |
| `Platform/PlatformServices.cs` | 27 | 27 |
| **Total `src/Lector.Presentation`** | **1725** | **1923** |
| `tests/.../CoordinationTests.cs` | 316 | 597 |
| `tests/.../MainViewModelPlaybackTests.cs` | 254 | 292 |
| `tests/.../MainViewModelLifecycleTests.cs` | — | 179 |
| `tests/.../Fakes.cs` | 318 | 323 |

El crecimiento es guarda de concurrencia/cancelación documentada y pruebas;
no se movió lógica al ViewModel: la lógica nueva vive en los coordinadores.

## 7. Verificación real ejecutada

`dotnet` no está en el PATH de esta sesión; se usó el ejecutable local
respetando `global.json` (SDK 10.0.404). Comando exacto, ejecutado desde la
raíz del repo, en dos tandas (baseline antes de tocar código y final):

Baseline (antes de los cambios):
`& "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" test tests/Lector.App.Tests/Lector.App.Tests.csproj`
→ `Correctas! - Con error: 0, Superado: 103, Omitido: 0, Total: 103`
(tras un primer intento fallido por `project.assets.json` corrupto por edición
paralela ajena, reintentado una vez como prescribe el encargo).

Final (después de todos los cambios, misma invocación):
→ `Correctas! - Con error: 0, Superado: 129, Omitido: 0, Total: 129`

No se ejecutó restore/build de solución completa ni builds Android/Windows
(integración final del coordinador). No se borró ninguna prueba. Grep de
control sobre `src/Lector.Presentation`: sin `.Result`, sin `.Wait()`, sin
`Task.Run`, sin `lock` con `await` dentro, sin referencias a MAUI
(`ConfigureAwait(false)` solo en el coordinador de ajustes, justificado arriba;
el ViewModel lo evita expresamente para volver al hilo de UI).

## 8. Riesgos pendientes / notas para el integrador

1. **Doble clic durante el arranque de reproducción:** con la guarda
   anti-reentrada, un segundo toque en el botón de reproducción mientras
   `PlayAsync` sigue en vuelo se ignora (no se encola como pausa). Si el motor
   tarda en preparar, el usuario usa Detener o Pausar (comandos distintos, no
   bloqueados). Es el comportamiento estándar tipo `AsyncRelayCommand`
   (`AllowConcurrentExecutions=false`); si se prefiere encolar toggles, es un
   cambio acotado en `PlaybackPresentationCoordinator`.
2. **CTS y semáforos no dispuestos, a propósito** (documentado en el código):
   vida de singleton; disponerlos con operaciones en vuelo causaría
   `ObjectDisposedException`. Si algún día el ViewModel deja de ser singleton,
   habrá que hacerlos `IAsyncDisposable` y drenar antes de disponer.
3. **Pegar/importar comparten secuencia «última intención gana»:** si se inicia
   un pegado mientras una importación espera al selector, la importación se
   descarta al volver. En la UI real el selector nativo es modal y no se puede
   pulsar Pegar a la vez; el caso es programático y el comportamiento es
   coherente (vale la acción más reciente).
4. **Sin cambios de API bloqueantes:** nada que resolver en DI ni en XAML. Los
   únicos añadidos son parámetros opcionales `ct` al final de métodos de
   coordinadores y miembros nuevos; `MainViewModel` conserva constructor,
   comandos y `LoadVoicesAsync(bool)`.
5. **Pendiente de integración (coordinador):** build de solución y builds
   Android/Windows no ejecutados aquí por instrucción expresa; el primer
   intento de restore fue víctima de la corrupción paralela de `obj/` ya
   relatada, sin relación con este alcance.

## 9. Verificación integrada final (2026-12-15, integrador)

`scripts/verificar.ps1`: restore `--locked-mode` ×9 ✅; builds
`-warnaserror` 0/0 en Shared, Core, Infrastructure, Presentation, CLI,
**App Windows** y **App Android** ✅. Las cuatro suites tras corregir una
prueba nueva del integrador en Core (sin relación con Presentation):

| Suite | Resultado |
|---|---|
| `Lector.App.Tests` | `Con error: 0, Superado: 134, Total: 134` (129 de esta mitad + 5 de plataforma del PROMPT 3) |
| `Lector.Core.Tests` | `Con error: 0, Superado: 566, Total: 566` |
| `Lector.Infrastructure.Tests` | `Con error: 0, Superado: 166, Total: 166` |
| `Lector.Cli.Tests` | `Con error: 0, Superado: 28, Total: 28` |

`comprobar-capas.ps1` completo y correcto, incluida la pureza de
Presentation sin MAUI. Total: **894/894** (base previa: 755). El punto 5
queda así cerrado; los riesgos 1-4 permanecen como estaban documentados.
