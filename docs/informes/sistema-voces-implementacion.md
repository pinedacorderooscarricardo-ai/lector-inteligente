# Sistema de voces: implementación y robustecimiento (PROMPT 02)

**Fecha:** 2026-11-21
**Alcance:** sistema de gestión de voces de Lector Inteligente. No se reconstruyó la
aplicación; se ampliaron los contratos existentes y se corrigieron defectos sobre la
arquitectura previa.
**Diagnóstico previo:** [`diagnostico-sistema-voces-prompt02.md`](diagnostico-sistema-voces-prompt02.md).

---

## 1. Arquitectura del sistema

```
UI (MainPage.xaml / MainPage.xaml.cs)
   │  enlaza VoiceOption, SelectedVoiceOption, OfflineOnly, VoiceStatus
   ▼
MainViewModel  ──► VoiceManager (Lector.Infrastructure)
   │                  ├─ Diccionario de motores (ConcurrentDictionary)
   │                  ├─ Caché de verificación con caducidad
   │                  └─ ISpeechEngineStateKeeper (captura/restaura estado)
   │                         ▼
   │              ISpeechEngine = MauiSpeechEngine (Lector.App)
   │                         ▼
   │              IPlatformAudioSynthesizer
   │               ├─ AndroidSpeechSynthesizer (TextToSpeech, API 21+)
   │               └─ WindowsSpeechSynthesizer (Windows.Media.SpeechSynthesis)
   ▼
ReadingCoordinator → ISpeechPlaybackEngine → SynthesizeAsync → IAudioOutput
```

**Regla de capas:** `Lector.Core` y `Lector.Infrastructure` no contienen ninguna referencia
a Android ni a Windows. La detección de plataforma vive únicamente en `MauiProgram.cs`.
No se añadió ningún paquete NuGet.

## 2. Flujo de inicialización

1. `MauiProgram.CreateMauiApp()` registra `ITextToSpeech`, el adaptador nativo y la salida
   de audio correspondientes a la plataforma.
2. `ISpeechEngine` se construye con una factoría explícita que inyecta el adaptador nativo
   si existe (y `null` si no). Así no dependemos del manejo de parámetros opcionales del
   contenedor.
3. La factoría de `VoiceManager` llama a `RegisterEngines(...)` y después a
   `EnsureHasEngines()`. Si no hay motores, la aplicación **falla en el arranque** con un
   mensaje explícito: `VoiceManager` nunca queda sin motores de forma silenciosa.
4. `MainPage.OnAppearing` llama a `LoadVoicesAsync()`, que solo enumera la primera vez.
   "Actualizar voces" invalida la caché y repite la verificación.

## 3. Registro de motores

- `RegisterEngine` es **idempotente** para la misma instancia y devuelve `bool`.
- Registrar una instancia distinta con el mismo `Id` **invalida su caché de verificación**:
  la instancia nueva no hereda resultados ajenos.
- `RegisterEngines` registra en lote y convierte cada fallo en un `ErrorOccurred`,
  sin impedir el registro de los demás motores.
- `HasEngines`, `EngineCount` y `RegisteredEngineIds` hacen observable el registro.
  `EnsureHasEngines()` lanza una excepción informativa si está vacío.
- Los diccionarios internos son `ConcurrentDictionary`; `GetVoicesAsync` trabaja sobre un
  *snapshot* para evitar carreras con registros concurrentes.

## 4. Descubrimiento de voces

Cada `VoiceAvailability` expone: identificador, nombre, idioma legible (`Language`), código
de idioma (`Culture`), plataforma, motor, `IsInstalled`, `IsDownloaded`, `RequiresInternet`,
estado (`VoiceAvailabilityState`) y, si falló, `VerificationError`. Los datos que la
plataforma no informa se dejan en `null`: **nunca se inventan valores positivos**.

| Estado | Significado |
|---|---|
| `VerifiedOffline` | Generó audio real en la prueba local (con timeout). |
| `Installed` | Instalada, pero sin verificación concluyente. |
| `RequiresInternet` | La plataforma declara que necesita red. |
| `VerificationFailed` | Falló la síntesis o el audio no era plausible. |
| `Unavailable` / `Unknown` | No disponible / no determinado. |

