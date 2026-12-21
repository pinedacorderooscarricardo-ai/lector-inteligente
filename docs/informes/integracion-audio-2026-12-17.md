# Pruebas de integración reales del motor de audio

**Fecha:** 2026-12-17
**Rama:** `trabajo/integracion-audio` (worktree aislado); verificación posterior sobre `main` (`bb4a7fd`) con los archivos de loopback de la FASE H y cambios locales de otros frentes.
**Entorno de ejecución:** Microsoft Windows 10 Enterprise LTSC 10.0.17763, x64, equipo `DESKTOP-L8TRV6U`,
SDK .NET 10.0.404 / runtime .NET 10.0.15, 3 dispositivos de audio de salida y 32 voces
SAPI instaladas (10 locales nativas es-ES/MX/US y 22 «Online» de nube).
**Alcance:** infraestructura de integración real (no simulada) del motor de audio,
ejecutada hasta donde el hardware disponible lo permite; lo que exige dispositivo
Android o intervención manual queda identificado, no declarado.

**Actualización de verificación (2026-12-18 UTC):** se añadió la captura loopback
WASAPI de la FASE H (D-20 y D-21), se reejecutaron las suites de integración sobre el
árbol vigente y quedaron verdes: `Lector.Integration.Core` 21/21 y
`Lector.Integration.Windows` **30/30** (22 clase B + 8 clase D, ninguna omitida).
Evidencia de la última ejecución completa de Windows:
`tests/artifacts/integracion/20261217-203046-9052d5/`.

## 1. Resumen ejecutivo

| Suite | Pruebas | Resultado |
|---|---:|---|
| `Lector.Integration.Core` (clase A: pipeline real, proveedor de tono sintético, salida en memoria) | 21 | ✅ 21/21 (reverificado 2026-12-18 UTC) |
| `Lector.Integration.Windows` (SAPI/WinRT/MediaPlayer reales + loopback WASAPI) | 30 | ✅ 30/30 (última ejecución: 3 min 51 s) |
| `Lector.Integration.Windows` ejecutadas en CI (clase B, sin hardware de audio) | 22 | ✅ vía `--filter Clase=B` (filtro sin cambios; D-20/D-21 son clase D) |
| Android real (TTS/audio) | 0 | ⚠️ **No ejecutado**: sin dispositivo ni emulador |

No se declara terminada la validación en Android: `adb devices` no lista ningún
dispositivo y no hay emulador instalado. En Windows la validación objetiva del audio
incluye ya captura loopback WASAPI real (D-20 y D-21); no se declara calidad acústica
ni perceptual (inteligibilidad, naturalidad), que requiere escucha humana.

## 2. FASE A — Auditoría de cobertura real

### 2.1 Qué existe

- **Suites unitarias:** `Lector.Core.Tests`, `Lector.Infrastructure.Tests`,
  `Lector.Cli.Tests` y `Lector.App.Tests` (las cifras vigentes de esta rama son
  635/178/34/145 según el último commit; no se eliminó ninguna).
- **Integración ya existente:** `Lector.Integration.Core` (motor real + segmentador
  real + procesador real; proveedor de tono sintético determinista y salida en
  memoria) y `Lector.Integration.Support` (arnés, evidencia JSONL, analizador WAV/PCM,
  captura en memoria, PcmCapture para la captura loopback). **No estaban en la solución,
  ni en CI, y `Lector.Integration.Core` no compilaba** (faltaba un `using`); además,
  7 de sus 21 pruebas tenían expectativas obsoletas. Se corrigió sin tocar el motor
  (ver §9).

### 2.2 Matriz de cobertura por componente y plataforma

