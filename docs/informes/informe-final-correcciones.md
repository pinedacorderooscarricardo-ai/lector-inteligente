# Informe final de correcciones — Lector Inteligente

**Fecha:** 2026-11-21
**Alcance:** auditoría y corrección sobre el código existente, sin reconstrucción ni cambio
de arquitectura.

---

## A. Estado inicial

El proyecto tenía una arquitectura modular correcta y 119 pruebas del núcleo en verde, pero
la documentación afirmaba más de lo que el código sostenía. Los defectos reales encontrados
fueron:

1. `VoiceManager.RegisterEngine()` nunca se llamaba desde la aplicación: la lista de voces
   salía vacía y no se podía seleccionar ninguna voz (crítico).
2. `MauiSpeechEngine.RequiresInternet` era `false` constante, sin consultar al adaptador nativo.
3. La verificación de voz offline no restauraba la voz previa del motor.
4. Android podía aplicar voces que requieren conexión.
5. `WindowsAudioOutput` fugaba un `MemoryStream` por fragmento de audio.
6. `AndroidAudioOutput` creaba y destruía un `MediaPlayer` por fragmento (silencios entre
   fragmentos) y acumulaba listeners Java.
7. `AndroidSpeechSynthesizer` compartía un `Dictionary` no seguro entre hilos y no podía
   reintentar una inicialización fallida.
8. La interfaz usaba selectores en lugar de los interruptores exigidos, y no persistía esas
   preferencias.
9. No existía un modo que conservara los símbolos sin interpretarlos.

## B. Correcciones realizadas

- **Voces:** registro del motor en el contenedor de DI, deduplicación, errores aislados por
  motor, `CurrentVoiceId` en el contrato, restauración garantizada tras el probe, filtro de
  voces de red en Android y persistencia de la voz seleccionada.
- **Audio:** reproductor Android persistente, liberación del búfer copiado en Windows,
  volumen conectado al sintetizador, listeners reutilizados, diccionario concurrente y
  reintento de inicialización. El núcleo conserva la cola con pregeneración, sin esperas
  artificiales entre fragmentos.
- **Interfaz:** interruptores "Modo código" y "Procesar símbolos", con persistencia en SQLite
  junto a velocidad y voz. Se mantienen los modos Natural/Explicación, emojis y números.
- **Símbolos:** nuevo `SymbolMode.Verbatim` para conservar el símbolo tal cual cuando el
  interruptor está desactivado.
- **Documentación:** cinco informes nuevos en `docs/informes/`, ADR-0003 actualizado y
  registros de estado/cambios actualizados.

El detalle técnico, causa raíz, archivos y pruebas de cada corrección está en
`auditoria-voces.md`, `auditoria-audio-continuo.md`, `auditoria-offline.md` y
`pruebas-integracion.md`.

## C. Archivos modificados

**Código fuente**
- `src/Lector.Core/Abstractions/SpeechInterfaces.cs`
- `src/Lector.Core/Abstractions/AudioInterfaces.cs`
- `src/Lector.Core/SymbolProcessing/SymbolProcessor.cs`
- `src/Lector.Shared/Enums/Enumerations.cs`
- `src/Lector.Infrastructure/Voice/VoiceManager.cs`
- `src/Lector.App/MauiProgram.cs`
- `src/Lector.App/Speech/MauiSpeechEngine.cs`
- `src/Lector.App/Speech/AndroidSpeechSynthesizer.cs`
- `src/Lector.App/Speech/WindowsSpeechSynthesizer.cs`
- `src/Lector.App/Speech/AndroidAudioOutput.cs`
- `src/Lector.App/Speech/WindowsAudioOutput.cs`
- `src/Lector.App/ViewModels/MainViewModel.cs`
- `src/Lector.App/Views/MainPage.xaml`

**Pruebas**
- `tests/Lector.Core.Tests/SegmenterAndPlaybackTests.cs`
- `tests/Lector.Core.Tests/SymbolProcessorTests.cs`
- `tests/Lector.Infrastructure.Tests/InfrastructureTests.cs`

