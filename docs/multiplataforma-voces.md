# Voces TTS por plataforma (estado real del código)

**Fecha:** 2026-12-20 (matriz revisada contra el código; antes 2026-12-09)
**Base:** adaptadores de `src/Lector.App/Speech/` y `src/Lector.Cli/SapiSpeechEngine.cs`.
Solo se documenta lo que el código implementa. En Windows los adaptadores reales se
ejecutan además en `tests/Lector.Integration.Windows` (clases B/D: SAPI, MediaPlayer y
captura loopback; ver `docs/informes/integracion-audio-2026-12-17.md`). La prueba en
dispositivo Android sigue pendiente.

## Matriz de capacidades

| Capacidad | Windows (App) | Android (App) | Consola (SAPI 5) |
|---|---|---|---|
| API | `Windows.Media.SpeechSynthesis.SpeechSynthesizer` + `Windows.Media.Playback.MediaPlayer` | `Android.Speech.Tts.TextToSpeech` (síntesis a WAV) + `Android.Media.MediaPlayer` | `System.Speech.Synthesis.SpeechSynthesizer` |
| Descubrimiento | `SpeechSynthesizer.AllVoices` | `tts.Voices` (API 21+) | `GetInstalledVoices()` |
| Velocidad | `SpeakingRate` (0.1–5.0 en código) | `SetSpeechRate` (0.1–5.0) | `Rate` −10..10 (1.0 → 0) |
| Tono | `AudioPitch` (0–2) | `SetPitch` (0–2) | **No soportado** (se conserva el valor) |
| Volumen | `AudioVolume` (0–1) | `SetVolume` / volumen de la salida (0–1) | `Volume` 0–100 |
| Audio | Stream WAV en memoria | Archivo WAV temporal acotado (`SynthesizeToFile`) | Directo al dispositivo |
| Offline | WinRT: voces instaladas del sistema con `RequiresInternet=false`; SAPI: las «Online» se marcan por nombre y se verifican antes de ofrecerlas como locales | El motor declara `RequiresInternet=false`; **cada voz** puede exigir red | Voces SAPI locales; las «Online» se marcan por nombre |
| Verificación offline | Prueba de síntesis real + `AudioProbe` | Prueba de síntesis real + `AudioProbe` | Prueba de síntesis real + `AudioProbe` |
| Búsqueda de voz | Por Id o cultura | Por Id/cultura; se excluyen voces de red al elegir offline | Por nombre |

## Voces personalizadas: qué es realmente compatible

- **Voces instaladas en el sistema operativo:** compatibles y ya soportadas. Windows las
  expone por WinRT; Android por el motor TTS del sistema (incluidos motores de terceros
  instalados, que aparecen como voces del `TextToSpeech`).
- **Motores TTS externos:** en Android, cualquier motor TTS instalado se integra sin
  código específico; en Windows/consola solo lo que expone la API del sistema. El punto
  de extensión del proyecto es `ISpeechEngine` + `RegisterEngine`.
- **Modelos TTS locales (Piper, eSpeak, Coqui…):** **no implementados**. Requerirían
  empaquetar el modelo y un runtime de inferencia; no se ha verificado ninguno.
- **Recursos de voz importables:** **no implementados**. No existe un formato estándar
  portable entre plataformas; los paquetes de voz los gestiona el sistema operativo.

## Diferencias que impiden una experiencia idéntica

1. Android obtiene de su motor TTS qué voces pueden exigir red; en Windows solo se
   marca por nombre la voz «Online» de SAPI (las WinRT no lo distinguen) y la
   verificación por síntesis real decide al final.
2. El tono no existe en SAPI 5 de consola.
3. Android sintetiza a archivo (coste de E/S); Windows a stream en memoria.
4. La latencia de preparación del reproductor difiere (documentada vía
   `LastPrepareDuration`/`LastStartLatency` en cada salida).

## Pendiente verificable en hardware

- Ejecutar la verificación de voz real y la lectura continua en dispositivo Android y
  medir los silencios entre fragmentos con evaluación perceptual humana (ver
  `scripts/validacion-audio-dispositivo.ps1`). En Windows la integración real ya se
  ejecuta (SAPI, MediaPlayer y captura loopback), pero la calidad acústica no se
  automatiza.
