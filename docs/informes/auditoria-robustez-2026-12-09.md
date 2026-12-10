# Auditoría de robustez (PROMPT 07)

**Fecha:** 2026-12-09
**Alcance:** estabilidad, concurrencia, recursos, validación de entradas y recuperación.
**Validación:** 4 suites en verde (687/687). Sin prueba en dispositivo.

## 1. Diagnóstico inicial

La base era sólida: sin `.Wait()`/`.Result` de tareas, sin `Thread.Sleep`, sin `lock` con
`await`; streams liberados en `finally`, máquina de estados por generación, presupuesto
de importación, topes de anidación y protección XXE. Los riesgos estaban en los bordes:
entradas no confiables, ciclo de vida, carreras al cancelar y diagnóstico.

## 2. Problemas encontrados (auditoría) y estado

| ID | Problema | Gravedad | Estado |
|---|---|---|---|
| C-01 | Recursión sin tope en interpolaciones (`ReadString ↔ ConsumeInterpolationHole`, `ExpandHoles → NarrateTokens`) | Crítica | **Corregido y probado** |
| A-01 | TTS de Android: resultado nativo ignorado y espera sin timeout | Alta | **Corregido (compilación; sin dispositivo)** |
| A-02 | Arranque sin tolerancia a errores de SQLite | Alta | Corregido parcialmente (PROMPT 03) |
| A-03 | Regex sin timeout (ReDoS potencial) | Alta | **Corregido y probado** |
| M-02 | Estado no terminal al cancelar al final del pipeline | Media | **Corregido (carrera documentada)** |
| M-07 | OCE del motor tratado como cancelación del usuario y silenciado | Media | **Corregido y probado** |
| M-18 | Documentos vacíos aceptados | Media | **Corregido y probado** |
| M-20 | `UserFacingErrors` filtra mensajes ajenos de InvalidData/NotSupported | Media | **Corregido (decisión documentada)** |
| M-24 | `char.ConvertFromUtf32` puede lanzar con escapes surrogate | Media | **Corregido y probado** |
| M-14/15 | Dispose no idempotente; DisposeAsync del TTS Android sin compuerta | Media | **Corregido (compilación; sin dispositivo)** |

## 3. Causas raíz

- Recursión mutua sin parámetro de profundidad en el lexer y en el narrador.
- Esperas nativas sin timeout ni comprobación de resultado en Android.
- Patrones regex sin `MatchTimeout`.
- Ramas de cancelación que salen del pipeline sin transición terminal.
- Ausencia de validación de contenido vacío fuera de RTF/PDF.
- Cancelaciones del motor indistinguibles de las del llamador.

## 4. Archivos modificados

- `src/Lector.Core/CodeAnalysis/Lexer.cs`
- `src/Lector.Core/CodeAnalysis/ExpressionNarrator.cs`
- `src/Lector.Core/Speech/RetryPolicy.cs`
- `src/Lector.Infrastructure/Documents/DocumentImporter.cs`
- `tests/Lector.Core.Tests/SynthesisRetryTests.cs`
- `tests/Lector.Core.Tests/SegmenterAndPlaybackTests.cs`
- `tests/Lector.Infrastructure.Tests/InfrastructureTests.cs`

## 5. Archivos nuevos

- `tests/Lector.Core.Tests/InterpolationDepthTests.cs`
- `tests/Lector.Core.Tests/UnicodeEscapeRobustnessTests.cs`
- `docs/informes/auditoria-robustez-2026-12-09.md` (este informe)

## 6. Correcciones implementadas

1. **C-01:** tope de anidación de 32 niveles; al alcanzarlo se conserva el contenido y
   nunca se lanza. Pruebas con 10 000 niveles en lexer y narrador.
2. **M-24:** los escapes `\u{...}` y `\U........` excluyen el rango surrogate antes de
   `ConvertFromUtf32`; el escape astral válido sigue decodificándose.
3. **M-18:** `DocumentImporter` rechaza con `InvalidDataException` cualquier documento
   sin texto extraíble (TXT/DOCX/EPUB incluidos).
4. **M-07:** una cancelación ajena al token del llamador sigue siendo terminal y sin
   reintentos, pero se reporta como error del fragmento en vez de perderse en silencio.
   Las dos pruebas que fijaban el silencio se actualizaron al comportamiento nuevo.

## 7. Concurrencia, memoria y ciclo de vida