**Documentación**
- `README.md` (limitaciones)
- `docs/cambios-aplicados.md`
- `docs/estado-de-etapas.md`
- `docs/arquitectura/ADR-0003-sistema-de-audio.md`
- `docs/informes/auditoria-voces.md`
- `docs/informes/auditoria-audio-continuo.md`
- `docs/informes/auditoria-offline.md`
- `docs/informes/pruebas-integracion.md`
- `docs/informes/informe-final-correcciones.md`

## D. Pruebas

| Suite | Línea base | Final | Resultado |
|---|---|---|---|
| `Lector.Core.Tests` (net10.0) | 119 | 122 | ✅ 122 superados, 0 fallidos, 0 omitidos |
| `Lector.Infrastructure.Tests` (net10.0) | 13 | 16 | ✅ 16 superados, 0 fallidos, 0 omitidos |
| **Total** | 132 | 138 | ✅ **138 ejecutadas, 138 superadas, 0 fallidas** |

Se añadieron 6 pruebas nuevas (3 de voces, 2 de continuidad/orden, 1 de símbolos). Una prueba
de pausa preexistente era sensible a tiempos (el fragmento de 60 ms terminaba antes de medir);
se estabilizó ampliando su retardo a 500 ms sin cambiar lo que verifica.

## E. Compilación

- `net10.0` (núcleo, infraestructura y pruebas): compila sin errores con SDK 10.0.404.
- Windows (`net10.0-windows10.0.19041.0`): **compilación intentada, bloqueada por el entorno**.
  El SDK inició la restauración, pero no pudo descargar
  `Microsoft.Windows.SDK.NET.Ref.10.0.19041.57` desde NuGet (`ResponseEnded`). Además emitió
  MA002 (faltaba `Microsoft.Maui.Controls`); se corrigió añadiendo la referencia 10.0.110.
  No se declara validado hasta repetir la compilación con red estable.
- Android (`net10.0-android`): **no compilable aquí**. `dotnet workload list` no muestra carga
  `android` instalada y no hay JDK. Los adaptadores nativos se han revisado estáticamente.

## F. Rendimiento

No se dispone de dispositivo ni de herramientas de medición de audio en este entorno.
No se presentan cifras de latencia, silencios entre fragmentos ni memoria: cualquier valor
sería estimado, no medido. Lo que sí se ha verificado es estructural: el siguiente fragmento
se sintetiza mientras suena el actual (`Playback_SynthesizesNextFragmentWhileCurrentIsPlaying`),
no hay esperas artificiales en el núcleo y todos los streams se liberan.

## G. Funcionamiento offline

No hay llamadas de red en tiempo de ejecución, no se solicita `INTERNET` en Android y el
manifiesto de Windows no declara capacidades de red. Las voces de red se excluyen y una voz
solo se considera local tras síntesis real. La prueba de aislamiento con la red desconectada
requiere dispositivo y queda pendiente; ver `auditoria-offline.md`.

## H. Problemas pendientes

1. Compilación y prueba en dispositivo de Android y Windows (sin workloads/JDK/dispositivo).
2. Medición real de silencios entre fragmentos y consumo de memoria.
3. Transición nativa sin hueco mediante `SetNextMediaPlayer` / `MediaPlaybackList`: evaluada,
   no implementada por no poder validarla aquí (documentada en ADR-0003).
4. `InvalidateVerification()` no se invoca desde la interfaz al cambiar las voces del sistema.
5. Deuda menor preexistente: generación de documentación XML y eventos de progreso no conectados.

## I. Estado final

| Requisito | Estado |
|---|---|
| Sistema de voces integrado (motor registrado) | Completado |
| Voces locales identificadas y verificadas | Completado (núcleo); pendiente de prueba en dispositivo |
| No seleccionar voz remota en modo offline | Completado |
| Transiciones de audio fluidas | Parcialmente completado: pregeneración y reproductor persistente; sin medición real |
| Sin pérdidas ni duplicaciones de fragmentos | Completado (pruebas de núcleo) |
| Pausa, reanudación y detención | Completado (pruebas de núcleo) |
| Interruptor de modo código | Completado |
| Interruptor de procesamiento de símbolos | Completado |
| Preferencias persistentes | Completado (SQLite; UI no ejecutable aquí) |
| Funciones principales sin Internet | Completado por diseño y pruebas de voz; prueba de red real pendiente |
| Pruebas automatizadas | Completado en net10.0 |
| Limitaciones multiplataforma documentadas | Completado |