| Componente | Unitarias | Integración simulada | Integración real Windows | Integración real Android |
|---|---|---|---|---|
| `SpeechPlaybackEngine` | ✅ Core.Tests | ✅ clase A (A-01…A-11) | ✅ SAPI real (B-10…B-16, D-21 con salida real y loopback) | ⚠️ No ejecutada |
| `DirectSpeechPlaybackEngine` | ✅ Core/App.Tests | ✅ dobles de plataforma | ✅ SAPI real (D-10, D-11) | ⚠️ No ejecutada |
| `SapiSpeechEngine` | ✅ CLI.Tests | — | ✅ SAPI real (B-01…B-09) | n/a |
| `WindowsSpeechSynthesizer` (adaptador app) | ✅ App.Tests con dobles | — | ✅ fuente de producción enlazada (B-20…B-24) | n/a |
| `WindowsAudioOutput` (adaptador app) | ✅ App.Tests con dobles | — | ✅ fuente de producción enlazada (D-01…D-04, D-20, D-21) | n/a |
| `AndroidSpeechSynthesizer` / `AndroidAudioOutput` | ⚠️ Sin cobertura directa | — | n/a | ⚠️ **No ejecutada** |
| `MauiSpeechEngine` | ✅ App.Tests | — | ⚠️ Requiere app MAUI en ejecución | ⚠️ Requiere dispositivo |
| `PlaybackSession` / `CliPlaybackCoordinator` | ✅ CLI.Tests | ✅ clase A (estados/sesión) | ✅ indirecta en pipeline | ⚠️ No ejecutada |
| `VoiceManager` / catálogo de voces | ✅ Infrastructure.Tests | ✅ fakes | ✅ catálogo SAPI real (B-01/B-02) | ⚠️ No ejecutada |
| Ciclo de vida de la app (fondo/primer plano) | ✅ App.Tests (ViewModel) | — | ⚠️ **No ejecutado** (app MAUI no arrancable aquí) | ⚠️ **No ejecutado** |
| Configuración Android / Windows | ✅ Comprobación de capas | — | ✅ Compilación MAUI documentada en la rama | ⚠️ Ejecución pendiente |

## 3. FASE B — Infraestructura de integración

Estructura final (adaptada a la existente, sin duplicarla):

```
tests/
  Lector.Integration.Support/     arnés común: evidencia JSONL, análisis WAV/PCM,
                                  captura en memoria, proveedor de tono, PcmCapture
  Lector.Integration.Core/        clase A (cualquier máquina, sin hardware ni TTS)
  Lector.Integration.Windows/     clase B/D: SAPI, WinRT, MediaPlayer reales y
                                  captura loopback WASAPI (WasapiLoopbackCapture)
```

`WasapiLoopbackCapture` es infraestructura de prueba (no código de producción): abre
un cliente WASAPI en modo compartido sobre el endpoint de reproducción por defecto
con `AUDCLNT_STREAMFLAGS_LOOPBACK`, usa el formato de mezcla del sistema, contabiliza
paquetes silenciosos, marcas de discontinuidad y saltos de `devicePosition` (rellena
los huecos con silencio hasta 3 s por hueco para no falsear la línea de tiempo) y
convierte la captura (float32 o PCM 16/24/32) a mono. Tope de captura: 64 MB.

`Lector.Integration.Windows` (`net10.0-windows10.0.19041.0`) referencia `Lector.Cli`
(motor SAPI de producción) y **enlaza sin modificar** las fuentes de producción de la
app: `WindowsSpeechSynthesizer.cs`, `WindowsAudioOutput.cs`, `PlatformGate.cs`,
`RotatingStopTokenSource.cs`, `SpeechStreamCopier.cs` e `IPlatformAudioSynthesizer.cs`.
No se copió ni alteró ningún adaptador para las pruebas: la app MAUI completa no se
puede referenciar desde un host de consola, así que se compila su código real.

Cada escenario escribe evidencia en `tests/artifacts/integracion/<runId>/`
(`evidence.jsonl` + `run.json` + política en `policy.txt`, WAV acotado a 32 MB por
ejecución y retención de las 10 últimas). Directorio excluido por `.gitignore`.
`ScenarioScope.Skip(reason)` registra un escenario como **Skipped**, nunca como Passed.

## 4. FASE C — Integración real Android: NO EJECUTADA

| Comprobación | Estado |
|---|---|
| `adb devices` | Vacío (adb existe en `%LOCALAPPDATA%\Android\Sdk\platform-tools`, sin dispositivos) |
| Emulador Android | No instalado |
| Dispositivo físico | No disponible |

