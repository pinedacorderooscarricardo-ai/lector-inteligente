# Auditoría de continuidad del motor de audio (PROMPT 01)

**Fecha:** 2026-12-09
**Alcance:** `SpeechPlaybackEngine`, `DirectSpeechPlaybackEngine`, `AndroidAudioOutput`,
`WindowsAudioOutput`, `LinguisticSegmenter` y piezas relacionadas (cola, prefetch,
cancelación, pausa, liberación de recursos).
**Tipo:** auditoría + correcciones verificadas con pruebas automatizadas y compilación
multiplataforma. Sin prueba de audio real en dispositivo (no hay hardware conectado).

## 1. Recorrido completo de un texto hasta el audio

```
texto → ReadingCoordinator.Prepare
      → TextProcessor (emojis, números, símbolos) o CodeReadingEngine (código)
      → PreparedReading.SpokenText
      → SpeechPlaybackEngine.PlayAsync
          ├─ LinguisticSegmenter.Segment → fragmentos [inicio, fin) sin pérdidas
          ├─ canal acotado (capacidad = PrefetchFragments + 1)
          ├─ productor: SynthesisRetry → ISpeechEngine.SynthesizeAsync
          └─ consumidor: IAudioOutput.PlayAsync (de a un fragmento)
      → IAudioOutput nativo (Windows MediaPlayer / Android MediaPlayer)

Consola (Lector.Cli): ReadingCoordinator → DirectSpeechPlaybackEngine
      → SAPI SpeakAsync por fragmento (pausa diferida).
```

## 2. Problemas encontrados y causas raíz

| # | Hallazgo | Gravedad | Estado |
|---|---|---|---|
| P-01 | Test de memoria acotada intermitente: `ActiveAudioStreamsPeak <= 3` no refleja el diseño | Media (calidad) | **Corregido** |
| P-02 | Corte de oración tras abreviaturas ("Dr. García", "p. ej.", "J. R.") → posible pausa prosódica a mitad de frase | Media | **Corregido** |
| P-03 | `_worker` escrito/leído fuera del candado `_sync` | Baja | **Corregido** |
| P-04 | Carrera pausa/arranque: un fragmento puede empezar a sonar justo después de publicar `Paused` | Baja | Pendiente (documentado) |
| P-05 | Hueco entre fragmentos dominado por la preparación del reproductor nativo; sin handoff gapless | Baja | Pendiente (requiere dispositivo) |

### P-01 — Aserción incorrecta sobre el número de streams

`ActiveAudioStreams` se registra como `fragmentos en cola + 1` (el que se reproduce).
La capacidad dura del canal es `PrefetchFragments + 1 = 3`, por lo que el máximo real
es **4**, y el objetivo adaptativo puede subir del inicial 2 cuando la síntesis es más
lenta que la reproducción. El test asumía un pico de 3.

### P-02 — Abreviaturas tratadas como fin de oración

`SentencePattern` (`(?<=[\.\!\?\;])\s+`) corta tras cualquier punto. En `Pack`, un
chunk terminado en punto se consideraba límite de oración preferente. Ambos hacían que
"… al Dr. García …" pudiera partirse entre "Dr." y "García", reiniciando la prosodia
del TTS a mitad de frase.

### P-03 — Campo de trabajo no sincronizado

`_worker` se asignaba en `PlayAsync`, se retiraba en `StopCoreAsync` y se anulaba en el
`finally` del pipeline; solo el primer sitio estaba protegido por el flujo de la
compuerta de sesión, no por el candado.

### P-04 — Carrera pausa/arranque (pendiente)

Secuencia: el consumidor supera `_pauseGate.WaitAsync`; `PauseAsync` cierra la
compuerta y consulta la salida (aún no suena) y publica `Paused`; el consumidor inicia
`_output.PlayAsync` y el fragmento suena con el estado en pausa. No hay pérdida ni
duplicación: la cola queda íntegra y el siguiente fragmento se bloquea en la
compuerta. Cierre definitivo requiere que la salida nativa recuerde una petición de
pausa previa al arranque (o un handshake consumidor↔motor) y no puede verificarse
sin dispositivo.

### P-05 — Silencio entre fragmentos (pendiente)

Cada fragmento se prepara en el reproductor nativo (Windows: nuevo `MediaSource` +
`Play()`; Android: `Reset` + `SetDataSource` + `PrepareAsync`). El prefetch elimina la
espera por la síntesis, no la preparación del reproductor. Un handoff sin hueco
(`MediaPlaybackList` en Windows, `SetNextMediaPlayer` en Android) es un cambio de
mayor riesgo que exige medición acústica real.