- Deduplicación en dos niveles: por `motor:voz` dentro de cada motor y por identificador de
  voz entre motores (prefiere la voz verificada como local).
- Un motor que falla al enumerar no impide descubrir las voces de los demás; emite error.

## 5. Selección

- El `Picker` ya no usa el texto visible como clave: enlaza `VoiceOption`, cuya identidad
  es `EngineId:VoiceId`. Las etiquetas muestran nombre, cultura, plataforma y si es local.
- `SelectedVoiceOption` serializa los cambios con un `SemaphoreSlim` y solo aplica el último;
  no dispara una re-enumeración completa porque usa `SelectAvailableAsync`.
- El modo "Solo voces locales" (persistido) excluye las voces no verificadas. Al desactivarlo
  se muestran todas **con su estado real**; no se afirma que funcionen sin Internet.
- Si la voz persistida desaparece o deja de ser local, se limpia `DefaultVoiceId`, se informa
  en `VoiceStatus` y se propone una alternativa de forma explícita (nunca un cambio silencioso).
- El `VoiceId` seleccionado llega al motor de reproducción por la ruta ya existente:
  `PlayAsync → PlaybackRequest.VoiceId → SpeechRequest.VoiceId → SynthesizeAsync`.

## 6. Verificación offline

1. Se descarta la voz si la plataforma declara que requiere red; no se hace prueba.
2. Se captura el estado completo del motor mediante `ISpeechEngineStateKeeper`
   (voz, velocidad, tono y volumen). Si el motor no implementa la capacidad, se conserva
   la compatibilidad restaurando solo la voz.
3. Se selecciona la candidata y se sintetiza `"hola"` con un `CancellationTokenSource`
   enlazado al llamador y con tiempo límite de 5 s (configurable en pruebas).
4. `AudioProbe` valida el búfer: longitud positiva, bytes no vacíos y, si la firma es
   RIFF/WAVE, cabecera coherente y bloque `data` con tamaño > 0. **Una respuesta exitosa
   de la API no basta**: el audio debe ser plausible.
5. Se libera el audio de prueba y se restaura el estado completo en `finally`, con un token
   propio para que la cancelación del llamador no impida la restauración.
6. Solo se cachean resultados concluyentes: 10 min para los correctos y 1 min para los de
   audio inválido. **Timeouts y excepciones no se cachean** (son no concluyentes) y se
   informan mediante `ErrorOccurred`.
7. La caché se invalida al sustituir un motor, al pulsar "Actualizar voces" o explícitamente
   con `InvalidateVerification(engineId?)`.

## 7. Android (cambios y API reales)

- **Reintento de inicialización corregido:** cada intento crea su propio `InitListener` y
  su `TaskCompletionSource`, con timeout de 10 s. Un fallo ya no envenena los reintentos;
  el motor fallido se apaga y se libera antes de descartarlo.
- **Cancelación real:** al cancelar se llama a `TextToSpeech.Stop()`, se registra la ruta
  del WAV para borrarlo cuando llegue el callback nativo y se mantiene el semáforo hasta
  que la operación nativa termina (con gracia acotada de 750 ms). Evita concurrencia sobre
  el objeto nativo y temporales huérfanos.
- **Volumen corregido:** `SetVolume` actualiza el mismo estado que expone `Volume`, que es
  lo que lee `AndroidAudioOutput`; `SpeakAsync` lo aplica igual que `SynthesizeAsync`.
- **Identificador estable:** `VoiceKey = Name|Locale.ToLanguageTag()`. Se aceptan los IDs
  antiguos (solo `Name`) para no perder preferencias ya guardadas.
- **Serialización:** enumeración, selección, síntesis y restauración comparten el semáforo.
- API usadas (disponibles desde **API 21**, el mínimo declarado en el manifiesto):
  `TextToSpeech.Voices`, `Voice.Name`, `Voice.Locale`, `Voice.Locale.ToLanguageTag()`,
  `Voice.IsNetworkConnectionRequired`, `TextToSpeech.SetVoice`, `SynthesizeToFile`,
  `SynthesizeToFile` + `UtteranceProgressListener` y `TextToSpeech.IOnInitListener`.

## 8. Windows (cambios)

- `SelectVoiceAsync` valida contra `SpeechSynthesizer.AllVoices` y lanza si la voz no está
  instalada; `CurrentVoiceId` refleja la voz real del sintetizador.