Por tanto **no** se ejecutaron: inicialización del TTS Android, enumeración y selección
de voces, síntesis, reproducción, pausa/reanudación, cancelación, liberación de
`MediaDataSource`/temporales, recuperación de errores, textos extensos, saltos ni
sincronización del indicador en Android.

Para completarlo hace falta: (1) un emulador con imagen de sistema que incluya el motor
TTS de Google o un dispositivo físico con motor TTS; (2) un proyecto de instrumentación
Android que aloje las pruebas (xUnit no corre directamente en `net10.0-android`: se
necesita un runner tipo `dotnet test` con `XHarness`/`adb`, o una Activity de
instrumentación); (3) implementar el andamiaje de evidencia en el almacenamiento de la
app y extraerlo con `adb pull`. No se crea ese proyecto sin poder compilarlo ni
ejecutarlo: sería un artefacto no verificado.

## 5. FASE D — Integración real Windows: EJECUTADA

Proveedores reales usados: SAPI 5 (`System.Speech`, 32 voces instaladas) y los
adaptadores de producción de la app. En este host el adaptador Windows usó su
**respaldo SAPI** (la activación WinRT no es utilizable en un proceso de consola sin
paquete), que es precisamente la lógica de respaldo de producción.

| Escenario | Resultado |
|---|---|
| B-01 Inicializa y enumera voces (contrastado con un oráculo `System.Speech` independiente) | ✅ |
| B-02 Selección de voz; dos voces producen WAV distintos | ✅ |
| B-03 Síntesis real: WAV PCM válido, señal, duración y silencio interno acotado | ✅ |
| B-04 Velocidad y volumen alteran duración y pico | ✅ |
| B-05 Texto extenso (>1200 caracteres) sintetizado completo | ✅ (109 s en este equipo) |
| B-06 Cancelación a mitad de síntesis + recuperación | ✅ |
| B-07 Reproducción audible por el dispositivo por defecto | ✅ (17,3 s de audio real) |
| B-08 `Stop()` corta la reproducción en curso y el motor queda reutilizable | ✅ |
| B-09 Liberación idempotente; operaciones posteriores lanzan `ObjectDisposedException` | ✅ |
| B-20 Enumera voces del adaptador Windows de la app | ✅ |
| B-21 Búfer WAV reproducible del adaptador (analizado con el analizador propio) | ✅ |
| B-22 Selección de voz válida y rechazo de la inexistente | ✅ |
| B-23 Captura/restauración atómica de voz, velocidad, volumen y tono | ✅ |
| B-24 `Stop()` durante la síntesis y recuperación posterior | ✅ tras corregir una carrera real (§9) |
| D-01 `WindowsAudioOutput` reproduce un WAV de SAPI hasta el final | ✅ |
| D-02 Pausa/reanudación de `MediaPlayer` con posición real | ✅ |
| D-03 `Stop` corta la reproducción y libera la espera | ✅ |
| D-04 `PlayAsync` no bloquea al llamador | ✅ |
| D-10 Reproducción directa real completa el fragmento | ✅ |
| D-11 `Stop` corta la reproducción directa | ✅ |
| D-20 Captura loopback del tono de calibración (1000 Hz) reproducido por `WindowsAudioOutput` | ✅ |
| D-21 Captura loopback del pipeline SAPI completo (3 fragmentos) con `WindowsAudioOutput` real | ✅ |

«No bloquea el hilo principal» se comprobó en D-04 (la tarea de reproducción no está
completada al regresar) y B-16 (`PlayAsync` regresa con la reproducción aún en curso).

**Resultados medidos en la última ejecución completa (`20261217-203046-9052d5`):**

- **D-20** (2,8 s): tono de 1000 Hz, 2,5 s; `reproduccion_ms=2649`; captura loopback
  de 2550 ms de línea de tiempo (2360 ms recibidos, 9120 fotogramas ausentes = 190 ms,
  19 paquetes discontinuos, 0 silenciosos); pico 0,25, RMS 0,1682, frecuencia medida
  **1000 Hz**, 1 región activa, silencio interno máximo 20 ms, 0 errores del reproductor.
