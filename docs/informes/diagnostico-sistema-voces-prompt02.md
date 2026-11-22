# Diagnóstico previo del sistema de voces (PROMPT 02)

**Fecha:** 2026-11-21
**Estado:** auditoría anterior a cualquier modificación de código de esta fase.
**Método:** lectura estática de los 10 componentes solicitados y de sus dependencias
(`SpeechPlaybackEngine`, `ReadingCoordinator`, adaptadores de audio, `LocalStore`, pruebas
y documentación). Línea base ejecutada: núcleo **122/122**, infraestructura **16/16**,
SDK 10.0.404, **sin cargas MAUI/Android instaladas**.

## 1. Mapa de relaciones (cómo funciona hoy)

1. **Registro de motores.** `MauiProgram.CreateMauiApp()` registra `ITextToSpeech`,
   `IPlatformAudioSynthesizer` (Windows o Android), `ISpeechEngine → MauiSpeechEngine`,
   `IAudioOutput`, `ISpeechPlaybackEngine`, `ITextProcessor`, `LocalStore` y, mediante una
   factoría, `VoiceManager`. Esa factoría llama a `RegisterEngine(sp.GetRequiredService<ISpeechEngine>())`.
   `RegisterEngine` es idempotente solo para el mismo `Id` **y** la misma instancia.
2. **Descubrimiento.** `VoiceManager.GetVoicesAsync()` itera los motores registrados,
   llama a `engine.GetAvailableVoicesAsync(ct)`, deduplica por `engineId:voice.Id`, aisla
   excepciones por motor y emite `ErrorOccurred`. `MauiSpeechEngine` delega en el adaptador
   nativo; Android usa `TextToSpeech.Voices`, Windows usa `SpeechSynthesizer.AllVoices`.
3. **Selección.** La UI enlaza `MainViewModel.SelectedVoice` (una **cadena con el
   `DisplayName`**) a un `Picker`. El `setter` llama a `VoiceManager.SelectDefaultAsync`,
   que exige voz verificada, persiste `DefaultVoiceId` en SQLite y aplica la voz al motor.
   `PlayAsync` reenvía `Voice.Id` dentro de `PlaybackRequest` → `SpeechRequest` →
   `SynthesizeAsync` del motor. El motor, a su vez, aplica voz/rate/pitch/volumen.
4. **Disponibilidad.** `IsAvailableOfflineAsync` exige `voice.IsOffline && !engine.RequiresInternet`,
   selecciona la voz candidata, sintetiza `"hola"` con timeout de 5 s, comprueba `CanRead`
   y `Length > 0`, libera el stream y restaura **solo la voz anterior** en `finally`.
   El resultado se cachea indefinidamente por `engineId:voiceId`.
5. **Audio.** `SpeechPlaybackEngine` usa un canal acotado; el productor sintetiza con
   reintentos; el consumidor reproduce y libera streams. Windows usa `MediaPlayer` sobre
   `MemoryStream`; Android usa `MediaPlayer` sobre `TempAudioFileStream` (WAV temporal).
6. **Errores.** `VoiceManager.ErrorOccurred` y `ISpeechPlaybackEngine.ErrorOccurred`
   alimentan `MainViewModel.Status`. Hay aislamiento por motor/voz en la enumeración.
7. **Memoria.** Streams de prueba y de fragmentos se liberan; Android limpia temporales
   huérfanos al iniciar. El caché de verificación solo se limpia con `InvalidateVerification()`,
   que nadie invoca.
8. **Configuración.** `LocalStore` (SQLite) conserva `DefaultVoiceId`, `ActiveProfileId`,
   velocidad y conmutadores. Los perfiles de voz existen pero no se exponen en la UI.

## 2. Defectos y carencias identificados

