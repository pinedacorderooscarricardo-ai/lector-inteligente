# Correcciones tras la revisión con skills — 2026-11-28

> **Nota de estado:** las cifras de pruebas de este informe (302/302 y 324/324 en su
> momento) son históricas. El estado vigente, verificado el 2026-11-29 con
> **362/362** pruebas, está en [`SECURITY_AUDIT.md`](../../SECURITY_AUDIT.md) y en
> el [`README.md`](../../README.md).

**Alcance:** aplicaciones de la segunda revisión (`awesome-architecture-audit`,
`awesome-security-audit`, `awesome-test-gap-audit`, `awesome-performance-audit`)
que son verificables sin workloads MAUI ni dispositivo. El árbol de trabajo ya
estaba sucio (cambios del usuario); se han preservado todos ellos.

## Correcciones aplicadas

| ID | Corrección | Archivos | Evidencia rojo → verde |
|---|---|---|---|
| A1 | Presupuesto global de caracteres compartido por los cuatro extractores (`ImportBudget`, 64 M chars por defecto); límite de descompresión PDF alineado a 50 MB | `ImportBudget.cs` (nuevo), `DocumentImporter.cs`, `PdfTextExtractor.cs`, `ZipTextExtractor.cs`, `RtfTextExtractor.cs` | `DocumentImporter_EnforcesGlobalBudgetAcrossEpubEntries` fallaba con "No exception was thrown" → pasa |
| A2 | Recorrido iterativo de bloques EPUB con tope de anidación (128) y comprobación de profundidad al cargar el XML; elimina la recursión de `AppendBlock` | `ZipTextExtractor.cs` | `DocumentImporter_RejectsExcessivelyNestedEpub` fallaba con "No exception was thrown" → pasa con `InvalidDataException("…anidación excesiva")` |
| A4 | Tokenizador CLI manual: una comilla sin cerrar conserva el resto de la línea como un único token | `CliCommandLine.cs`, `CliCommandLineTests.cs` | Devuelve `["leer", "\"Hola", "mundo"]` → `["leer", "Hola mundo"]` |
| Nuevo | Números con agrupación de miles: `1,000.50` se narra "one thousand point five zero" (antes "one point zero zero zero.fifty"). El tokenizador de números acepta grupos de 3 dígitos y `ReadDecimal` usa el último separador como decimal | `NumberProcessor.cs`, `NumberProcessorTests.cs` | `ConvertsEnglishDecimalWithThousandsSeparator` fallaba con diferencia en pos 4 → pasa |
| A6 | Test de caracterización del agotamiento de reintentos: 3 fallos → estado `Error`, 1 fragmento omitido, 3 intentos | `SegmenterAndPlaybackTests.cs` | Primera versión del test esperaba `Failed` (estado del motor directo); corregido a `Error` (estado del motor continuo) |
| Brecha 9 | Tests del helper nuevo `TextNormalization.CollapseWhitespace` (colapsa también saltos de línea) | `TextNormalizationTests.cs` (nuevo) | Sin tests → 2 tests de caracterización |
| F-08 | `global.json` fija SDK 10.0.404 con `rollForward: latestFeature`; `RestorePackagesWithLockFile` para los 7 proyectos compilables aquí | `global.json` (nuevo), `Directory.Build.props`, 7 `packages.lock.json` (nuevos) | Sin lockfiles → 7 lockfiles generados |
| Docs | ADR-0002 describe correctamente el lexer manual frente a los `[GeneratedRegex]` de detección; ADR-0003 documenta `SpeechAppendedSilence.Min` en vez de cero | `ADR-0002-analisis-de-codigo.md`, `ADR-0003-sistema-de-audio.md` | Deriva confirmada leyendo `Lexer.cs` y `WindowsSpeechSynthesizer.cs:227` |
| F-07 | `UserFacingErrors.Describe` centraliza mensajes estables; el detalle (`ex.ToString()`) va a `Trace`. Aplicado en CLI, `MainViewModel`, `VoiceManager` y ambos motores de reproducción | `UserFacingErrors.cs` (nuevo), `Program.cs`, `MainViewModel.cs`, `VoiceManager.cs`, `SpeechPlaybackEngine.cs`, `DirectSpeechPlaybackEngine.cs` | `grep ex.Message src/**` → 1 sola coincidencia (el propio mapeador, para mensajes redactados por nuestros validadores) |
| Tests débiles | Tres tests de `CodeReadingEngine` que solo comprobaban "no vacío" ahora afirman contenido: `def incompleto`, `Lanza`/`boom` y las 2000 frases `igual a` | `CodeReadingEngineTests.cs` | El de `throw` falló primero porque el narrador traduce a "Lanza"; corregido a significado, no a token |

