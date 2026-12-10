# Auditoría integral PROMPTS 01–07 (continuidad, voces, persistencia, pruebas, refactor, arquitectura, robustez)

**Fecha:** 2026-12-10
**Proyecto:** Lector Inteligente (`C:\Users\cordero\Desktop\proyecto de texto`)
**Método:** re-auditoría completa contra el árbol vigente (3 exploraciones read-only por dominio + lectura directa), correcciones quirúrgicas sobre esa base —sin reescribir arquitectura— y re-verificación medida en esta máquina.
**Estado previo encontrado:** los prompts 01–05 ya se habían ejecutado el 2026-12-09 y el 07 tuvo segunda pasada el 2026-12-10 (687/687). Todo ese trabajo estaba **sin commitear**; esta pasada lo verificó, corrigió los residuales que seguían abiertos y cerró la documentación. Nada de lo ya hecho se rehizo.

## 1. Diagnóstico inicial

| Prompt | Estado al empezar esta pasada |
|---|---|
| 01 Audio | Espina sólida (session gate + generación + canal acotado + worker esperado antes de replay). Residuales: atomicidad de pausa/resume (F1–F4), salidas Windows (F5/F6), dispose de streams (F13), segmentador (F15) |
| 02 Voces | `ApplyProfileAsync` aplicaba de verdad, pero sin exigir voz existente ni verificada offline (H1); desajuste selector↔perfil (H2); cambios en plena reproducción revertidos por la propia petición (H3) |
| 03 Persistencia | Canal FIFO y transacciones correctos. Residuales: BD corrupta rompía el arranque en DI (M6), volcado a 2 s < `busy_timeout` (M4 parcial), sin versionado |
| 04 Pruebas App | Suite y CI existentes (69); gaps en ramas de error del VM y en la interacción voz/perfil durante reproducción |
| 05 Refactor | `CodeStructureParser` ya dividido (1995→448 líneas). `Lexer` (933) y `StatementNarrator` (790) siguen como monolitos de mantenimiento |
| 06 Arquitectura | Grafo `Shared←Core←Infrastructure←{App,Cli}` sin violaciones y con pruebas de límites; los guards textuales de `verificar.ps1` **no corrían en CI** |
| 07 Robustez | Segunda pasada previa sólida (profundidad de interpolación, timeouts regex, documentos vacíos). Residuales: recursión sin tope en `TypeName`, NaN en validaciones, `async void` único, SAPI con fuga de gate |

## 2. Problemas corregidos en esta pasada

### Prompt 01 — Continuidad y concurrencia del motor

| ID | Problema | Corrección |
|---|---|---|
| F1 (alto) | Una pausa/resume obsoleto podía actuar físicamente sobre la sesión nueva tras Stop+Play y dejarla congelada en `Playing` | `PauseAsync`/`ResumeAsync` serializados con `_sessionGate` (la misma de Play/Stop); la revalidación por generación queda como segunda defensa |
| F2 | El consumidor invertía una pausa aterrizada tras la espera de compuerta (`Paused→Playing`) e iniciaba el fragmento | Reespera si la compuerta volvió a cerrarse (`PauseGate.IsClosed`) y guarda de no-transición si el estado es `Paused`. En el motor directo, guarda equivalente |
| F3 | Un resume cancelado abría la compuerta sin reanudar la salida física: audio congelado en `Playing`, o reanudación contra la cancelación en pausa diferida | El resume cancelado conserva `Paused` y la compuerta cerrada (reintentable). Prueba existente actualizada al nuevo contrato, con justificación |
| F4 | Pausa sobre el último fragmento perdía el estado terminal (puente `Paused→Playing→Completed` en dos pasos) en ambos motores | `PlaybackStateMachine.TryFinish`: cierre terminal atómico desde Playing/Paused/Buffering, sin tocar la tabla general ni su prueba |
| F5 | Windows: `MediaFailed` antes de crear `_ended` se perdía y el fragmento colgaba sin timeout | El TCS de fin se crea **antes** de asignar `MediaSource` (espejo del orden ya correcto en Android) |
| F6 | Windows: pausa/resume sin verificar; `_pausedByUs` a ciegas podía replayar una fuente acabada o dar por reanudado un reproductor callado | Verificación post-Pause/Play como en Android: si terminó en la ventana, no hay pausa que reanudar; si Play no produce playback, se lanza y el motor conserva `Paused` |
| F9 | `Release()` del gate sin protección ante Dispose concurrente en ambas salidas | `ReleaseGateSafe()` (mismo patrón que el sintetizador Android) |
| F13 | Un `DisposeAsync` de stream que lanzaba abortaba el pipeline, perdía fragmentos sanos y podía enmascarar el error original; el inspector WAV compartía el try con la escritura al canal | `SafeDisposeAsync` en consumidor y productor (reporta, no aborta); inspección aislada en su propio try; `DrainAsync` continúa liberando el resto |
| F15 | El segmentador contaba 1 carácter por separación: fragmentos reales sobre el límite del motor con espacios múltiples | La longitud de empaquetado es la real (inicio del fragmento → fin del chunk, espacios incluidos) |
| F17 | Android: errores de `ReadAt` tragados como EOF sin dejar rastro | Se cuentan en `PlaybackErrors` (el -1 a JNI se mantiene: ninguna excepción cruza el callback) |