| ID | Hallazgo | Archivo:símbolo | Gravedad |
|---|---|---|---|
| D-01 | No hay forma de saber si `VoiceManager` tiene motores: `RegisterEngine` devuelve `void`, no existe `HasEngines`/`EngineCount` y `GetVoicesAsync()` devuelve lista vacía **sin ninguna señal**. Si la factoría de DI falla al resolver el motor nativo, la app no arranca o la lista sale vacía en silencio. | `VoiceManager.cs:31-38,40-90`; `MauiProgram.cs:57-62` | Alta |
| D-02 | No hay "registro automático de motores compatibles" centralizado: el cableado es manual y no tolera fallos parciales de inicialización. Un segundo motor con el mismo `Id` pero distinta instancia sustituye al anterior sin aviso. | `VoiceManager.cs:31-38`; `MauiProgram.cs:33-43` | Alta |
| D-03 | `SpeechVoice`/`VoiceAvailability` no exponen plataforma, idioma legible, estado de disponibilidad ni los tres estados que exige la verificación (instalada / descargada / compatible local / requiere red / indeterminado). La UI solo muestra `DisplayName`. | `SpeechVoice.cs:6-17`; `VoiceManager.cs:238`; `MainPage.xaml:48` | Alta |
| D-04 | Verificación offline: `CanRead && Length > 0` no comprueba que el audio sea **válido**; un stream de 1 byte o relleno de ceros se acepta. Un timeout se cachea como `false` permanente y no se informa. El `catch` genérico silencia la excepción. | `VoiceManager.cs:96-146` | Alta |
| D-05 | La prueba restaura la voz, pero **no** restaura velocidad/tono/volumen. En Android `SynthesizeAsync` llama a `SetSpeechRate`, `SetPitch` y `ApplyVolume(1.0)`; en Windows `ApplyVoice`/`ConfigureOptions` mutan el sintetizador. Verificar una voz altera la configuración efectiva del motor. | `VoiceManager.cs:109,141`; `AndroidSpeechSynthesizer.cs:95-98`; `WindowsSpeechSynthesizer.cs:68-69` | Alta |
| D-06 | Caché sin caducidad ni invalidación automática; `InvalidateVerification()` nunca se llama. No hay forma de "actualizar voces" cuando el usuario instala/desinstala voces del sistema. | `VoiceManager.cs:19,102-104,235`; `MainPage.xaml.cs:15-19` | Media |
| D-07 | `MainViewModel` indexa las voces por `DisplayName` en un `Dictionary`; dos voces con el mismo nombre colisionan y se sobreescriben. Asignar `SelectedVoice` en `LoadVoicesAsync` dispara la persistencia (y una nueva enumeración) en cada aparición de la página; si la voz persistida ya no existe, se selecciona la primera **silenciosamente**. | `MainViewModel.cs:28,156-179,210-236` | Alta |
| D-08 | No existe un modo offline explícito: la UI oculta todas las voces no verificadas, pero no informa de por qué, ni permite distinguir "requiere conexión" de "no se pudo determinar", ni avisa cuando no hay alternativa local. | `MainViewModel.cs:218-230`; `MainPage.xaml:45-53` | Media |
| D-09 | Android: `GetAvailableVoicesAsync` y `SelectVoiceAsync` no usan `_gate`, por lo que pueden ejecutarse mientras `SynthesizeAsync` está usando el `TextToSpeech` nativo. La cancelación de `SynthesizeAsync` no llama a `tts.Stop()`, así que la síntesis nativa continúa. El `InitListener` no tiene timeout: un `OnInit` que nunca llega bloquea el descubrimiento. | `AndroidSpeechSynthesizer.cs:61-86,88-130,165-200` | Alta |
| D-10 | Windows: `Stop()` está vacío (la cancelación real depende de que WinRT respete el token); `SelectVoiceAsync` acepta cualquier identificador y no comprueba que esté en `AllVoices`, cambiando `CurrentVoiceId` aunque la voz no exista. | `WindowsSpeechSynthesizer.cs:56-61,96` | Alta |
| D-11 | Si el motor no tiene voces o todas fallan, no se distingue entre "no hay motores", "no hay voces", "todas requieren red" y "falló la verificación": todo acaba en el mismo mensaje genérico. | `VoiceManager.cs:40-90`; `MainViewModel.cs:229-230` | Media |
| D-12 | Duplicados entre motores: la deduplicación es por `engineId:voice.Id`, así que la misma voz (mismo `Id`) puede aparecer dos veces en la lista de la UI si dos motores la exponen. | `VoiceManager.cs:43,67` | Media |
| D-13 | `DisposeAsync` de los adaptadores nativos dispone `_gate` sin cancelar primero las operaciones pendientes; `AndroidAudioOutput`/`WindowsAudioOutput` puede recibir callbacks nativos después de la liberación. Windows no es idempotente y el DI + `SpeechPlaybackEngine` liberan dos veces el mismo motor. | `AndroidSpeechSynthesizer.cs:270-279`; `WindowsSpeechSynthesizer.cs:130-144`; `SpeechPlaybackEngine.cs:392-398` | Media |
| D-14 | **Reintento de inicialización de Android roto:** `_initListener` tiene un único `TaskCompletionSource`. Tras un fallo, se crea un `TextToSpeech` nuevo pero se reutiliza el TCS ya completado en `false`: todos los intentos posteriores fallan al instante y fugan instancias nativas. | `AndroidSpeechSynthesizer.cs:30,61-86,281-288` | Crítica |
| D-15 | **Cancelación de Android incompleta:** `ct.Register` solo cancela la espera, no llama a `tts.Stop()`; `SynthesizeToFile` sigue escribiendo el WAV, el `_gate` se libera prematuramente (concurrencia nativa) y el archivo puede quedar huérfano porque se borra antes de que termine la escritura. | `AndroidSpeechSynthesizer.cs:88-130` | Crítica |
| D-16 | `SetVolume()` escribe `_volume`, campo que nadie lee: `IPlatformAudioSynthesizer.Volume` devuelve `VolumeHint`, que solo se actualiza desde el `SpeechRequest`. El volumen configurado desde la UI no tiene efecto en Android; `SpeakAsync` tampoco lo aplica. | `AndroidSpeechSynthesizer.cs:36,48,132-163,202-220` | Alta |
| D-17 | Envenenamiento de caché entre instancias: `_offlineCache` se indexa por `engineId:voice.Id`, pero `RegisterEngine` permite sustituir el motor con otra instancia con el mismo `Id`: la nueva hereda verificaciones ajenas. Además ambos diccionarios son `Dictionary` no seguros y `OnAppearing` puede disparar cargas solapadas. | `VoiceManager.cs:18-19,31-38,102,144`; `MainPage.xaml.cs:15-19` | Alta |
| D-18 | Android usa `Voice.Name` como identificador persistido: es localizable, no garantizado único y cambia con el idioma del sistema. Debe derivarse de `(Name, Locale)`. | `AndroidSpeechSynthesizer.cs:172-185,191,234` | Media |
| D-19 | Fallos transitorios (timeout) se cachean como "no offline" definitivamente; no se distingue "verificación negativa" de "no concluyente". | `VoiceManager.cs:102-145` | Media |
| D-20 | Si `CurrentVoiceId` es `null` (arranque), no se puede restaurar la voz del sistema: la enumeración deja el motor en la primera voz probada. | `VoiceManager.cs:150-152`; `AndroidSpeechSynthesizer.cs:34,46` | Media |
| D-21 | `ApplyProfile` persiste una voz sin verificar; `DefaultVoiceId` obsoleto nunca se limpia; el `setter` de `SelectedVoice` dispara persistencia fire-and-forget no serializada (posible orden invertido) y una nueva enumeración completa. | `VoiceManager.cs:175-210`; `MainViewModel.cs:156-179,210-236` | Media |
| D-22 | El selector "Idioma" controla el procesamiento **y** el `Culture` del TTS, pero no la voz: voz española + idioma "English" produce procesamiento inglés con voz española. | `MainViewModel.cs:247,266-269`; `MainPage.xaml:47-50` | Media |

