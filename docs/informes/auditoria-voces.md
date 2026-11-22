# Auditoría del sistema de voces (FASE 1)

**Fecha:** 2026-11-21
**Alcance:** `VoiceManager`, `MauiSpeechEngine`, adaptadores nativos, `MauiProgram` y ViewModel.

## 1. Problemas identificados

| ID | Problema | Gravedad |
|---|---|---|
| V-01 | `VoiceManager.RegisterEngine()` nunca se invocaba en la aplicación. `MauiProgram` creaba el `VoiceManager` por DI pero no le entregaba el `ISpeechEngine`; `GetVoicesAsync()` devolvía una lista vacía y la interfaz no podía seleccionar voz. | Crítica |
| V-02 | `MauiSpeechEngine.RequiresInternet` devolvía siempre `false`, sin consultar al adaptador nativo. | Alta |
| V-03 | La verificación offline seleccionaba la voz candidata en el motor y no restauraba la voz anterior. Llamada directamente, dejaba el motor en la última voz probada; en Android también podía dejar velocidad/tono/volumen alterados. | Alta |
| V-04 | `AndroidSpeechSynthesizer.ApplyVoice` buscaba voces por nombre sin filtrar `IsNetworkConnectionRequired`: podía aplicar una voz de red en modo offline. | Alta |
| V-05 | `GetVoicesAsync()` no deduplicaba voces y un error de inicialización de un motor abortaba toda la enumeración. | Media |
| V-06 | La voz elegida en el Picker no se persistía ni se aplicaba al `VoiceManager`. | Media |

## 2. Causa raíz

La separación en capas era correcta, pero el cableado de dependencias estaba incompleto: el
gestor de voces se construía sin su motor. Además, el contrato `ISpeechEngine` no exponía
la voz actualmente aplicada, por lo que era imposible restaurar el estado tras una prueba
de síntesis. La propiedad `RequiresInternet` se había implementado como constante en lugar
de delegar en la plataforma.

## 3. Archivos afectados

- `src/Lector.App/MauiProgram.cs`
- `src/Lector.Core/Abstractions/SpeechInterfaces.cs`
- `src/Lector.Core/Abstractions/AudioInterfaces.cs`
- `src/Lector.Infrastructure/Voice/VoiceManager.cs`
- `src/Lector.App/Speech/MauiSpeechEngine.cs`
- `src/Lector.App/Speech/AndroidSpeechSynthesizer.cs`
- `src/Lector.App/Speech/WindowsSpeechSynthesizer.cs`
- `src/Lector.App/ViewModels/MainViewModel.cs`
- `tests/Lector.Core.Tests/SegmenterAndPlaybackTests.cs`
- `tests/Lector.Infrastructure.Tests/InfrastructureTests.cs`

## 4. Solución implementada

1. **Registro real del motor (V-01):** `MauiProgram` construye `VoiceManager` con una factoría
   que llama a `RegisterEngine(sp.GetRequiredService<ISpeechEngine>())` antes de devolverlo.
   El registro es idempotente para el mismo `engine.Id` + instancia, de modo que no hay
   duplicados aunque el contenedor entregue la misma instancia más de una vez.
2. **Capacidad de red verificable (V-02):** `ISpeechEngine` y `IPlatformAudioSynthesizer`
   exponen `RequiresInternet`, `CurrentVoiceId` y (para Android) `Volume`. `MauiSpeechEngine.RequiresInternet`
   delega en el adaptador nativo. La declaración del motor **nunca** basta para marcar una voz
   como local: `VoiceManager` exige una síntesis de prueba real.
3. **Restauración garantizada (V-03):** `IsAvailableOfflineAsync` captura `engine.CurrentVoiceId`
   antes de la prueba y lo restaura en un `finally` con un token propio y timeout de 5 s.
   El audio de prueba se libera también en `finally`. La restauración se reporta mediante
   `VoiceManager.ErrorOccurred` si falla. Se eliminó la antigua "restauración" al final de
   `GetVoicesAsync`, que podía sobrescribir la voz real del motor con un valor persistido.
4. **Selección segura en Android (V-04):** `SelectVoiceAsync` rechaza voces desconocidas o con
   `IsNetworkConnectionRequired`, con mensaje explícito. `ApplyVoice` filtra solo voces locales
   tanto al buscar por identificador como por cultura; si no hay ninguna, conserva la voz del
   sistema sin cambiarla silenciosamente.
5. **Enumeración resilient (V-05):** deduplicación por `motor:voz`, aislamiento de errores por
   motor y voz, y evento `ErrorOccurred` que la interfaz presenta al usuario.
6. **Selección persistida (V-06):** `MainViewModel.PersistSelectedVoiceAsync` llama a
   `VoiceManager.SelectDefaultAsync` solo para voces verificadas; el identificador se guarda
   en SQLite (`DefaultVoiceId`).

## 5. Pruebas realizadas

- `VoiceManager_ProbeRestoresPreviousVoice`
- `VoiceManager_DirectOfflineCheckRestoresPreviousVoice`
- `VoiceManager_DeduplicatesAndSurvivesEngineFailure`
- `VoiceManager_RejectsRemoteVoicesAsDefault` (existente)
- `VoiceManager_MarksOfflineOnlyAfterSuccessfulSynthesis` (existente)

## 6. Resultados

Infraestructura: **16/16 superadas** (13 existentes + 3 nuevas). Ver `pruebas-integracion.md`.

## 7. Limitaciones pendientes

- Los adaptadores Android/Windows no se pueden compilar aquí (sin workloads MAUI/Android ni JDK);
  la selección segura de voces en Android se ha revisado estáticamente pero no ejecutado en dispositivo.
- El cambio de voces del sistema operativo no invalida automáticamente la caché de verificación;
  está disponible `VoiceManager.InvalidateVerification()` pero la interfaz aún no la invoca.