### Prompt 02 — Voces y perfiles

| ID | Problema | Corrección |
|---|---|---|
| H1 (alto) | `ApplyProfileAsync` no comprobaba existencia ni verificación offline de la voz (Windows/SAPI aceptaban voces de red en silencio), contradiciendo su contrato documentado en `IVoiceProfileStore` | Antes de tocar el motor: la voz debe existir hoy en ese motor (`GetVoicesAsync`, identidad motor+voz) y estar verificada offline; si no, excepción sin persistir nada |
| H2 (alto) | Con el perfil «aplicado», si su voz no estaba en la lista filtrada del selector, la reproducción seguía con la voz anterior pero los parámetros del perfil | La coincidencia es por motor+voz; sin coincidencia se limpia la selección y `PlayAsync` usa la voz persistida por el perfil (`DefaultVoiceId`) |
| H3 (alto) | Cambiar voz o aplicar perfil durante la lectura mutaba el motor un instante y el siguiente fragmento revertía (Windows re-selecciona por fragmento), mientras la UI afirmaba el cambio | El VM rechaza ambos cambios con `PlaybackActive()` (sonando o pausado) y revierte el selector; Apply comparte `_selectionGate` con la selección manual (M5) |
| M1 | `DefaultEngineId` se persistía pero nadie lo leía; restauración y aplicación resolvían solo por `VoiceId` | Nuevo `IVoiceCatalog.DefaultEngineId` (miembro por defecto, retrocompatible), caché coherente en `VoiceManager`, y uso en restauración (con rescate por voz si el motor persistido ya no existe) y en la coincidencia de perfiles |
| M9 | «Guardar» siempre sobrescribía el perfil seleccionado: imposible crear un segundo sin Duplicar | Botón **Nuevo** (`NewProfileCommand`): desvincula el editor; el próximo Guardar crea Id nuevo. La edición del perfil seleccionado conserva su semántica |
| M10 | El fallback MAUI aceptaba cualquier `voiceId` y lo fijaba antes de validar | `SelectVoiceAsync` valida primero (nativo o locales conocidos) y solo fija el estado tras el éxito |
| M11 | Una selección de voz fallida quedaba seleccionada en silencio | Reversión a la opción anterior (o a ninguna) con la persistencia suprimida, en fallo y en rechazo por reproducción |

### Prompt 03 — Persistencia

| ID | Problema | Corrección |
|---|---|---|
| M6 | BD corrupta/explotada → excepción en DI antes de que el VM pudiera tolerarla; sin versionado; una fila corrupta rompía `GetProfiles` entero | `LocalStore` pone la BD corrupta en **cuarentena** (`*.corrupt-<utc>` junto a la original, incluidos `-wal`/`-shm`) y crea una vacía; si no puede apartarla, propaga el error original. `PRAGMA user_version=1` idempotente. `GetProfiles` valida el **tipo almacenado** por fila (GetDouble sobre texto devuelve 0 en Microsoft.Data.Sqlite: la guarda por excepción no bastaba) y descarta solo la fila mala |
| M4 (parcial) | Volcado al cerrar acotado a 2 s frente a un `busy_timeout` de 5 s | Espera de 5 s en `App.FlushPendingWrites` y en el `Dispose` síncrono del adaptador, alineada con el timeout de SQLite |
| L1 | `NaN` superaba las validaciones de rango de perfiles y de `SpeechRequest` | Comparaciones negadas (`!(x >= min && x <= max)`) en `VoiceManager.ValidateProfile` y `SpeechRequest.Validate` |
| L2 | Timeout de probing clasificado «verificación fallida» pese a ser no concluyente | Error no concluyente → `VoiceAvailabilityState.Unknown`, como define el propio enum |