- `Stop()` cancela una fuente de token interna (sin recrear el `SpeechSynthesizer`); la
  síntesis enlaza ese token con el del llamador.
- Todas las operaciones nativas comparten el semáforo; `DisposeAsync` es idempotente
  (el DI y el reproductor pueden liberar el mismo singleton dos veces).
- Se conservan los silencios a cero entre fragmentos y el stream WinRT sin copiar.

## 9. Cambios realizados (archivos)

**Contratos y modelos**
- `src/Lector.Shared/Enums/Enumerations.cs` — `VoiceAvailabilityState`.
- `src/Lector.Shared/Models/SpeechVoice.cs` — idioma, plataforma y flags tri-estado.
- `src/Lector.Core/Abstractions/SpeechInterfaces.cs` — `Platform`, `ISpeechEngineStateKeeper`, `SpeechEngineState`.
- `src/Lector.Core/Abstractions/AudioInterfaces.cs` — `Platform` en el sintetizador nativo.
- `src/Lector.Core/Audio/AudioProbe.cs` — **nuevo**, validación del búfer.

**Gestión y composición**
- `src/Lector.Infrastructure/Voice/VoiceManager.cs` — registro, caché, estados, verificación, selección.
- `src/Lector.App/MauiProgram.cs` — factorías y `EnsureHasEngines()`.

**Adaptadores e interfaz**
- `src/Lector.App/Speech/MauiSpeechEngine.cs`
- `src/Lector.App/Speech/AndroidSpeechSynthesizer.cs`
- `src/Lector.App/Speech/WindowsSpeechSynthesizer.cs`
- `src/Lector.App/ViewModels/MainViewModel.cs`
- `src/Lector.App/Views/MainPage.xaml`, `src/Lector.App/Views/MainPage.xaml.cs`

**Pruebas y documentación**
- `tests/Lector.Infrastructure.Tests/InfrastructureTests.cs`
- `tests/Lector.Core.Tests/AudioProbeTests.cs` — **nuevo**
- `docs/informes/diagnostico-sistema-voces-prompt02.md` — **nuevo**
- este documento.

## 10. Pruebas ejecutadas

Comandos (SDK 10.0.404 en `%LOCALAPPDATA%\Microsoft\dotnet`):

```
dotnet build src/Lector.Core/Lector.Core.csproj
dotnet build src/Lector.Infrastructure/Lector.Infrastructure.csproj
dotnet test tests/Lector.Core.Tests/Lector.Core.Tests.csproj
dotnet test tests/Lector.Infrastructure.Tests/Lector.Infrastructure.Tests.csproj
```

| Suite | Antes | Después | Resultado |
|---|---|---|---|
| Lector.Core.Tests | 122 | 131 | ✅ 131 superados, 0 fallidos, 0 omitidos |
| Lector.Infrastructure.Tests | 16 | 37 | ✅ 37 superados, 0 fallidos, 0 omitidos |
| **Total** | **138** | **168** | ✅ **168 ejecutadas, 168 superadas, 0 fallidas** |

Compilación de `Lector.Core` y `Lector.Infrastructure` en `net10.0`: **0 errores, 0 advertencias**.

Categorías cubiertas por las pruebas nuevas (implementaciones simuladas, sin dispositivo):
registro de motores, prevención de duplicados, enumeración, selección, persistencia entre
instancias, voz no disponible, voz incompatible con offline, cancelación del llamador,
timeout, errores de inicialización, fallo de síntesis, audio inválido, cambio de voz,
ausencia de motores y restauración completa del estado (con y sin `ISpeechEngineStateKeeper`).

## 11. Resultados Android y Windows

**No verificados en dispositivo.** Este entorno no tiene cargas `maui`/`android`, JDK ni
dispositivo, y la restauración del paquete de Windows falló previamente por red
(`Microsoft.Windows.SDK.NET.Ref`). Los adaptadores se han revisado estáticamente y contra
la documentación oficial de API; no se declara ninguna plataforma terminada.

La documentación de las pruebas de integración pendientes está en
[`pruebas-integracion.md`](pruebas-integracion.md) y en
[`estado-de-etapas.md`](../estado-de-etapas.md).

## 12. Limitaciones pendientes

