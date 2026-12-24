# Cambios aplicados (FASES 1–11)

Fecha: 2026-11-21. Convenio: no se reconstruyó el proyecto; se conservó la arquitectura
modular y se mejoraron las implementaciones existentes.

## FASE 1 — Auditoría

- **Nuevo:** `docs/auditoria-tecnica-inicial.md` con 30+ hallazgos (gravedad, archivos,
  dependencias, solución y pruebas), comparativa requisitos/código y plan por fases.
- Sin modificaciones de código en esta fase.

## FASE 2 — Sistema de audio

| Archivo | Modificación |
|---|---|
| `src/Lector.Core/Abstractions/AudioInterfaces.cs` | `IAudioOutput` expone `Position`/`Duration`, pausa y reanudación; nuevo `IPlatformAudioSynthesizer` para adaptadores nativos. |
| `src/Lector.Shared/Models/PlaybackModels.cs` | `PlaybackStatus` incluye posición y duración. |
| `src/Lector.Core/Audio/TempAudioFileStream.cs` | **Nuevo.** Temporal acotado que se borra al liberarse y barrido de huérfanos. |
| `src/Lector.Core/Speech/SpeechPlaybackEngine.cs` | Reescrito: `StopAsync` asíncrono con semaphore, drenaje y liberación de streams pregenerados, cancelación segura, posición, progreso correcto, sin esperas síncronas. |
| `src/Lector.App/Speech/WindowsSpeechSynthesizer.cs` | **Nuevo.** `SynthesizeAsync` con `SpeechSynthesizer` (stream en memoria), voz por `VoiceId`, `SpeakingRate`/`AudioPitch`/`AudioVolume`, silencios a cero. |
| `src/Lector.App/Speech/WindowsAudioOutput.cs` | **Nuevo.** `MediaPlayer` con pausa/reanudación/posición reales. |
| `src/Lector.App/Speech/AndroidSpeechSynthesizer.cs` | **Nuevo.** `SynthesizeToFile` acotado, `UtteranceProgressListener`, voz real, rate/pitch, voces de red excluidas. |
| `src/Lector.App/Speech/AndroidAudioOutput.cs` | **Nuevo.** `MediaPlayer` sobre ruta/stream con posición y pausa. |
| `src/Lector.App/Speech/MauiSpeechEngine.cs` | Namespace corregido a `Microsoft.Maui.Media`; `SynthesizeAsync` delega al adaptador; `VoiceId` resuelto; `Rate` aplicado. |
| `src/Lector.App/MauiProgram.cs` | DI por plataforma: sintetizador + salida nativos, `SpeechPlaybackEngine` conectado, `VoiceManager`, `LocalStore`. |
| `docs/arquitectura/ADR-0003-sistema-de-audio.md` | **Nuevo.** Decisiones de audio y limitaciones. |

## FASE 3 — Pausa y reanudación

- `DirectSpeechPlaybackEngine.cs` reescrito: pausa **diferida** (no cancela el fragmento),
  reanudación desde el límite correcto, `StopAsync` asíncrono, estados y eventos.
- Pruebas nuevas: `DirectPlayback_PauseDoesNotRestartCurrentFragment`,
  `Playback_StopIsAsynchronousAndPrompt`, `Playback_DisposesEverySynthesizedStreamIncludingPrefetched`,
  `Playback_ReportsPositionAndPauseResumeOnAudioOutput`.

## FASE 4 — Voces

- `VoiceManager.cs`: verificación por síntesis real con caché por motor+voz, restauración
  de la voz por defecto, perfil activo persistido y exposición de los identificadores de
  motor registrados (`RegisteredEngineIds`, `EngineCount`).
- `LocalStore.cs`: `GetSettingKeys(prefix)` y `DeleteSetting`.
- Adaptadores nativos: selección real de voz y velocidad/tono/volumen.

## FASE 5 — Símbolos

- `SymbolCatalog.cs`: 20+ definiciones nuevas (operadores, matemáticos, guiones Unicode,
  elipsis, comillas angulares); `*` dejó de ser omitible; corrección de "circunflejo".
- `SymbolProcessor.cs`: los símbolos-letters Unicode (π) se tratan como símbolos.
- `RequirementsCoverageTests.cs`: **nuevo**, prueba teórica por cada carácter.

## FASE 6 — Interfaz