- **D-21** (29,8 s): 150 caracteres segmentados en 3 fragmentos, 3 completados,
  estados `Initializing->Preparing->Buffering->Playing->Completed`, `reproduccion_ms=22119`,
  0 errores del motor y del reproductor; captura loopback de 10650 ms de línea de
  tiempo (9970 ms recibidos, 32640 fotogramas ausentes = 680 ms, 74 paquetes
  discontinuos, 20352 fotogramas silenciosos); pico 0,5936, RMS 0,0935, 1 región activa,
  silencio interno máximo 840 ms.
- Ambas pruebas se auto-omiten con motivo si no hay endpoint de audio o si el host no
  permite iniciar la captura loopback. En una ejecución previa aislada
  (`20261217-202554-8a0b7f`) también pasaron 2/2; allí D-21 tardó 98 s y el endpoint
  virtual marcó 69 paquetes discontinuos.

## 6. FASE E/F — Flujo completo y navegación

Ejecutados con SAPI real (B-10…B-16) y con el procesador real de texto/documento
(B-11): texto normal, documento extenso, números y símbolos (A-04 y B-11), código
(A-04), cambio de voz y parámetros (B-04), pausa/reanudación (B-12), salto adelante con
sincronización de indicador (B-13), parada/reinicio (B-14) y cancelación por token
(B-15). En la clase A se cubren además emojis, saltos consecutivos, salto durante
síntesis, salto por párrafo y salto desde pausa (A-12…A-17). La conservación de
contenido se comprueba con hashes del PCM esperado por fragmento: sin pérdidas ni
duplicaciones. En Windows, D-21 recorre además texto → segmentación →
`SpeechPlaybackEngine` → SAPI real → `WindowsAudioOutput` (MediaPlayer) → dispositivo
de salida, y la captura loopback confirma que la señal de los 3 fragmentos llega al
endpoint (con las discontinuidades del entorno registradas en la evidencia).

## 7. FASE G — Ciclo de vida y estabilidad

- **Cubierto:** inicio de reproducción, pausa, reanudación, detención, cancelación,
  reinicio del motor, múltiples sesiones consecutivas y cambios repetidos de voz
  (B-30, 4 sesiones; memoria gestionada inicial/final, memoria de trabajo y pico del
  proceso registrados en la evidencia). No se afirma ausencia de fugas: un único
  valor de memoria no lo demuestra.
- **No cubierto (no automatizable aquí):** app MAUI en segundo plano/primer plano,
  suspensión del sistema, interrupciones del sistema de audio, desconexión del
  dispositivo de salida, cierre y reapertura de la app. Requieren ejecutar la app en
  Windows (bloqueado en este equipo por `Windows App Runtime` no registrado a nivel de
  máquina, `0x80040154`) o en un Android físico, y manipulación física para las
  interrupciones. Los flujos equivalentes del ViewModel están cubiertos por
  `Lector.App.Tests` (simulados).

**Incidente registrado:** la primera versión de B-30 combinaba pausa, saltos,
cancelación y reinicio en una sola prueba y **bloqueó el host de pruebas** (blame-hang
a los 5 min; el XML de secuencia solo listaba B30). Se reescribió como sesiones
completas acotadas con timeout en cada espera y liberación final acotada. El patrón
combinado queda como riesgo pendiente de investigar con volcado de pila; las rutas
individuales sí están verdes (B-12, B-13, B-15).

## 8. FASE H — Validación objetiva del audio

- **Hecho (WAV):** análisis del WAV/PCM real con el analizador propio
  (`WavSignalAnalyzer`): existencia de señal, pico, RMS, proporción no silenciosa,
  silencio inicial/final/interno y regiones activas; hashes del PCM para detectar
  pérdidas o duplicaciones; evidencia WAV guardada por escenario.
- **Hecho (salida real):** la reproducción audible se evidencia por tiempo de reloj
  (una reproducción real dura el audio; un no-op sería instantáneo), por el estado real
  de `MediaPlayer` (posición/duración) y, desde la actualización, por **captura
  loopback WASAPI** del endpoint de reproducción por defecto (D-20 y D-21).