## 3. Archivos modificados

- `src/Lector.Core/Speech/LinguisticSegmenter.cs`
- `src/Lector.Core/Speech/SpeechPlaybackEngine.cs`
- `tests/Lector.Core.Tests/SegmenterAndPlaybackTests.cs`
- `tests/Lector.Core.Tests/ContinuousPlaybackTests.cs`

## 4. Archivos nuevos

- `docs/informes/auditoria-continuidad-audio-2026-12-09.md` (este informe)

## 5. Soluciones implementadas

1. **Segmentador**: los límites de oración tras una abreviatura conocida, una inicial
   ("J.", "EE.") se rechazan; el espacio y el texto se conservan en el chunk. `Pack`
   ya no trata un punto de abreviatura como límite preferente.
2. **Test P-01**: se asserta la cota real (`<= 4`) y la invariante
   `activeStreams <= prefetchPeak + 1`, manteniendo las aserciones de orden,
   reproducción completa y liberación total de streams.
3. **Concurrencia**: `_worker` se lee, escribe y anula bajo `_sync` en los tres sitios.

## 6. Pruebas agregadas

- `Segmenter_DoesNotPreferCutAfterAbbreviation` (teoría, 2 casos: "Dr." y "p. ej."):
  comprueba que el corte no cae tras la abreviatura y que la concatenación de
  fragmentos cubre todo el texto.

Cobertura existente conservada y reejecutada: pausa/reanudación sin repetición ni
pérdida, cancelación del llamador, cancelación durante síntesis, errores del motor,
cierre durante operación, reproducciones consecutivas, orden sin duplicados, textos
extensos y liberación de streams.

## 7. Resultados

| Comprobación | Resultado |
|---|---|
| `dotnet test` Lector.Core.Tests | ✅ **425/425** (423 previas + 2 nuevas) |
| `dotnet test` Lector.Infrastructure.Tests | ✅ 128/128 |
| `dotnet test` Lector.Cli.Tests | ✅ 23/23 |
| **Total** | ✅ **576/576** |
| `dotnet build Lector.App -f net10.0-windows10.0.19041.0 -warnaserror` | ✅ 0 errores, 0 advertencias |
| `dotnet build Lector.App -f net10.0-android -warnaserror` | ✅ 0 errores, 0 advertencias |

Nota: antes de las correcciones se observó 422/423 en la suite del núcleo (P-01);
las 423 restantes pasaban. No se eliminó ninguna prueba.

## 8. Problemas que continúan pendientes

- P-04 (carrera pausa/arranque).
- P-05 (hueco real entre fragmentos / handoff gapless).
- Prueba de audio real en dispositivo Android y en Windows.

## 9. Riesgos técnicos restantes

- El comportamiento de las salidas nativas (`MediaPlayer`/`MediaSource`) solo puede
  medirse en hardware real; la compilación no demuestra continuidad acústica.
- El objetivo adaptativo de prefetch puede variar entre ejecuciones; las pruebas que
  dependan de su valor exacto deben aseverar invariantes, no números fijos.
- Las fuentes TTS y los reproductores difieren entre Android y Windows; no debe
  suponerse equivalencia de experiencia sin la medición del checklist.

## 10. Cómo comprobar la continuidad en dispositivos reales

1. Ejecutar `scripts/validacion-audio-dispositivo.ps1` (compila ambas plataformas y
   muestra el checklist).
2. Instalar la app en un Android físico o emulador y en Windows.
3. Para cada plataforma y escenario (texto normal, código, documento extenso):
   - capturar la salida de audio (cable/loopback o grabador externo);
   - medir silencios > 50 ms fuera de pausas de puntuación;
   - anotar `PlaybackMetrics`: `TimeToFirstFragment`,
     `Max/AverageInterFragmentGap`, `StopResponseTime`, latencia de preparación y
     arranque de la salida nativa.
4. Probar pausa a mitad de frase + reanudación: no debe repetirse ni perderse ningún
   fragmento; con P-04 puede oírse como máximo un fragmento tras pulsar pausa.
5. Probar detención brusca y cambio de voz durante la lectura.
6. Anotar los resultados en este informe antes de declarar "gapless" o continuidad
   equivalente entre plataformas.