1. Compilación y ejecución real de Android y Windows (sin workloads/JDK/dispositivo).
2. Prueba de aislamiento de red en dispositivo.
3. `AudioProbe` valida la estructura del búfer, no lo decodifica: detecta streams vacíos,
   rellenos de ceros y WAV con cabecera inválida, pero no sustituye a un reproductor.
4. La deduplicación entre motores usa el identificador de voz; dos voces con el mismo ID
   y distinta cultura se colapsan, priorizando la verificada.
5. Los perfiles de voz (`VoiceProfile`) siguen sin exponerse en la interfaz; `ApplyProfile`
   no valida la voz contra el catálogo actual.
6. El texto de prueba es fijo ("hola"): una voz de otro idioma podría producir audio muy
   corto. El `Culture` sí se envía al motor.
7. Los eventos `ProgressChanged` de los motores siguen sin conectarse a la interfaz (deuda
   preexistente documentada).

---

## 13. Informe final

### 1. Problemas originales
El sistema tenía 22 defectos documentados en el diagnóstico previo. Los cuatro críticos:
reintento de inicialización de Android permanentemente roto; cancelación que dejaba la
síntesis nativa viva (concurrencia y WAV huérfanos); prueba offline que no restauraba
velocidad/tono/volumen; y caché de verificación que se envenenaba al sustituir un motor.
Además: motores sin observabilidad, metadatos de voz insuficientes, claves de selección por
`DisplayName`, volumen Android ineficaz, `Stop()` vacío en Windows y doble dispose.

### 2. Causas identificadas
Contratos incompletos (`ISpeechEngine` no exponía plataforma ni captura/restauración de
estado); punto de composición sin validación del registro; verificación implementada como
un booleano sin estado, error ni caducidad; y uso de propiedades de presentación como
identidad de voz. No había dependencias de red: el problema era de cableado y de modelo.

### 3. Correcciones realizadas
Registro idempotente y tolerante a fallos con `EnsureHasEngines()`; `VoiceAvailabilityState`
y metadatos tri-estado; `AudioProbe` + timeout/cancelación diferenciados + no cacheo de
fallos transitorios + `ISpeechEngineStateKeeper`; `VoiceOption` con clave estable, modo
offline explícito y reconciliación de voz desaparecida; Android con init por generación,
cancelación nativa y volumen corregido; Windows con validación de voz, `Stop()` efectivo y
dispose idempotente; interfaz con estado visible y actualización manual.

### 4. Archivos modificados
16 existentes + 4 nuevos. Listado completo en la sección 9.

### 5. Pruebas anteriores y posteriores
Antes: 122 + 16 = 138. Después: **131 + 37 = 168**, 0 fallidas. Se añadieron 9 pruebas de
`AudioProbe` y 21 de infraestructura; se adaptaron 2 motores simulados existentes a los
contratos ampliados.

### 6. Resultado de compilación
`net10.0` (núcleo, infraestructura y pruebas): ✅ 0 errores, 0 advertencias.
`Lector.App` (Android/Windows): ⚠️ no compilable en este entorno (sin workloads/JDK y con
restauración WinRT fallida por red). **No se declara validado.**

### 7. Estado de Android
Código corregido y revisado estáticamente contra la documentación oficial de API 21+.
Sin compilación ni prueba en dispositivo: **pendiente**.

### 8. Estado de Windows
Código corregido y revisado estáticamente. Sin compilación de plataforma ni prueba en
dispositivo: **pendiente**.

### 9. Limitaciones
Sin dispositivo no se pueden medir latencia, silencios entre fragmentos ni memoria; no se
ha ejecutado el aislamiento de red real; `AudioProbe` no decodifica audio; los perfiles de
voz no están en la interfaz; el texto de prueba es fijo. Listado completo en la sección 12.

### 10. Requisitos todavía pendientes
1. Instalar workloads `maui`/`android` y JDK 17; compilar ambos TFMs de `Lector.App`.
2. Ejecutar en dispositivo: cambio de voz, cancelación a mitad de lectura, borrado de
   temporales, instalación/desinstalación de voces y prueba con red desconectada.
3. Conectar `ProgressChanged` a la interfaz y exponer perfiles de voz si se requieren.
4. Anotar resultados reales de plataforma en `estado-de-etapas.md` antes de cerrar la fase.