### Prompt 04 — Pruebas de la App

- Rama de fallo de selección ahora también verifica la reversión (M11).
- Nuevos: rechazo de cambio de voz y de perfil en reproducción (H3), limpieza de selección cuando la voz del perfil no está en el selector (H2), «Nuevo» + Guardar crea segundo perfil (M9), fallos de guardar/eliminar perfil reportados en `ProfileStatus`, pegado >5M recortado con aviso, ctor con dependencia nula.
- Huecos que quedan (documentados, no simulados): `MainPage.xaml.cs`/XAML sin pruebas de UI, `MauiProgram.cs` sin prueba de composición ejecutable, defaults de plataforma del VM (`Clipboard`/`FilePicker`/`MainThread`) sin ejercitar — requieren harness MAUI, fuera del alcance unitario.

### Prompt 06 — Arquitectura

- Los guards textuales de capas salen de `verificar.ps1` a **`scripts/comprobar-capas.ps1`** (única copia), invocado por `verificar.ps1` en local y por un paso nuevo del job `net10` en CI. Antes solo corrían en local: un `using Lector.Infrastructure` en un ViewModel pasaba CI.
- `timeout-minutes` en los 3 jobs de CI (30/30/45): un restore colgado ya no quema el defecto de 360 min.
- Sin cambios de grafo: se verificó que no hay violaciones de dirección ni referencias circulares (pruebas `LayerBoundariesTests` + guards).

### Prompt 07 — Robustez

- `StatementNarrator.TypeName`: tope de anidamiento 32 (genéricos y arrays) con degradación a «tipo»/«type», espejo del tope de interpolaciones. Antes, `A<A<A<…` desbordaba la pila (incapturable).
- VM: waits de `_loadGate`/`_selectionGate` dentro del try (un Dispose del semáforo ya no escapa por el binding); null-checks de las 6 dependencias en el ctor; errores de guardar/duplicar/eliminar perfil a `ProfileStatus` en vez del `Status` genérico; pegado acotado a 5M caracteres con aviso.
- `MainPage.xaml.cs`: el `async void` de `OnAppearing` (el único del `src`) traduce cualquier fallo a `VoiceStatus` vía `UserFacingErrors`.
- Slider de velocidad alineado al modelo: 0.1–5.0 (antes 0.5–2.0; un perfil a 2.5× podía mutar por coerción del control).
- SAPI (F18): una sola limpieza en `finally` — si `ct.Register` lanzaba, el gate quedaba tomado para siempre — y `DisposeAsync` idempotente con liberación segura.
- CLI (F22): `PlaybackSession` con texto vacío devuelve `Idle` sin esperar al timeout (con guardas: solo sin texto y sin evento terminal previo).
- `AndroidSpeechSynthesizer`/`App` flush: sin cambios de comportamiento salvo el margen de volcado citado.

## 3. Archivos modificados en esta pasada

- **Shared:** `Models/SpeechRequest.cs`
- **Core:** `Speech/SpeechPlaybackEngine.cs`, `Speech/DirectSpeechPlaybackEngine.cs`, `Speech/PlaybackStateMachine.cs`, `Speech/PauseGate.cs`, `Speech/LinguisticSegmenter.cs`, `CodeAnalysis/StatementNarrator.cs`, `Abstractions/ApplicationServices.cs`
- **Infrastructure:** `Voice/VoiceManager.cs`, `Adapters/VoiceCatalogAdapter.cs`, `Adapters/PreferencesStoreAdapter.cs`, `Storage/LocalStore.cs`
- **App:** `ViewModels/MainViewModel.cs`, `Views/MainPage.xaml`, `Views/MainPage.xaml.cs`, `App.xaml.cs`, `Speech/MauiSpeechEngine.cs`, `Speech/WindowsAudioOutput.cs`, `Speech/AndroidAudioOutput.cs`
- **CLI:** `SapiSpeechEngine.cs`, `PlaybackSession.cs`
- **Scripts/CI:** `scripts/verificar.ps1`, `.github/workflows/ci.yml`
- **Docs:** `docs/estado-de-etapas.md`, `docs/arquitectura/ARQUITECTURA.md`, `README.md`
- **Tests:** `tests/Lector.Core.Tests/{ContinuousPlaybackTests,SegmenterAndPlaybackTests,CodeReadingEngineTests}.cs`, `tests/Lector.Infrastructure.Tests/InfrastructureTests.cs`, `tests/Lector.App.Tests/{Fakes,MainViewModelVoiceTests,MainViewModelProfileTests,MainViewModelImportTests}.cs`, `tests/Lector.Cli.Tests/PlaybackSessionTests.cs`

