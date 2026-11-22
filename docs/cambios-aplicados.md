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
  de la voz por defecto, perfil activo persistido, arreglo de `GetRegisteredLocalVoices`.
- `LocalStore.cs`: `GetSettingKeys(prefix)` y `DeleteSetting`.
- Adaptadores nativos: selección real de voz y velocidad/tono/volumen.

## FASE 5 — Símbolos

- `SymbolCatalog.cs`: 20+ definiciones nuevas (operadores, matemáticos, guiones Unicode,
  elipsis, comillas angulares); `*` dejó de ser omitible; corrección de "circunflejo".
- `SymbolProcessor.cs`: los símbolos-letters Unicode (π) se tratan como símbolos.
- `RequirementsCoverageTests.cs`: **nuevo**, prueba teórica por cada carácter.

## FASE 6 — Interfaz

- `MainViewModel.cs`: propiedades enlazadas `SymbolMode`, `EmojiMode`, `NumberMode`,
  `CodeReadingMode`, `SelectedVoice`, `ReadingRate`, `ReadingCulture`; carga de voces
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
- `Lector.Infrastructure.csproj`: `Microsoft.Data.Sqlite` 10.0.15 (elimina NU1903/CVE-2025-6965).
- `scripts/verificar.ps1`: incluye infraestructura y `workload list`.
- README, ADR-0001 y `estado-de-etapas.md`: actualizados con evidencia real.
- Eliminación de `bin/`/`obj/` del paquete fuente.

## FASE 11 — Validación

- Ver `docs/estado-de-etapas.md` para resultados reales y tareas pendientes de plataforma.
