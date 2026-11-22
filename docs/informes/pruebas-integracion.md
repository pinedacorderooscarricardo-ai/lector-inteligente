# Pruebas de integración y validación

**Fecha:** 2026-11-21
**Entorno:** Windows, SDK .NET 10.0.404 (`%LOCALAPPDATA%\Microsoft\dotnet`), TFM `net10.0`.

## 1. Comandos ejecutados

```powershell
$env:PATH = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"
dotnet --version
dotnet workload list
dotnet build src/Lector.Core/Lector.Core.csproj
dotnet build src/Lector.Infrastructure/Lector.Infrastructure.csproj
dotnet test tests/Lector.Core.Tests/Lector.Core.Tests.csproj
dotnet test tests/Lector.Infrastructure.Tests/Lector.Infrastructure.Tests.csproj
dotnet build src/Lector.App/Lector.App.csproj -f net10.0-windows10.0.19041.0
dotnet build src/Lector.App/Lector.App.csproj -f net10.0-android
```

## 2. Línea base (antes de los cambios)

| Comando | Resultado |
|---|---|
| `dotnet --version` | 10.0.404 |
| `dotnet test tests/Lector.Core.Tests` | 119/119 superados |
| `dotnet test tests/Lector.Infrastructure.Tests` | 13/13 documentados en `estado-de-etapas.md` |

## 3. Resultado tras las correcciones

| Comando | Resultado final |
|---|---|
| `dotnet build src/Lector.Core/Lector.Core.csproj` | ✅ 0 errores, 0 advertencias |
| `dotnet build src/Lector.Infrastructure/Lector.Infrastructure.csproj` | ✅ 0 errores, 0 advertencias |
| `dotnet test tests/Lector.Core.Tests` (net10.0) | ✅ **122/122 superados**, 0 fallidos, 0 omitidos |
| `dotnet test tests/Lector.Infrastructure.Tests` (net10.0) | ✅ **16/16 superados**, 0 fallidos, 0 omitidos |
| `dotnet build src/Lector.App -f net10.0-windows10.0.19041.0` | ❌ Error de entorno: no se pudo descargar `Microsoft.Windows.SDK.NET.Ref.10.0.19041.57` (`ResponseEnded`); advertencia MA002 corregida añadiendo `Microsoft.Maui.Controls` 10.0.110 |
| `dotnet build src/Lector.App -f net10.0-android` | ⚠️ No verificable de forma aislada: sin carga `android` instalada ni JDK |

Total: **138 pruebas ejecutadas, 138 superadas, 0 fallidas** (122 núcleo + 16 infraestructura).

## 4. Pruebas automatizadas añadidas en esta intervención

| Prueba | Propósito |
|---|---|
| `VoiceManager_ProbeRestoresPreviousVoice` | La enumeración no cambia la voz del usuario. |
| `VoiceManager_DirectOfflineCheckRestoresPreviousVoice` | La llamada directa a la verificación también restaura. |
| `VoiceManager_DeduplicatesAndSurvivesEngineFailure` | Sin duplicados; un motor roto no aborta la enumeración. |
| `Playback_PreservesFragmentOrderWithoutLossOrDuplication` | Orden exacto, sin pérdidas ni repeticiones. |
| `Playback_SynthesizesNextFragmentWhileCurrentIsPlaying` | El siguiente fragmento se genera mientras suena el actual. |
| `Verbatim_KeepsSymbolsWithoutInterpretation` | Interruptor de símbolos desactivado conserva el símbolo. |

## 5. Matriz funcional