- `MainViewModel.cs`: propiedades enlazadas `SymbolMode`, `EmojiMode`, `NumberMode`,
  `CodeReadingMode`, `SelectedVoiceOption`, `ReadingRate`, `ReadingCulture`; carga de voces
  verificadas; comandos Pausa/Reanudación; propagación a `TextProcessingOptions`,
  `CodeReadingOptions` y `PlaybackRequest`.
- `MainPage.xaml` / `.xaml.cs`: controles funcionales para todas las propiedades y
  carga de voces al aparecer.

## FASE 7 — Analizador de código

- `GenericCodeAnalyzer.cs`: unión de instrucciones multilínea preservando indentación,
  profundidad de bloques, declaraciones de variables, `=` con lookahead para no
  confundir `==`/`===`/`=>`.
- `ExpressionNarrator.cs`: operadores compuestos (`===`, `!==`, `**`, `??`, `?.`, `=>`, `&&=`, `||=`).
- `CodeStatement` incluye `Depth`; `CodeReadingEngine` añade nota `CODE_NESTED` y prefijo
  en modo explicación. Fallback técnico sin inventar significados.

## FASE 8 — Documentos

- `RtfTextExtractor.cs`, `ZipTextExtractor.cs`, `PdfTextExtractor.cs`: **nuevos**.
- `DocumentImporter.cs`: solo API asíncrona; extrae TXT/código, DOCX, EPUB, RTF y PDF;
  rechaza formatos no interpretables; `Format` en el resultado.
- Pruebas de los cuatro formatos y de que el original no se modifica.

## FASE 9 — Pruebas

- `SegmenterAndPlaybackTests.cs`: +4 pruebas funcionales de audio/estados.
- `RequirementsCoverageTests.cs`: **nuevo**, símbolos, operadores, multilínea, anidamiento, fallback.
- `InfrastructureTests.cs`: +8 pruebas de documentos, voz offline y perfiles.

## FASE 10 — Calidad

- `Directory.Build.props`, `Lector.App.csproj`: TFM `net10.0` / `net10.0-android` /
  `net10.0-windows10.0.19041.0`.
- `Lector.Infrastructure.csproj`: `Microsoft.Data.Sqlite` 10.0.15 (eliminó NU1903/CVE-2025-6965 cuando el motor era `e_sqlite3`). **Corrección (2026-12-21):** desde el cifrado en reposo se usaba `SQLitePCLRaw.bundle_e_sqlcipher` 2.1.11, cuyo `e_sqlcipher` embebe SQLite 3.39.2, afectado por CVE-2025-6965 (R-11). **Cierre (2026-12-23):** se sustituyó por `SQLite3MC.PCLRaw.bundle` 2.8.0 (SQLite 3.54.1), manteniendo el formato SQLCipher 4; ver [`../SECURITY_AUDIT.md`](../SECURITY_AUDIT.md) y el [informe de cierre](../informes/cierre-r11-sqlite3mc-2026-12-23.md).
- `scripts/verificar.ps1`: incluye infraestructura y `workload list`.
- README, ADR-0001 y `estado-de-etapas.md`: actualizados con evidencia real.
- Eliminación de `bin/`/`obj/` del paquete fuente.

## FASE 11 — Validación

- Ver `docs/estado-de-etapas.md` para resultados reales y tareas pendientes de plataforma.

---

## Revisión de auditoría (2026-11-21, segunda intervención)

No se reconstruyó el proyecto. Se conservó la arquitectura y se corrigieron defectos reales
encontrados al verificar el código frente a la documentación.