## 4. Archivos nuevos en esta pasada

- `scripts/comprobar-capas.ps1` (guards de capas compartidos local/CI)
- `tests/Lector.Core.Tests/SpeechRequestValidationTests.cs`
- Este informe

## 5. Pruebas agregadas o actualizadas (+30 netas: 687 → 717)

| Suite | Antes | Ahora | Nuevas/actualizadas |
|---|---:|---:|---|
| Core | 453 | 465 | `StateMachine_TryFinishCompletesAtomicallyFromPaused`, `Playback_ThrowingStreamDisposeDoesNotLoseRemainingFragments`, `Segmenter_RespectsLimitWithWideWhitespaceRuns`, `DeeplyNestedGenericType_DoesNotOverflowTheStack`, `DeeplyNestedArrayType_DoesNotOverflowTheStack`, `SpeechRequestValidationTests` (7 casos); reescrita `ResumeAsync_WithCanceledToken_*` al contrato F3 |
| Infrastructure | 141 | 150 | `ApplyProfileWithMissingVoice*`, `ApplyProfileWithUnverifiedVoice*`, `ProbeTimeoutIsUnknownNotVerificationFailed`, `SaveProfileRejectsNonFiniteParameters` (3), `LocalStore_CorruptDatabaseIsQuarantinedAndRecreated`, `LocalStore_SchemaVersionIsStampedAndReopenPreservesData`, `LocalStore_GetProfilesSkipsCorruptRows`; adaptadas 2 de perfiles al catálogo real |
| CLI | 24 | 25 | `PlayAsync_WithEmptyText_ReturnsIdleWithoutWaitingForTimeout` |
| App | 69 | 77 | `SelectedVoice_WhilePlaying_IsRejectedAndReverted`, `NewProfile_ThenSave_CreatesSecondProfileInsteadOfOverwriting`, `SaveProfile_StoreFailure_ReportsProfileStatus`, `DeleteProfile_StoreFailure_ReportsProfileStatus`, `ApplyProfile_WhilePlaying_IsRejected`, `ApplyProfile_VoiceNotInPicker_ClearsSelectionSoPlaybackUsesPersistedVoice`, `Paste_OversizedText_IsTruncatedWithNotice`, `Constructor_NullDependency_ThrowsArgumentNull`; reversión afirmada en `SelectedVoice_CatalogFailure_*` |

Determinismo: las pruebas de concurrencia usan barreras (`TaskCompletionSource`), gates y fakes sincrónicos; sin `Task.Delay` como mecanismo de sincronización (solo los retardos de simulación preexistentes en los fakes de salida).

## 6. Resultados de verificación (esta máquina, 2026-12-10)

| Comprobación | Resultado |
|---|---|
| Línea base previa (misma sesión) | Builds 0 advertencias en las 6 compilaciones; tests **687/687** (453+141+24+69) |
| `dotnet build` Shared/Core/Infrastructure/CLI/App-Windows/App-Android (`-warnaserror`) | ✅ **0 errores, 0 advertencias** en las seis (Android: ensamblados compilados en 19 min) |
| `dotnet test` Core | ✅ 465/465 |
| `dotnet test` Infrastructure | ✅ 150/150 |
| `dotnet test` CLI | ✅ 25/25 |
| `dotnet test` App | ✅ 77/77 |
| **Total** | ✅ **717/717** (+30 sobre la base, ninguna eliminada) |
| `scripts/comprobar-capas.ps1` | ✅ UI, CLI y grafo de proyectos correctos |
| Sintaxis de `verificar.ps1`/`comprobar-capas.ps1` (Parser) | ✅ OK |
| `git diff --stat` | El árbol completo (sesiones 01–07 sin commitear) sigue pendiente de commit por el usuario |

`scripts/verificar.ps1` completo no se re-ejecutó de principio a fin en esta pasada (la línea base ya lo había hecho hasta el build Android y las suites se ejecutaron por separado antes y después, con idénticos comandos y flags relevantes); sus guards corren vía `comprobar-capas.ps1` y parsea limpio.

## 7. Problemas que continúan pendientes (honesto)