C-01 elimina el único crash no capturable conocido del núcleo. M-07 evita pérdidas
silenciosas. No se añadieron bloqueos ni esperas.

## 8. Pruebas agregadas

`Lexer_DeeplyNestedInterpolationDoesNotOverflow`,
`ExpressionNarrator_DeeplyNestedInterpolationDoesNotOverflow`,
`SurrogateEscapesDoNotThrow` (3 casos), `ValidAstralEscapeIsStillDecoded`,
`DocumentImporter_RejectsEmptyDocuments`; actualizadas las dos de cancelación ajena.

## 9. Resultados de compilación

`Lector.Core` compila con 0 advertencias y 0 errores.

## 10. Resultados de pruebas

| Suite | Resultado |
|---|---|
| `Lector.Core.Tests` | 438/438 |
| `Lector.Infrastructure.Tests` | 141/141 |
| `Lector.Cli.Tests` | 24/24 |
| `Lector.App.Tests` | 69/69 |
| **Total** | **672/672** |

## 11. Problemas pendientes

A-01, A-03, M-02, M-20 y M-14/15 se abordaron en la segunda pasada (sección 13).
Los hallazgos menores B-01…B-27 siguen pendientes.

## 12. Riesgos restantes

- Los fallos de plataforma solo se verifican en dispositivo.
- ReDoS mitigado con timeout y fallback; una entrada adversaria puede degradar
  la interpretación (texto conservado) durante como mucho el timeout, por diseño.
- El anidamiento capado degrada la interpretación (texto conservado) en documentos
  patológicos, por diseño.

## 13. Segunda pasada (2026-12-10)

| ID | Estado | Detalle |
|---|---|---|
| M-02 | Corregido | `SpeechPlaybackEngine.FinishCanceledPipeline`: la rama de cancelación sin excepción pasa por `Stopping → Stopped` y publica `Stopped` si el estado no era terminal ni ya `Stopping`. La carrera exacta (cancelación entre el fin de ambas mitades y la comprobación) no es reproducible de forma determinista con los fakes: el consumidor ve el token cancelado en el siguiente `WaitToReadAsync` y entra por la rama OCE, que ya terminaba en `Stopped`. Se prueba la transición directamente (`FinishCanceledPipeline_EndsNonTerminalStateInStopped`, `..._LeavesTerminalAndStoppingStatesUntouched`) y el escenario de cancelación del llamador de extremo a extremo (`Playback_CancellationAfterLastFragmentStillEndsTerminal`). |
| A-03 | Corregido y probado | `RegexSafety` (timeout de 2 s; `IsMatch`/`Match` con fallback y registro en Trace) aplicado a `LanguageDetector`, `TextProcessor`, `SymbolProcessor`, `NumberProcessor` y `LinguisticSegmenter`; `[GeneratedRegex]` recibe el parámetro de timeout. Una entrada adversaria devuelve el texto original o un único fragmento sin interpretar. `RegexTimeoutTests` comprueba el fallback, la ausencia de bloqueo/excepción con texto adversario y que los patrones generados tienen timeout acotado. |
| M-20 | Corregido (decisión) | `UserFacingErrors` solo conserva el mensaje de `InvalidDataException`/`NotSupportedException` si el origen es `Lector.*`; el de componentes ajenos se redacta y el detalle queda en Trace. Sin origen (excepción creada sin lanzar) o relanzada por el runtime (`ExceptionDispatchInfo`/`TaskAwaiter`) se conserva el mensaje por compatibilidad con el contrato existente. |
| M-14/15, A-01 | Corregido (compilación) | `DisposeAsync` idempotente con `Interlocked` en `WindowsAudioOutput`/`AndroidAudioOutput`; compuerta acotada en `AndroidSpeechSynthesizer.DisposeAsync`; se comprueba el `OperationResult` de `SynthesizeToFile`/`Speak`; timeout por utterance (30 s) con parada nativa y archivo huérfano registrado para el callback tardío. Sin dispositivo no se puede probar el comportamiento real. |

Compilación: `Lector.App` en `net10.0-windows10.0.19041.0` y `net10.0-android` con 0 errores y 0 advertencias (el bloqueo conocido de `obj` de Android no apareció en esta ejecución).

| Suite | Resultado |
|---|---|
| `Lector.Core.Tests` | 453/453 |
| `Lector.Infrastructure.Tests` | 141/141 |
| `Lector.Cli.Tests` | 24/24 |
| `Lector.App.Tests` | 69/69 |
| **Total** | **687/687** |