- **Configuración de la captura:** WASAPI en modo compartido
  (`AUDCLNT_SHAREMODE_SHARED`) con `AUDCLNT_STREAMFLAGS_LOOPBACK` sobre el endpoint
  `eRender/eMultimedia` por defecto; formato de mezcla del sistema
  (`tag=0x3 ch=2 rate=48000 bits=32`, float32 estéreo); hilo MTA propio con cliente COM
  liberado al terminar; contabiliza paquetes, silencios, discontinuidades y huecos de
  `devicePosition`, y rellena los huecos con silencio (máximo 3 s por hueco) para que la
  duración no se acorte de forma artificial.
- **Comprobado objetivamente en esta máquina:**
  - existencia de señal en la salida capturada (D-20 pico 0,25; D-21 pico 0,5936);
  - contenido: el tono de calibración de 1000 Hz se midió a **1000 Hz** (mediana de
    periodos entre cruces por cero);
  - duración activa y regiones activas (D-20: 2510 ms y 1 región; D-21: 10270 ms y
    1 región con 3 fragmentos);
  - continuidad/integridad: se registran discontinuidades, fotogramas ausentes,
    silencio interno máximo y reinicios de posición; las métricas de cada ejecución
    quedan en `evidence.jsonl` y el audio recortado en `audio/D-20-*.wav` y
    `audio/D-21-*.wav`.
- **Hallazgo del entorno (no ocultado):** este equipo virtual no renderiza en tiempo
  real estricto y su endpoint marca paquetes discontinuos y pérdidas de fotogramas
  (en la última ejecución: 19 paquetes y 190 ms ausentes en D-20; 74 paquetes y 680 ms
  ausentes en D-21). Por eso las pruebas afirman existencia de señal, frecuencia del
  tono y una duración activa mínima, y **no** exigen duración exacta ni ausencia total
  de discontinuidades; esos valores se registran para diagnóstico. No se extrapola de
  aquí una medida de calidad de audio.
- **No hecho:** evaluación perceptual/acústica (inteligibilidad, naturalidad, timbre):
  requiere escucha humana y pertenece a la clase E.

## 9. Errores encontrados y corregidos

| # | Hallazgo | Acción |
|---|---|---|
| 1 | `Lector.Integration.Core` no compilaba (`TextSegment` sin `using Lector.Core.Abstractions`) | Añadido el `using` |
| 2 | 7 pruebas de la clase A con expectativas obsoletas (recuentos fijos de fragmentos y una aserción de `CurrentVoiceId` que el motor no re-selecciona) | Expectativas derivadas del tamaño real del documento; sin tocar el motor ni eliminar pruebas |
| 3 | Carrera real en `WindowsSpeechSynthesizer` (respaldo SAPI): la cancelación completaba la tarea antes del `SpeakCompleted` de SAPI, y la síntesis siguiente sobre el sintetizador compartido se cancelaba | El callback solo pide `SpeakAsyncCancelAll`; `SpeakCompleted` completa la tarea (mismo patrón que el motor SAPI de la CLI). Verificado 2 ejecuciones seguidas |
| 4 | D-03 intermitente: la posición de `MediaPlayer` no avanzó en 20 s en la primera ejecución | Espera acotada por condición (`IsPlaying || Position > 0`, 60 s); 2 ejecuciones verdes. Es latencia de arranque del dispositivo, no una medición de calidad |
| 5 | Al desarrollar la captura loopback: `IAudioClient.GetService(IAudioCaptureClient)` antes de `Initialize` devolvía `0x88890001` y el tag `WAVE_FORMAT_EXTENSIBLE` se leía con signo (`0xFFFE` → `-2`) | Corregido en la infraestructura de prueba (`WasapiLoopbackCapture`): inicializar antes de pedir el servicio y resolver el subtipo sin signo. No afectó a código de producción |

## 10. FASE I — Automatización y clasificación

| Clase | Pruebas | Dónde |
|---|---|---|
| **A** Cualquier máquina | `Lector.Integration.Core` (21) | CI `net10` + `scripts/verificar.ps1` |
| **B** Agentes Windows | `Lector.Integration.Windows` clase B (22) | CI `net10` (`--filter Clase=B`) + `verificar.ps1` |
| **C** Emuladores Android | Ninguna todavía | Pendiente de proyecto de instrumentación Android |
| **D** Dispositivos físicos / endpoint de audio | Clase D (8): endpoint de audio, MediaPlayer, reproducción directa y captura loopback (D-20, D-21) | Ejecutadas en este equipo; excluidas de CI |
| **E** Intervención manual | Calidad perceptual, ciclo de vida de la app, desconexión de audio | Documentadas, no automatizadas |