| Área | Cambio |
|---|---|
| Voces | `MauiProgram` registra el `ISpeechEngine` dentro de `VoiceManager` (antes no se registraba y la lista de voces salía vacía). `RegisterEngine` es idempotente; `GetVoicesAsync` deduplica y aísla errores por motor; se publica `VoiceManager.ErrorOccurred`. |
| Contratos | `ISpeechEngine` expone `CurrentVoiceId`; `IPlatformAudioSynthesizer` expone `RequiresInternet`, `CurrentVoiceId` y `Volume`. `MauiSpeechEngine.RequiresInternet` ya no es una constante. |
| Verificación offline | `IsAvailableOfflineAsync` restaura la voz anterior en `finally` con token propio y libera el audio de prueba. |
| Android (voz) | `SelectVoiceAsync` rechaza voces de red; `ApplyVoice` filtra solo voces locales; `_pending` es `ConcurrentDictionary`; reintento tras fallo de inicialización. |
| Audio Windows | Se libera el `MemoryStream` copiado por fragmento (fuga real); `DisposeAsync` no recrea el sintetizador. |
| Audio Android | `MediaPlayer` persistente con `Reset` en lugar de crear/liberar por fragmento; listeners creados una vez; volumen leído del sintetizador. |
| Interfaz | Interruptores `CodeModeEnabled` y `SymbolsEnabled`, persistidos en SQLite junto a `ReadingRate` y la voz elegida. Se conservan Natural/Explicación, emojis y números. |
| Símbolos | Nuevo `SymbolMode.Verbatim` para conservar el símbolo sin interpretar cuando el interruptor está desactivado (no se ofrece en el selector). |
| Pruebas | +3 pruebas de voces, +2 de continuidad/orden, +1 de símbolos. |
| Compilación MAUI | `Lector.App.csproj`: añadido `Microsoft.Maui.Controls` 10.0.110 para resolver la advertencia MA002 del SDK 10. |

Informes detallados en `docs/informes/`.

---

## PROMPT 02 — Reconstrucción funcional y robustecimiento del sistema de voces

El análisis previo encontró defectos que la intervención anterior había dado por resueltos
o no había detectado: el reintento de inicialización de Android estaba roto, la cancelación
dejaba la síntesis nativa viva, el volumen Android no se aplicaba, la prueba offline no
restauraba velocidad/tono/volumen y la caché se envenenaba al sustituir un motor.

| Área | Cambio |
|---|---|
| Contratos | `ISpeechEngine.Platform`, `ISpeechEngineStateKeeper` + `SpeechEngineState`; `SpeechVoice` con idioma/plataforma/flags tri-estado; nuevo `VoiceAvailabilityState`. |
| Registro | `RegisterEngine` idempotente con invalidación de caché al sustituir instancia; `RegisterEngines` tolerante a fallos; `HasEngines`/`EngineCount`/`EnsureHasEngines()`; diccionarios concurrentes. |
| Verificación | `AudioProbe` valida el búfer (RIFF/WAVE, datos no vacíos); timeout y cancelación diferenciados; fallos transitorios no se cachean; se restaura el estado completo del motor. |
| Descubrimiento | Deduplicación por motor+voz y entre motores; `VoiceAvailability` con plataforma, estado y motivo de fallo. |
| Selección | `VoiceOption` con clave `EngineId:VoiceId` (antes el `DisplayName`); `SelectAvailableAsync` sin re-enumerar; modo offline explícito persistido; voz desaparecida se limpia y se informa. |
| Android | `InitListener` por intento con timeout; `tts.Stop()` y gracia nativa al cancelar con borrado diferido del WAV; `SetVolume` conectado a la salida; `VoiceKey = Name\|Locale`. |
| Windows | Voz validada contra `AllVoices`; `Stop()` con token interno; `DisposeAsync` idempotente; todas las operaciones con el mismo semáforo. |
| Interfaz | Picker con nombre/idioma/plataforma/estado, etiqueta de detalle, interruptor "Solo voces locales" y botón "Actualizar voces"; carga una sola vez. |
| Pruebas | +20 pruebas de voz en infraestructura y nuevas pruebas de `AudioProbe` en núcleo, con motores simulados. |

Detalle completo en [`docs/informes/sistema-voces-implementacion.md`](informes/sistema-voces-implementacion.md).

## PROMPTS 2–4 (2026-12-15) — Refactorización profunda de Presentation, audio y analizador

Tres frentes ejecutados con cinco agentes en paralelo (propiedad exclusiva de
archivos por agente) y una integración final del coordinador. Sin reescrituras
desde cero, sin eliminar pruebas y conservando bindings XAML, contratos públicos
y compatibilidad Android/Windows.

