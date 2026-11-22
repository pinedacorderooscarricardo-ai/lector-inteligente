# Auditoría de reproducción de audio continuo (FASE 2)

**Fecha:** 2026-11-21
**Alcance:** `SpeechPlaybackEngine`, `DirectSpeechPlaybackEngine`, `LinguisticSegmenter`,
`AndroidAudioOutput`, `WindowsAudioOutput`, `TempAudioFileStream` y adaptadores de síntesis.

## 1. Problemas identificados

| ID | Problema | Gravedad |
|---|---|---|
| A-01 | `AndroidAudioOutput` creaba un `MediaPlayer` nuevo por fragmento y lo liberaba al terminar. Cada transición pagaba creación + `PrepareAsync` + `Release`, con silencio perceptible. | Alta |
| A-02 | `WindowsAudioOutput` copiaba cada stream no-`MemoryStream` a un `MemoryStream` propio y nunca lo liberaba: una fuga por fragmento. En Windows el sintetizador devuelve un stream WinRT adaptado, rara vez un `MemoryStream`, por lo que la copia ocurría siempre. | Alta |
| A-03 | Los listeners Java de Android se asignaban en cada fragmento acumulando referencias hasta el GC. | Media |
| A-04 | `AndroidSpeechSynthesizer` usaba un `Dictionary` compartido entre el hilo de síntesis y los callbacks nativos de `UtteranceProgressListener` (acceso no seguro). | Media |
| A-05 | Una inicialización fallida de `TextToSpeech` dejaba el motor inutilizable permanentemente. | Media |
| A-06 | `WindowsSpeechSynthesizer.DisposeAsync` creaba un nuevo `SpeechSynthesizer` después de liberar el anterior, dejando una instancia viva sin liberar. | Media |
| A-07 | El volumen solicitado en Android (`VolumeHint`) nunca llegaba a `AndroidAudioOutput`; el control de volumen no tenía efecto en esa plataforma. | Media |

No se encontraron `Task.Delay` artificiales entre fragmentos en el núcleo: la cola acotada
ya solapa síntesis y reproducción. El problema de continuidad estaba en el extremo nativo.

## 2. Causa raíz

La continuidad se había evaluado únicamente desde la existencia de una cola de pregeneración.
Esa cola garantiza que el **siguiente búfer ya existe**, pero no que el reproductor pueda
empezarlo sin latencia: en Android se reconstruía el reproductor y en Windows se fugaba la
copia del búfer. Además, la salida de audio no conocía el volumen calculado por el sintetizador.

## 3. Archivos afectados

- `src/Lector.App/Speech/AndroidAudioOutput.cs` (reescrito)
- `src/Lector.App/Speech/WindowsAudioOutput.cs`
- `src/Lector.App/Speech/AndroidSpeechSynthesizer.cs`
- `src/Lector.App/Speech/WindowsSpeechSynthesizer.cs`
- `src/Lector.Core/Abstractions/AudioInterfaces.cs`
- `src/Lector.App/MauiProgram.cs`
- `tests/Lector.Core.Tests/SegmenterAndPlaybackTests.cs`

## 4. Solución implementada

1. **Android (A-01, A-03):** un único `MediaPlayer` se reutiliza entre fragmentos con
   `Stop() + Reset() + SetDataSource + PrepareAsync`. Los tres listeners se construyen una vez
   en el constructor y se reasignan tras `Reset`. `Complete()` señaliza tanto la preparación
   como la reproducción para que una cancelación durante `PrepareAsync` no inicie un fragmento
   ya detenido. El reproductor solo se libera en `DisposeAsync`.
2. **Windows (A-02):** el `MemoryStream` copiado se guarda en `_ownedBuffer` y se libera en
   `StopInternal()` al cambiar de fragmento, al detener o al disponer. El stream propiedad del
   motor nunca se libera desde la salida.
3. **Robustez (A-04, A-05, A-06):** `ConcurrentDictionary` para utterances, reintento de
   inicialización de `TextToSpeech`, y eliminación de la recreación del sintetizador en `DisposeAsync`.
4. **Volumen (A-07):** `IPlatformAudioSynthesizer.Volume` expone el volumen vigente;
   `AndroidAudioOutput` lo lee en cada `PlayAsync` y lo aplica con `SetVolume`.
5. **Núcleo:** se conserva el productor/consumidor con cola acotada y pregeneración; no se
   introduce ninguna espera artificial entre fragmentos. Se añadieron pruebas de orden,
   sin duplicados/pérdidas y de solapamiento síntesis↔reproducción.

## 5. Pruebas realizadas

- `Playback_PreservesFragmentOrderWithoutLossOrDuplication`
- `Playback_SynthesizesNextFragmentWhileCurrentIsPlaying`
- `Playback_PlaysEveryFragmentWithSingleSynthesisTask` (existente)
- `Playback_DisposesEverySynthesizedStreamIncludingPrefetched` (existente)
- `Playback_StopIsAsynchronousAndPrompt` (existente)
- `DirectPlayback_PauseDoesNotRestartCurrentFragment` (existente)

Resultado detallado en `pruebas-integracion.md`.

## 6. Resultados

El núcleo demuestra estructuralmente: orden correcto, sin duplicaciones, sin pérdidas,
pregeneración mientras suena el fragmento actual, liberación de todos los streams y
detención asíncrona. Las mejoras nativas se han revisado estáticamente.

## 7. Limitaciones pendientes

- **No se ha medido audio real**: sin dispositivo no hay medición de silencios entre fragmentos,
  latencia de `PrepareAsync`, tiempo de síntesis ni consumo de memoria. No se declara
  "gapless" basándose solo en pruebas unitarias.
- Se evaluó `MediaPlayer.SetNextMediaPlayer` (Android) y `MediaPlaybackList` (Windows) para
  transición verdadera sin hueco. No se han implementado porque requieren una máquina de estados
  nativa adicional que no se puede compilar ni validar en este entorno; hacerlo a ciegas
  introduciría un riesgo mayor que la latencia residual de `PrepareAsync`.
- `MediaPlayer.SetDataSource(MediaDataSource)` existe a partir de API 23; la ruta basada en
  archivo temporal (la que usa el sintetizador) sí funciona desde API 21.
