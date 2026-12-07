# ADR-0003: Sistema de audio continuo sin Internet

- **Estado:** Aceptado (implementado y compilado para Android/Windows; prueba en dispositivo pendiente)
- **Fecha:** 2026-11-21
- **Contexto:** FASE 2 y FASE 3 del documento maestro

## Contexto

`ITextToSpeech` de MAUI solo reproduce directamente y no expone búfer de audio,
posición ni pausa fiable. El motor avanzado `SpeechPlaybackEngine` (cola con
pregeneración) estaba desconectado y `MauiSpeechEngine.SynthesizeAsync` lanzaba
`NotSupportedException`. La pausa del motor usado cancelaba el fragmento en curso.

## Decisión

1. **Windows:** `IPlatformAudioSynthesizer` se implementa con
   `Windows.Media.SpeechSynthesis.SpeechSynthesizer.SynthesizeTextToStreamAsync`.
   El audio se devuelve como `System.IO.Stream` sobre el `IRandomAccessStream`
   nativo, sin archivos temporales. `SpeechSynthesizerOptions.AppendedSilence` se
   fija en `SpeechAppendedSilence.Min` (el mínimo que admite WinRT, no cero) para
   reducir el silencio artificial añadido tras cada síntesis.
   `PunctuationSilence` **no se modifica**: es una pausa lingüística exigida por la
   puntuación del texto (corrección de PROMPT 03; ver enmienda al final).
   La salida usa `Windows.Media.Playback.MediaPlayer`, que expone posición real,
   pausa y reanudación.
2. **Android:** `TextToSpeech` no ofrece búfer, por lo que se usa
   `SynthesizeToFile` en la carpeta de caché de la app. El archivo se entrega como
   `TempAudioFileStream` (se borra al liberarse) y se barren los huérfanos al
   arrancar. La cola acotada limita el número de temporales vivos a
   `PrefetchFragments + 1`. La salida usa `MediaPlayer` con ruta de archivo
   (compatible desde API 21). Las voces con `IsNetworkConnectionRequired` no se
   presentan como locales.
3. **Núcleo:** se conecta `SpeechPlaybackEngine`: un productor (síntesis) y un
   consumidor (audio) comunicados por un canal acotado, con drenaje y liberación de
   todos los streams al detener. `StopAsync` es totalmente asíncrono (sin
   `GetAwaiter().GetResult()`).
4. **Pausa:** el motor de streams pausa el reproductor conservando posición; el
   motor directo (fallback) usa pausa *diferida* al límite del fragmento y nunca
   llama a `Stop()` al pausar.
5. **Voces:** una voz solo se marca offline tras sintetizar una muestra corta con
   esa voz concreta; el resultado se cachea por motor+voz.

## Actualización (2026-11-21, segunda revisión)

- Android reutiliza un único `MediaPlayer` (`Stop + Reset + PrepareAsync`) en lugar de
  crear y liberar uno por fragmento. Los listeners se crean una vez. El volumen se lee de
  `IPlatformAudioSynthesizer.Volume` en cada fragmento, porque `TextToSpeech` no puede
  aplicarlo al búfer.
- Windows libera la copia intermedia del stream al cambiar de fragmento.
- Se evaluó `MediaPlayer.SetNextMediaPlayer` (Android) y `MediaPlaybackList` (Windows)
  para eliminar por completo el hueco entre fragmentos. No se implementan sin compilación
  ni prueba en dispositivo: la máquina de estados nativa adicional es un riesgo mayor que
  la latencia residual de `PrepareAsync`. La decisión queda registrada y pendiente de
  validación real, no documentada como implementada.

## Consecuencias

- Positivo: una sola secuencia de reproducción, sin reconstrucción de streams,
  con pregeneración limitada y libera cuando se detiene.
- Positivo: velocidad, tono y volumen aplicados en los adaptadores nativos
  (`SpeakingRate`/`AudioPitch`/`AudioVolume`; `SetSpeechRate`/`SetPitch`).
- Negativo: Android depende de un archivo temporal por fragmento, acotado y
  autolimpiable; no es un búfer en memoria.
- Negativo: los adaptadores nativos no se han compilado ni probado en dispositivo
  porque este entorno no tiene workloads MAUI/Android ni JDK. No se declaran
  terminados.

## Enmienda (PROMPT 03, 2026-11-21)

- Se sustituye la máquina de estados implícita por `PlaybackStateMachine` con
  generación por sesión y estados explícitos (`Initializing`, `Buffering`,
  `Stopping`, `Completed`, `Error`). `Completed` solo se publica si no queda audio
  en la cola.
- Se añade `AdaptivePrefetchController`: el número de fragmentos preparados se
  adapta a `ceil(Ts/Tp)` dentro de 1…8, con el canal acotado como límite duro.
- La cancelación del token del llamador también detiene la salida y la síntesis
  nativas; antes solo cancelaba los `await`.
- Los errores de `MediaPlayer` (Android `OnError`, Windows `MediaFailed`) se
  propagan al motor en lugar de interpretarse como finalización correcta.
- Detalle completo y mediciones: [`../informes/motor-audio-continuo.md`](../informes/motor-audio-continuo.md).