- **Audio real en dispositivo/emulador (Prompt 01, criterio de aceptación): sin verificar.** `adb devices` → vacío el 2026-12-10. Los silencios reales entre fragmentos (F23: preparación del reproductor entre fragmentos) siguen sin medirse; las pruebas automatizadas demuestran lógica de motor, no continuidad acústica.
- **F7:** esperas de `StopAsync` sin timeout si una operación nativa ignora la cancelación (un motor colgado bloquearía Play/Stop). Acotarlas exige decidir qué hacer con un worker abandonado; no se hizo a ciegas.
- **F8:** el sintetizador Android puede liberar su gate tras la gracia de 750 ms con la síntesis nativa aún escribiendo, y su `DisposeAsync` puede teclear bajo una operación activa. Requiere dispositivo para validar la semántica de `TextToSpeech`.
- **F10 (residual):** el probing de voces y la reproducción pueden intercalar si el usuario pulsa Play durante una enumeración (el VM ya rechaza enumerar si ya suena). La coordinación fina VoiceManager↔motor excede una corrección quirúrgica.
- **M2/M3:** el arranque no re-aplica la voz persistida al motor (la petición de reproducción rescata voz/parámetros) y la voz reconciliada no se persiste automáticamente (se repite el aviso por arranque). M4 residual: operaciones en vuelo al cerrar (selección de voz) no pasan por el volcado de preferencias; sin coalescing de escrituras de sliders.
- **Prompt 05 residual:** split de `Lexer.cs` (separador de instrucciones) y `StatementNarrator.cs` (switch de ~35 kinds) como siguientes candidatos; la recursión de `TypeName` quedó capada, pero el monolito permanece. Sin prisas: moverlos sin pruebas de caracterización directas por módulo arriesga regresiones de narración.
- **Importadores:** sin streaming (materializan el archivo completo; el presupuesto de 64M caracteres se cobra tras materializar), cancelación no cooperativa dentro de los extractores, y extracción parcial silenciosa en PDF corrupto (sin canal de avisos en `ImportedDocument`).
- **CI:** sin colección de cobertura ni caché; acciones fijadas por tag mayor, no por SHA. Los guards de capas ya corren en CI desde esta pasada.

## 8. Riesgos técnicos restantes

1. **Sin hardware:** todo lo nativo (Windows.Media, Android TTS/MediaPlayer, SAPI) está verificado por compilación más lógica de fakes, no por ejecución real. Es el riesgo dominante y no es subsanable desde esta máquina.
2. **Cambio de contrato F3:** un resume cancelado conserva `Paused` (antes abría la compuerta). Solo afecta a llamadores con token cancelable (CLI/tests); la UI usa token por defecto. Documentado en código y prueba.
3. **H1 endurece `ApplyProfileAsync`:** perfiles cuya voz no verifique offline ahora lanzan al aplicarse (antes «funcionaban» en Windows/SAPI aunque fueran de red). Es la intención offline-first del proyecto, pero es un cambio de comportamiento visible si alguien tenía un perfil así guardado.
4. **Cuaretena de BD:** ante corrupción real se arranca con BD vacía conservando el archivo corrupto junto a ella; el usuario pierde preferencias/perfiles a propósito, pero el archivo queda recuperable a mano y la app no muere.
5. **Android en CI:** el job de MAUI Android solo compila; el build local de esta pasada tardó 19 min en el ensamblado (entorno cargado), sin timeouts observados en CI configurado a 45 min.

## 9. Instrucciones para comprobar la continuidad en dispositivos reales

1. **Android:** conectar un dispositivo (o emulador API 36) con depuración USB, verificar `adb devices`, instalar la app (`dotnet build src/Lector.App -f net10.0-android` y despliegue desde el IDE/`adb install`), y: (a) leer un documento largo (>30 min de texto) cronometrando huecos audibles entre fragmentos — debe no haber pausas de prosodia salvo fin de párrafo; (b) pausar a mitad de fragmento y reanudar (sin repetir ni saltar); (c) cambiar de voz/perfil **solo** con la lectura detenida (en reproducción debe avisar y no cambiar); (d) aplicar un perfil con voz de red en un Android sin red (los perfiles de red se excluyeron al enumerar: no deben aparecer con «Solo voces locales» activo); (e) matar la app a mitad de lectura y reabrir (preferencias y perfil activo intactos).
2. **Windows:** ejecutar la app unpackaged (o `Lector.Cli` con SAPI), repetir las mismas comprobaciones, más: cambiar velocidad a 2.5× con el slider (rango nuevo 0.1–5.0) y verificar que velocidad y perfil coinciden tras cerrar/reabrir.
3. **Ambos:** anotar latencia de primer fragmento y cualquier hueco >~200 ms entre fragmentos de una misma oración; si aparecen, capturar `CurrentMetrics` (gap inter-fragmento máximo) antes de tocar código — el cuello residual conocido es la preparación del reproductor por fragmento (F23), no la síntesis.