CI: `.github/workflows/ci.yml` añade restauración bloqueada, compilación y ejecución de
las tres suites de integración con `--blame-hang`. `scripts/verificar.ps1` también las
ejecuta. Las pruebas de la clase D se auto-omiten si no hay endpoint de audio.

## 11. FASE J — Tabla final de resultados

| Plataforma | Tipo | Proveedor real | Dispositivo/emulador | Escenarios | Resultado | Evidencias | Problemas |
|---|---|---|---|---|---|---|---|
| Windows | TTS real | SAPI 5 | Máquina con audio (sin emulador) | B-01…B-09 | ✅ 9/9 | `tests/artifacts/integracion/…/evidence.jsonl` + WAV | Ninguno |
| Windows | Pipeline completo | SAPI 5 | Máquina con audio | B-10…B-16 | ✅ 7/7 | Evidencia JSONL | Ninguno |
| Windows | Adaptador app | WinRT→SAPI | Máquina con audio | B-20…B-24 | ✅ 5/5 | Evidencia JSONL | Carrera corregida (§9) |
| Windows | Salida de audio | SAPI WAV + `MediaPlayer` | Máquina con audio | D-01…D-04 | ✅ 4/4 | Evidencia JSONL | D-03 intermitente acotado |
| Windows | Reproducción directa | SAPI 5 | Máquina con audio | D-10, D-11 | ✅ 2/2 | Evidencia JSONL | Ninguno |
| Windows | Estabilidad | SAPI 5 | Máquina con audio | B-30 | ✅ 1/1 | Evidencia JSONL (memoria, tiempos) | Primera versión bloqueó el host (§7) |
| Windows | Validación objetiva (loopback + tono de calibración) | `MediaPlayer` real + WASAPI loopback (el tono no es TTS) | Máquina con endpoint de audio virtual | D-20 | ✅ 1/1 | `tests/artifacts/integracion/20261217-203046-9052d5/` (JSONL + `audio/D-20-loopback-tono-1000Hz.wav`) | Discontinuidades/pérdidas del endpoint virtual registradas (19 paquetes, 190 ms) |
| Windows | Validación objetiva (loopback del flujo completo) | SAPI 5 + `SpeechPlaybackEngine` + `MediaPlayer` + WASAPI loopback | Máquina con endpoint de audio virtual | D-21 | ✅ 1/1 | Misma ejecución (JSONL + `audio/D-21-loopback-pipeline-sapi.wav`) | Discontinuidades/pérdidas del endpoint virtual registradas (74 paquetes, 680 ms); duración muy variable entre ejecuciones |
| Windows | Integración núcleo | Tono sintético (no TTS) | Cualquiera | A-01…A-17 | ✅ 21/21 | Evidencia JSONL + WAV | 7 expectativas obsoletas corregidas |
| Android | TTS, audio, ciclo de vida | n/d | **Ninguno** | Ninguno | ⚠️ **No ejecutado** | — | Sin dispositivo ni emulador |

## 12. Archivos creados y modificados

**Creados**
- `tests/Lector.Integration.Windows/Lector.Integration.Windows.csproj`
- `tests/Lector.Integration.Windows/AssemblyInfo.cs`
- `tests/Lector.Integration.Windows/WindowsEnvironment.cs`
- `tests/Lector.Integration.Windows/SapiSpeechEngineIntegrationTests.cs`
- `tests/Lector.Integration.Windows/SapiPipelineIntegrationTests.cs`
- `tests/Lector.Integration.Windows/WindowsSpeechSynthesizerIntegrationTests.cs`
- `tests/Lector.Integration.Windows/WindowsAudioOutputIntegrationTests.cs`
- `tests/Lector.Integration.Windows/DirectPlaybackAudioIntegrationTests.cs`
- `tests/Lector.Integration.Windows/StabilityIntegrationTests.cs`
- `tests/Lector.Integration.Windows/WasapiLoopbackCapture.cs` (captura loopback WASAPI, clase D/E)
- `tests/Lector.Integration.Windows/LoopbackAudioIntegrationTests.cs` (D-20 y D-21)
- `tests/Lector.Integration.Windows/packages.lock.json` (restauración)
- `tests/Lector.Integration.Core/packages.lock.json` (restauración)
- `docs/informes/integracion-audio-2026-12-17.md` (este informe)