| Prueba funcional | Estado | Evidencia |
|---|---|---|
| Lectura de texto | Verificada en núcleo | `TextProcessorTests`, `ReadingCoordinator` |
| Lectura de código | Verificada en núcleo | `CodeReadingEngineTests`, `RequirementsCoverageTests` |
| Modo código desactivado → texto normal | Implementado (UI no ejecutable aquí) | `MainViewModel.CodeModeEnabled` → `ReadingInputKind.PlainText` |
| Símbolos activados → interpretación | Verificada en núcleo | `SymbolProcessorTests`, `RequirementsCoverageTests` |
| Símbolos desactivados → sin interpretar | Verificada en núcleo | `Verbatim_KeepsSymbolsWithoutInterpretation` |
| Selección de voz | Verificada en infraestructura | `VoiceManager_*` |
| Voz offline → síntesis local | Verificada en infraestructura | `VoiceManager_MarksOfflineOnlyAfterSuccessfulSynthesis` |
| Sin Internet | Revisión estática + pruebas de voz | `auditoria-offline.md` |
| Pausa / reanudación | Verificada en núcleo | `Playback_ReportsPositionAndPauseResumeOnAudioOutput`, `DirectPlayback_PauseDoesNotRestartCurrentFragment` |
| Detención | Verificada en núcleo | `Playback_StopCancelsPromptly`, `Playback_StopIsAsynchronousAndPrompt` |
| Documento extenso | Verificado en núcleo | Pruebas de segmentación y liberación de streams |
| Reinicio conserva preferencias | Implementado (SQLite; UI no ejecutable aquí) | `LocalStore` + `MainViewModel` (CodeModeEnabled, SymbolsEnabled, ReadingRate, DefaultVoiceId) |

## 6. Ampliación PROMPT 02 (sistema de voces)

Se añadieron pruebas automatizadas con motores simulados para las doce categorías exigidas:
registro de motores, prevención de duplicados, enumeración, selección, persistencia entre
instancias de `VoiceManager`, voz no disponible, voz incompatible con offline, cancelación
del llamador, timeout, errores de inicialización, fallo de síntesis y cambio de voz. Además:

| Prueba | Propósito |
|---|---|
| `RegisterEngine_ReplacingInstanceInvalidatesVerificationCache` | Una instancia nueva no hereda la verificación de otra con el mismo `Id`. |
| `EnsureHasEngines_WithoutEngines_ReportsAndThrows` | Ausencia de motores nunca es silenciosa. |
| `Probe_RestoresFullEngineState` | La prueba restaura voz, velocidad, tono y volumen. |
| `Probe_InvalidAudio_IsNotMarkedOffline` | Un stream de ceros no se acepta como audio válido. |
| `Probe_Timeout_ReportsErrorAndIsNotCached` | El timeout se informa y no se cachea como fallo definitivo. |
| `AudioProbeTests` (núcleo) | WAV válido, WAV corrupto, stream vacío y relleno de ceros. |

**Resultado de la ejecución final (PROMPT 02):**

| Comando | Resultado |
|---|---|
| `dotnet build src/Lector.Core/Lector.Core.csproj` | ✅ 0 errores, 0 advertencias |
| `dotnet build src/Lector.Infrastructure/Lector.Infrastructure.csproj` | ✅ 0 errores, 0 advertencias |
| `dotnet test tests/Lector.Core.Tests` | ✅ **131/131** superados (antes 122) |
| `dotnet test tests/Lector.Infrastructure.Tests` | ✅ **37/37** superados (antes 16) |
| Total | ✅ **168/168**, 0 fallidas, 0 omitidas |

Las pruebas de integración con Android y Windows **no se ejecutan aquí**: requieren
workloads `maui`/`android`, JDK 17, paquetes WinRT y dispositivo. Su documentación es este
mismo archivo; cuando se disponga del entorno deberán ejecutarse, como mínimo:

- **Android:** instalar/desinstalar una voz del sistema y pulsar "Actualizar voces";
  verificar que la voz desaparece; iniciar una lectura larga y cancelarla a mitad,
  comprobando que no se mezclan fragmentos ni quedan `lector-tts-*.wav` en la caché;
  desconectar la red y confirmar que solo se enumeran voces verificadas.
- **Windows:** seleccionar una voz, cambiarla durante la reproducción, detener con
  "Detener" y comprobar que la síntesis se cancela; verificar la persistencia tras reiniciar.

## 7. Limitaciones

- Sin workloads MAUI/Android ni JDK no se pueden compilar los destinos de aplicación. El error
  exacto se registra en `informe-final-correcciones.md` (sección E).
- Sin dispositivo no se pueden ejecutar pruebas de audio reales ni de aislamiento de red.
- Las mediciones de latencia, silencios entre fragmentos y memoria quedan pendientes; no se
  declaran valores estimados como mediciones.