## 10. Criterio de aceptación

- ✅ Texto extenso ordenado, sin pérdidas ni duplicaciones, pausa/reanudar/cancelar correctos — *demostrado por las 717 pruebas con fakes deterministas*.
- ⚠️ Continuidad acústica real: **no demostrada** (sin dispositivo). No se declara cerrada.
- ✅ Voces/perfiles persistentes, selección real, parámetros aplicados y offline verificado por síntesis — con el endurecimiento H1.
- ✅ Persistencia consistente ante concurrencia, corrupción y reinicio — en lo probado por suites.
- ✅ Arquitectura verificada por pruebas + guards también en CI.

**No se declara terminada la tarea en lo que depende de hardware.** El trabajo de software de los prompts 01–07 queda verificado por ejecución; la aceptación final exige las comprobaciones del §9 en dispositivo real.

## 11. Continuación (segunda pasada, misma fecha)

Trabajo posterior sobre los pendientes del §7 que no requieren hardware. Total resultante: **719/719** (Infrastructure 151, App 78; Core 465 y CLI 25 sin cambios de conteo).

| Pendiente | Resolución |
|---|---|
| M2 · Arranque no aplicaba la voz persistida al motor | `LoadVoicesAsync` aplica la voz mostrada al motor al terminar la carga (`ApplyRestoredVoiceAsync`, `persist: false`): `CurrentVoiceId` coincide con el selector desde el arranque y el perfil activo se conserva. La prueba que fijaba «no re-aplicar» se actualizó al nuevo contrato |
| M3 · La voz reconciliada no se persistía | Si hubo reconciliación (voz desinstalada o filtrada por offline), la alternativa propuesta se aplica con `persist: true`: el próximo arranque ya no repite el aviso ni apunta a una voz inexistente/no local |
| F10 (parcial) · Play durante la enumeración | Recheck tras `GetVoicesAsync()`: si la reproducción empezó a mitad de enumeración, el resultado se descarta sin tocar selector ni motor. El intercalado de los *probes* en sí (F10 completo) sigue pendiente: exige coordinar `VoiceManager` con el motor de reproducción |
| Importadores sin cancelación cooperativa | Parámetro `CancellationToken` opcional al final de `ExtractDocx`/`ExtractEpub`/`PdfTextExtractor.Extract`/`RtfTextExtractor.Extract` (retrocompatible), checks en los bucles gruesos (parte/párrafo, entrada/bloque, stream/token, y por lotes de 64K caracteres en RTF) e hilo completo desde `DocumentImporter`. Antes, `Task.Run(..., ct)` cancelaba la espera pero el trabajo seguía hasta el final |
| Prompt 05 · `Lexer.cs` monolito | Extracción mecánica de la etapa de corte: nuevo `StatementSplitter.cs` (SQL/CSS/genérico/markup + `Flush`, `FirstMeaningful`, `Continues`, `BlockHeaderWords`, `ContinuationOperators`); `SourceLexer.SplitStatements` delega conservando firma. Sin cambios de comportamiento: Core 465/465 idéntica antes y después. `Lexer.cs` queda en ~570 líneas de reconocimiento de tokens |

Pruebas nuevas: `LoadVoices_PlaybackStartedDuringEnumeration_DiscardsResult` (App) y `DocumentImporter_CancellationDuringExtractionStopsWork` (Infrastructure, RTF de 20M caracteres cancelado a mitad). Actualizadas: restauración sin reescritura → aplicación sin persistir; reconciliaciones → afirman selección persistida.

Siguen pendientes, sin cambios: F7 (esperas de stop acotadas ante nativo colgado), F8 (gate/dispose del TTS Android), F10 completo, F23 y toda la medición en dispositivo, split de `StatementNarrator`, streaming de importadores (la cancelación sí quedó cooperativa; el consumo de memoria pico no), coalescing de escrituras de sliders y volcado de la selección de voz en vuelo (M4 residual).