| Área | Cambio |
|---|---|
| Presentation (Prompt 2) | Los 5 coordinadores existentes se completaron (no se recrearon): criterio único de estado de reproducción y de rangos de clamp, cancelación propagada desde `Dispose` hasta Core, anti-reentrada de comandos, guardados de preferencias serializados sin orden invertido, resultados obsoletos (paste, voz, importación) descartados por secuencia. `MainViewModel` 935 → 997 líneas solo por guardas documentadas; XAML y DI sin cambios. |
| Audio Core/CLI (Prompt 3) | `PlaybackSessionHandle` como identidad única de sesión (generación + CTS + reserva del coordinador, liberación exactamente una vez con intercambio atómico); pipeline sin tareas abandonadas; eventos tardíos contenidos por la máquina de estados; reintentos acotados con permanentes sin reintentar y cancelación en backoff en silencio. Búfer acotado verificado por señal (prefetch+1). |
| Audio plataformas (Prompt 3) | Primitivas compartidas `PlatformGate`/`SpeechStreamCopier`/`RotatingStopTokenSource` en `Lector.App/Speech`; corregida una carrera de cancelación en `MauiSpeechEngine`; `SapiSpeechEngine` con liberación segura y espera acotada; `VoiceManager` sin cambios de coordinación salvo `SelectDefaultAsync` no bloqueante. Pipeline de Android no fusionado a propósito (verificación en dispositivo pendiente). |
| Analizador (Prompt 4) | `StatementNarrator` por manejadores (`Narrate` 459 → 54 líneas) y `ExpressionNarrator` por grupos internos, con pronunciación única en `CodeVocabulary`; `KeywordTable` única para lexer y detector. Correcciones demostradas: alias de idioma roto en el lexer y `TryAssignment` cuadrático (140 s → 12 ms). Fluidez fijada por caracterización previa a la refactorización. |
| Integración | `PlaybackStatus.SessionGeneration` aditivo en ambos motores y filtrado en la CLI; contrato `ISpeechEngine` documentado; la CLI aflora el fallo retenido al detener/salir; `RestoreStateAsync` (Windows) asigna bajo la compuerta. `SynthesisRetryTests.cs` restaurado desde `HEAD` tras quedar corrupto a NULs, con sus 3 pruebas recreadas. |
| Pruebas | 755 → **894** (566 Core + 166 Infrastructure + 28 CLI + 134 App), sin eliminar ninguna. Restore bloqueado ×9, builds `-warnaserror` incl. App Windows y App Android, y `comprobar-capas.ps1` en verde (2026-12-15). |

Detalle completo en [`informes/refactor-mainviewmodel.md`](informes/refactor-mainviewmodel.md),
[`informes/refactor-motor-audio.md`](informes/refactor-motor-audio.md) y
[`informes/refactor-analizador-codigo.md`](informes/refactor-analizador-codigo.md)
(los parciales `refactor-motor-audio-plataformas.md` y
`refactor-analizador-lexer-parsers.md` quedan como anexo de autor).

## PROMPT 16 (2026-12-17) — Persistencia e integridad de datos

Auditoría y endurecimiento de toda la persistencia sobre SQLite y archivos.
Sin reescritura del almacén existente y sin eliminar pruebas.

| Área | Cambio |
|---|---|
| Apertura | `quick_check` al abrir; corrupción detectada por integridad, no solo por excepción; solo `SQLITE_CORRUPT`/`SQLITE_NOTADB` provoca cuarentena (un bloqueo ya no mueve la base). |
| Migraciones | Esquema versionado v1→v3 con un paso por versión en su propia transacción junto a `user_version`; idempotentes y aditivas; una versión futura no se degrada. |
| Copias | `VACUUM INTO` antes de migrar y como máximo una diaria; rotación a las 3 últimas; copia inválida descartada al restaurar. |
| Recuperación | Base corrupta → cuarentena (nunca se borra) → restauración validada de la copia más reciente → base vacía si no hay ninguna válida. |
| Concurrencia | `BEGIN IMMEDIATE` en todas las escrituras: corrige el `database is locked` que ya fallaba en la línea base. |
| Validación | JSON corrupto se degrada con diagnóstico de la clave (nunca del valor); filas con tipos inesperados se descartan; perfiles validados antes de guardar. |
| Ciclo de vida | `Dispose` idempotente; tras liberar, cualquier operación lanza `ObjectDisposedException`. |
| CLI | `--save` usa `AtomicFile` (temporal + rename con reintentos): nunca deja el destino truncado. |
| Pruebas | +9 de persistencia en infraestructura y +6 de escritura atómica en núcleo. Total 977 → **992** (635 Core + 178 Infrastructure + 34 CLI + 145 App), todas en verde. |

Detalle completo en [`informes/auditoria-persistencia-2026-12-17.md`](informes/auditoria-persistencia-2026-12-17.md).