**Nota sobre una regresión propia:** al fijar el separador decimal se filtró la
fracción con `char.IsAsciiDigit`, lo que eliminaba los dígitos Unicode que el
código preserva (`DigitWord` los devuelve tal cual). Lo detectó
`UnicodeDigitsDoNotThrow` (239/240) y se corrigió usando `char.IsDigit`.

## División de `MainViewModel` / `SpeechPlaybackEngine`

Refactorización de preservación de comportamiento (Skills `codigo-limpio` y
`mantenimiento-software`). Diagnóstico previo: `MainViewModel` concentraba el
mapeo puro de preferencias a `ReadingRequest` sin tests y duplicaba el formato
de estado de la CLI; `SpeechPlaybackEngine` mezclaba la política de reintentos
con la sesión, el canal y las métricas.

- `ReadingRequestFactory` + `ReadingPreferences` (`Lector.Core/Reading`): el
  mapeo de cadenas de UI a enums y culture vive en Core y tiene 4 tests. El
  ViewModel pasa de ~30 líneas de mapeo a una llamada; 628 → 597 líneas.
- `SynthesisRetry` (`Lector.Core/Speech`): bucle de reintentos, backoff y
  mensajes de error extraídos del reproductor; 4 tests directos. El motor pasa
  de 770 → 759 líneas y delega en la política con el mismo contrato.
- `PlaybackStatusFormatter` (`Lector.Shared/Models`): único formateador del
  estado; la CLI delega en él y la app usa la variante compacta. 2 tests fijan
  los dos formatos existentes (`Estado: Playing | fragmento 3/5` y
  `Playing — fragmento 3 de 5`), para no cambiar el texto visible.
- `CliStatusFormatter` se reduce a una delegación; se eliminó el `using` de
  `Lector.Core.Configuration` que quedó sin uso en `MainViewModel`.

Durante la verificación aparecieron tres fallos propios: `PlaybackRequest`
estaba en `Lector.Core.Abstractions` (no en Shared), `Enum.TryParse<T>` necesitaba
el argumento genérico explícito y los tests de la fábrica omitían `voiceId`;
ninguno afectó al comportamiento de producción. Un cuarto fallo fue del fake de
la prueba de cancelación, que no respetaba el token.

**Sin verificar:** `Lector.App` no compila en este entorno. Los cambios en
`MainViewModel` se revisaron por inspección; las piezas extraídas sí se
compilaron y probaron en Core/Shared.

## Verificación

`scripts/verificar.ps1`: .NET 10.0.404, 3 compilaciones con 0 errores/0 avisos,
**257 + 51 + 16 = 324/324 pruebas**, 0 omitidas. No se ejecutaron scanners ni
pruebas en dispositivo.

Dos tests asumían el mensaje crudo de la excepción (`Fallo simulado del motor
TTS`, `Fallo simulado de SAPI`, `fallo de síntesis`); se actualizaron para
comprobar el mensaje estable y, en el caso de `VoiceManager`, que el detalle
interno ya no aparece. Son cambios esperados de F-07, no regresiones.

## Sin corregir (requiere decisión o entorno)

- **A3:** no hay `Lector.App.Tests`; sin workloads MAUI/Android ni JDK no se puede
  compilar ni probar la ruta principal de la app.
- **A5:** parada/disposal sin timeout y `Pause`/`Resume` sin `_sessionGate`. No se
  aplicó la sugerencia de usar ese semáforo: `PlayAsync` lo mantiene durante toda
  la lectura y una pausa se bloquearía. `TryTransition` ya valida la generación
  (`PlaybackStateMachine.cs:61`). Requiere prueba de estrés en dispositivo.
- **F-04 (resto):** el presupuesto acota la salida de texto, pero los streams PDF
  siguen materializándose en `byte[]` antes de contabilizarse. Requiere perfil de
  heap con PDF multi-stream de 50 MB.
- Coordinación de reproducción duplicada entre CLI y App y god-modules
  (`MainViewModel`, `SpeechPlaybackEngine`, `Program`): cambios estructurales
  fuera de este lote.