**Modificados**
- `LectorInteligente.sln` — los tres proyectos de integración añadidos.
- `src/Lector.App/Speech/WindowsSpeechSynthesizer.cs` — carrera de cancelación corregida.
- `tests/Lector.Integration.Support/Evidence.cs` — `ScenarioScope.Skip` y resultado «Skipped».
- `tests/Lector.Integration.Core/NavigationIntegrationTests.cs` y `PipelineIntegrationTests.cs` — compilación y expectativas obsoletas.
- `scripts/verificar.ps1`, `.github/workflows/ci.yml`, `.gitignore`.
- `docs/informes/integracion-audio-2026-12-17.md` y `docs/estado-de-etapas.md` — actualización de la verificación y de la FASE H.

La actualización de loopback **no modificó código de producción** (`src/`): solo añadió
infraestructura y pruebas en `tests/Lector.Integration.Windows` y actualizó la
documentación.

## 13. Reproducción

```powershell
$env:PATH = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"
dotnet test tests/Lector.Integration.Core/Lector.Integration.Core.csproj
# Suite completa de Windows (clases B y D; requiere endpoint de audio para D):
dotnet test tests/Lector.Integration.Windows/Lector.Integration.Windows.csproj
# Solo lo reproducible en CI (sin hardware de audio):
dotnet test tests/Lector.Integration.Windows/Lector.Integration.Windows.csproj --filter "Clase=B"
# Solo la validación objetiva con captura loopback (clase D; se omite sin endpoint):
dotnet test tests/Lector.Integration.Windows/Lector.Integration.Windows.csproj --filter "FullyQualifiedName~LoopbackAudioIntegrationTests"
```

Última ejecución verificada (2026-12-18 UTC, árbol de trabajo actual):
`Lector.Integration.Core` 21/21 (12 s) y `Lector.Integration.Windows` 30/30
(3 min 51 s, 0 omitidas, 0 fallos).

## 14. Limitaciones pendientes

1. **Android real:** sin dispositivo/emulador; no hay proyecto de instrumentación Android. Es el hueco principal respecto a los criterios de aceptación.
2. **Captura de audio (loopback):** implementada y ejecutada en Windows (D-20/D-21) sobre un endpoint de audio virtual. El entorno no renderiza en tiempo real estricto y marca paquetes discontinuos y pérdidas de fotogramas; por eso se valida existencia de señal, contenido (frecuencia del tono) y duración activa mínima, y se registran las discontinuidades/pérdidas, sin exigir duración exacta ni ausencia de huecos. No se evalúa calidad perceptual (requiere escucha humana) y estas pruebas son clase D (no se ejecutan en CI).
3. **Ciclo de vida de la app MAUI:** no ejecutable en este equipo (Windows App Runtime ausente) ni en Android sin dispositivo.
4. **Riesgo del patrón combinado de estabilidad:** la interacción de pausa + salto + cancelación + reinicio en una sola sesión bloqueó el host una vez; las rutas individuales están verdes, pero el patrón requiere investigación con volcado de pila.
5. **Latencia de arranque del dispositivo:** D-03 necesitó hasta 60 s de margen en la primera ejecución; no es una medición de rendimiento. D-21 mostró una duración muy variable entre ejecuciones (29,8 s y 98 s) por la misma latencia del endpoint virtual.
6. **Árbol de trabajo compartido:** la verificación del 2026-12-18 UTC se compiló y ejecutó sobre el árbol de trabajo actual, que además de los archivos nuevos de loopback contiene cambios locales de otros frentes en `src/Lector.Core` y `src/Lector.Infrastructure`; los resultados corresponden a ese árbol, no solo a `HEAD` (`bb4a7fd`).