## 3. Causa raíz común

La intervención anterior dejó la arquitectura correcta pero **incompleta en los contratos**:
`ISpeechEngine` no expone la plataforma ni un mecanismo de captura/restauración de estado;
`VoiceAvailability` no modela los matices de disponibilidad que exige el enunciado; y el
punto de composición (`MauiProgram`) no valida que el registro haya tenido éxito. La
verificación offline se implementó como un "probe booleano" en lugar de un diagnóstico
con estado, error y caducidad. La UI, por su parte, usa el texto visible como clave, lo
que acopla presentación e identidad.

## 4. Principios para la corrección

- No reescribir la arquitectura: ampliar contratos con miembros opcionales/por defecto y
  mantener `MauiSpeechEngine`, `VoiceManager`, `SpeechPlaybackEngine` y el patrón MVVM.
- Ninguna dependencia de Android/Windows en `Lector.Core` ni en `Lector.Infrastructure`.
- Toda afirmación de "offline" debe apoyarse en una síntesis real y un búfer no vacío y
  plausible; lo que la plataforma no informa se representa como "indeterminado", nunca
  como `true`.
- Errores informativos vía `ErrorOccurred`; ningún `catch` vacío en rutas de decisión.
- Caché con caducidad e invalidación explícita; sin consultas repetidas innecesarias.
- Cambios pequeños, con `dotnet test` de núcleo e infraestructura después de cada bloque.

## 5. Verificación disponible en este entorno

- ✅ Compilación y pruebas de `Lector.Core`, `Lector.Infrastructure`, `Lector.Shared` y
  los dos proyectos de pruebas (`net10.0`).
- ❌ Compilación de `Lector.App` para Android/Windows: no hay workloads `maui`/`android`
  ni JDK; tampoco hay dispositivo. El código de plataforma se revisará estáticamente y
  su estado se documentará como **no verificado**, sin declararlo terminado.
