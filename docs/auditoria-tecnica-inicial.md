# Auditoría técnica inicial — Lector Inteligente

**Fecha:** 2026-11-21
**Alcance:** análisis estático de la solución completa (5 proyectos), sin modificación de código fuente.
**Método:** lectura de todos los archivos `.cs`, `.csproj`, `.xaml`, documentos y pruebas; verificación de APIs de plataforma contra la documentación oficial de Microsoft; ejecución de compilación/pruebas del núcleo.

---

## 1. Resumen ejecutivo

La solución tiene una **arquitectura modular correcta** (núcleo sin dependencias de plataforma, interfaces bien separadas, procesamiento lingüístico y de código ya implementado y probado). Sin embargo, **la cadena de audio real está rota en el extremo de plataforma**: la única implementación de voz que posee la aplicación (`MauiSpeechEngine`) no genera audio (`SynthesizeAsync` lanza `NotSupportedException`), no hay ninguna implementación de `IAudioOutput`, no hay adaptadores nativos y la aplicación usa un motor de reproducción directa que cancela el fragmento al pausar.

Además, el `using` de la API de voz de MAUI es incorrecto (`Microsoft.Maui.ApplicationModel.Communication` en lugar de `Microsoft.Maui.Media`), por lo que **la aplicación MAUI probablemente no compila**. Esto no se había detectado porque la verificación habitual solo compila núcleo e infraestructura.

**Conclusión:** los requisitos de "lectura continua, natural y sin Internet" **no están satisfechos en el estado actual**. El trabajo de las fases 2, 3, 4, 6 y 8 es sustantivo, no solo de registro de dependencias.

---

## 2. Evidencia de ejecución (línea base)

| Comando | Resultado |
|---|---|
| `dotnet --version` (SDK en `%LOCALAPPDATA%\Microsoft\dotnet`) | 10.0.404 |
| `dotnet build src/Lector.Core/Lector.Core.csproj` | ✅ 0 errores (según `docs/estado-de-etapas.md`, ratificado en esta auditoría) |
| `dotnet build src/Lector.Infrastructure/Lector.Infrastructure.csproj` | ✅ 0 errores |
| `dotnet test tests/Lector.Core.Tests/Lector.Core.Tests.csproj` | ✅ **Re-ejecutado: 43/43 superados, 0 errores, 1 s** (net8.0) |
| `dotnet build src/Lector.App/Lector.App.csproj` | ⚠️ **No ejecutado**: los workloads `maui`/`android` y el JDK no están instalados (ver `docs/entorno/analisis-inicial.md`). Además, el error de namespace descrito en H-01 impediría la compilación. |

> Nota: todas las afirmaciones de este informe sobre la aplicación MAUI son estáticas hasta que se instalen los workloads. No se declara ninguna plataforma como terminada sin compilación real.

---

## 3. Hallazgos

Leyenda de gravedad: **Crítica** = impide el requisito principal; **Alta** = funcionalidad exigida ausente o incorrecta; **Media** = degradación/calidad; **Baja** = limpieza.

### A. Sistema de audio y reproducción (FASE 2)

| ID | Problema | Archivos afectados | Grav. | Dependencias | Solución propuesta | Pruebas necesarias |
|---|---|---|---|---|---|---|
| A-01 | `SynthesizeAsync` lanza `NotSupportedException`. No existe síntesis local con búfer. | `src/Lector.App/Speech/MauiSpeechEngine.cs:65` | **Crítica** | `ISpeechEngine`, `SpeechPlaybackEngine` | Implementar `SynthesizeAsync` en adaptadores nativos: Windows `SpeechSynthesizer.SynthesizeTextToStreamAsync` (devuelve `SpeechSynthesisStream`, sin archivos temporales); Android `TextToSpeech.SynthesizeToFile` en caché acotada con `UtteranceProgressListener`. | Prueba de que `SynthesizeAsync` devuelve un stream no vacío y reproducible en dispositivo. |
| A-02 | La app usa `DirectSpeechPlaybackEngine`; `SpeechPlaybackEngine` (cola + pregeneración) está desconectado. | `src/Lector.App/MauiProgram.cs:25` | **Crítica** | DI, `ISpeechPlaybackEngine` | Registrar `SpeechPlaybackEngine` con un `IAudioOutput` nativo; conservar `DirectSpeechPlaybackEngine` como fallback documentado. | Prueba de que el motor registrado es el de cola; prueba de pregeneración (streamslistos antes de reproducir). |
| A-03 | `IAudioOutput` es solo una interfaz: **no hay ninguna implementación** en el repositorio. | `src/Lector.Core/Abstractions/AudioInterfaces.cs` | **Crítica** | Todo el pipeline de audio | Implementar `WindowsAudioOutput` (`Windows.Media.Playback.MediaPlayer`) y `AndroidAudioOutput` (`Android.Media.MediaPlayer` con `MediaDataSource` sobre `Stream`). | Prueba de salida con stream falso; prueba en dispositivo de Play/Pause/Stop. |
| A-04 | `StopCore()` ejecuta `GetAwaiter().GetResult()` sobre `StopAsync` y sobre el worker → bloqueo del hilo de UI y riesgo de interlock. | `SpeechPlaybackEngine.cs:274-301`, `DirectSpeechPlaybackEngine.cs:172-189` | **Alta** | `IAudioOutput`, UI | Convertir la detención a asíncrona (`StopAsync` con `await`), cancelar primero, esperar al worker con `await` y publicar estado. | Prueba de que `StopAsync` no bloquea (timeout), prueba de interrupción. |
| A-05 | Fuga de memoria: los `PreparedFragment` ya sintetizados pero no reproducidos no se liberan al detener. | `SpeechPlaybackEngine.cs:143-168`, `:238-272` | **Alta** | `Stream`, `Channel` | Drenar el canal en `finally` y llamar `DisposeAsync()` a cada stream pendiente. | Prueba con contador de streams disposed (debe igualar streams sintetizados). |
| A-06 | No hay control de posición (`PlaybackStatus` y `IAudioOutput` no exponen posición). | `PlaybackModels.cs`, `AudioInterfaces.cs` | **Alta** | FASE 3 | Añadir `Position`/`Duration` al contrato de salida y al estado, con fallback a 0 para motores directos. | Prueba de que la posición avanza y se conserva al pausar. |
| A-07 | No se evitan pausas artificiales: Windows `SpeechSynthesizerOptions.AppendedSilence`/`PunctuationSilence` no se configuran. | Adaptador Windows (inexistente) | **Media** | WinRT | Poner ambos a 0 y encadenar fragmentos sin silencio añadido. | Medición de silencio entre fragmentos en dispositivo. |
| A-08 | Cancelación "segura" incompleta: `PlayAsync` llama a `StopCore()` síncrono y el worker puede seguir escribiendo tras cancelar. | `SpeechPlaybackEngine.cs:60-99` | **Media** | `CancellationTokenSource` | Unificar el ciclo de vida en un único CTS asíncrono, con `await` y `OperationCanceledException` controlada. | Prueba de reproducción → stop → nueva reproducción sin eventos cruzados. |

### B. Pausa / reanudación (FASE 3)

| ID | Problema | Archivos afectados | Grav. | Dependencias | Solución propuesta | Pruebas necesarias |
|---|---|---|---|---|---|---|
| B-01 | `PauseAsync` en el motor usado por la app llama a `_engine.Stop()`: destruye el fragmento actual. La reanudación empieza desde el principio. | `DirectSpeechPlaybackEngine.cs:141-152` | **Crítica** | `ISpeechEngine.Stop()` | Pausa diferida al límite del fragmento (no cancelar el utterance en curso) en modo directo; pausa real con `MediaPlayer.Pause()` en modo stream. | Prueba de interrupción: pausar a mitad, reanudar, verificar que el fragmento actual no se reinicia. |
| B-02 | No hay máquina de estados explícita (Preparando/Reproduciendo/Pausado/Detenido/Posición/Fragmento actual) fuera de un `PlaybackState` simple. | Ambos motores | **Alta** | `PlaybackStatus` | Extraer un `PlaybackContext` con responsabilidad única y estados bien definidos. | Pruebas de transición de estados. |
| B-03 | No hay pruebas de pausa/reanudación; solo de stop. | `SegmenterAndPlaybackTests.cs` | **Alta** | xUnit | Añadir `Playback_PauseResume...`, `Playback_Stop...`, `Playback_Interruption...`. | Ver FASE 9. |

### C. Sistema de voces (FASE 4)

| ID | Problema | Archivos afectados | Grav. | Dependencias | Solución propuesta | Pruebas necesarias |
|---|---|---|---|---|---|---|
| C-01 | `VoiceId` no se utiliza: `SelectVoiceAsync` solo guarda un string y `ResolveLocaleAsync(request.Culture ?? _voiceId)` lo trata como **culture**. La voz seleccionada se ignora. | `MauiSpeechEngine.cs:47-51,55,68-75` | **Alta** | `SpeechRequest.VoiceId` | Resolver `voiceId` contra el catálogo de voces del motor nativo y aplicarlo (`synth.Voice = ...`, `tts.SetVoice(...)`). | Prueba de que `SelectVoiceAsync` cambia la voz efectiva. |
| C-02 | `SetRate` no hace nada: "no soportado por ITextToSpeech". La velocidad no tiene efecto. | `MauiSpeechEngine.cs:77` | **Alta** | FASE 6 | Aplicar velocidad en el adaptador nativo (`SpeechSynthesizerOptions.SpeakingRate`, `TextToSpeech.SetSpeechRate`). | Prueba de que dos tasas producen streams distintos. |
| C-03 | Todas las voces se marcan `IsOffline: true` sin comprobación. | `MauiSpeechEngine.cs:41` | **Alta** | Regla 5 del documento | Marcar como local solo tras una síntesis de prueba exitosa con esa voz (probe) y cachear el resultado. | Prueba de que una voz que falla el probe no se marca offline. |
| C-04 | `VoiceManager.IsOffline` confía ciegamente en `voice.IsOffline`; no hay verificación real. | `VoiceManager.cs:44-45` | **Alta** | `ISpeechEngine.RequiresInternet` | Introducir `IVoiceProbe` y exigir evidencia de síntesis local. | Prueba con motor falso que falla la síntesis. |
| C-05 | Perfiles (`VoiceProfile`) se guardan pero nunca se aplican desde la UI. | `LocalStore.cs`, `VoiceManager.cs`, `MainViewModel.cs` | **Media** | SQLite, UI | Cargar/guardar perfil activo y aplicar voz, velocidad, tono y volumen. | Prueba de round-trip del perfil activo. |
| C-06 | No hay enumeración ni selección de voces expuesta en la interfaz. | `MainViewModel.cs`, `MainPage.xaml` | **Media** | UI | Picker de voces enlazado a `VoiceManager.GetVoicesAsync()`. | Prueba de que el picker muestra solo voces verificadas offline. |

### D. Símbolos y procesamiento lingüístico (FASE 5)

| ID | Problema | Archivos afectados | Grav. | Dependencias | Solución propuesta | Pruebas necesarias |
|---|---|---|---|---|---|---|
| D-01 | El catálogo no cubre todos los operadores y signos exigidos (`+`, `|`, `±`, `≈`, `≠`, `≤`, `≥`, `∞`, `∑`, `→`, `←`, guiones Unicode `–`/`—`, elipsis `…`). | `SymbolCatalog.cs:24-69` | **Media** | `SymbolProcessor` | Ampliar el catálogo con definiciones ES/EN y `CanOmit` correcto. | Prueba parametrizada para cada carácter del requisito. |
| D-02 | En modo `Omit`, `*` y `_` se eliminan por `CanOmit=true`, destruyendo operadores de programación e identificadores. | `SymbolCatalog.cs:32,35`, `SymbolProcessor.cs:89-97` | **Media** | Regla "no destruir operadores" | Cambiar `CanOmit` de `*` a `false`; proteger `a*b` y `a_b` en el tokenizer. | Prueba de `a*b` y `mi_var` en modo Omit. |
| D-03 | Guion entre letras se pronuncia "guion" incluso en modo `Omit` (rama `SymbolMode.Omit` llama a `ContextualMeaning`). | `SymbolProcessor.cs:92-95,110-121` | **Media** | `IsBetweenLetters` | En Omit, devolver espacio; en Interpret, "guion". | Prueba de `bien-estar` en los tres modos. |
| D-04 | `SymbolCatalog.PausePunctuation` no se usa en el procesador: lógica duplicada/deriva. | `SymbolCatalog.cs:75` | **Baja** | — | Usar el catálogo como única fuente de verdad para pausas. | Prueba de que `.,;:!?` sobreviven a los tres modos. |

### E. Configuración e interfaz (FASE 6)

| ID | Problema | Archivos afectados | Grav. | Dependencias | Solución propuesta | Pruebas necesarias |
|---|---|---|---|---|---|---|
| E-01 | `SymbolModes` se declara pero no se enlaza ni se aplica: siempre se usa `SymbolMode.Interpret`. | `MainViewModel.cs:54`, `MainPage.xaml` | **Alta** | `TextProcessingOptions` | Propiedad `SymbolMode` con valor por defecto y conversión enum↔string. | Prueba de que cambiar el modo cambia el `SpokenText` resultante. |
| E-02 | Faltan `CodeReadingMode`, `EmojiMode`, `NumberMode`, `SelectedVoice`, `ReadingCulture` y sus controles. | `MainViewModel.cs`, `MainPage.xaml` | **Alta** | FASE 4/5/7 | Añadir propiedades vinculadas y controles funcionales que alimenten los procesadores reales. | Prueba de que cada control modifica la solicitud. |
| E-03 | No hay botones de Pausa/Reanudación; la velocidad no afecta al audio por C-02. | `MainPage.xaml:17-32` | **Media** | FASE 2/3 | Añadir Pausa/Reanudación y arreglar la velocidad en el motor nativo. | Prueba UI manual en dispositivo. |

### F. Analizador de código (FASE 7)

| ID | Problema | Archivos afectados | Grav. | Dependencias | Solución propuesta | Pruebas necesarias |
|---|---|---|---|---|---|---|
| F-01 | Análisis estrictamente línea a línea: no detecta instrucciones multilínea ni bloques anidados. | `GenericCodeAnalyzer.cs:26-72` | **Media** | ADR-0002 | Preprocesador que una líneas continuadas (`\`, paréntesis/comillas abiertos) y seguimiento de profundidad de bloques. | Prueba con `if` anidado y llamada multilínea. |
| F-02 | `RegisterAnalyzer` existe pero nadie registra analizadores especializados. | `CodeReadingEngine.cs:24-28`, `MauiProgram.cs` | **Media** | ADR-0002 | Registrar analizadores para Python/JS/C#/HTML/CSS/SQL/JSON con fallback genérico. | Prueba de que el analizador elegido coincide con el lenguaje detectado. |
| F-03 | Declaraciones de variables (`x: int = 5`, `const x = ...`, `var x = ...`) caen en fallback. | `GenericCodeAnalyzer.cs:102-290` | **Media** | — | Añadir patrón de declaración con tipo. | Prueba de narración de declaraciones. |
| F-04 | `ExpressionNarrator` no reconoce operadores compuestos (`===`, `!==`, `**`, `??`, `?.`, `//`). | `ExpressionNarrator.cs:10-23` | **Media** | — | Ampliar la tabla ordenando por longitud. | Prueba de cada operador. |

### G. Importación de documentos (FASE 8)

| ID | Problema | Archivos afectados | Grav. | Dependencias | Solución propuesta | Pruebas necesarias |
|---|---|---|---|---|---|---|
| G-01 | No hay extracción real de **PDF, DOCX, EPUB**. No están en `TextExtensions`: se rechazan. | `DocumentImporter.cs:6-33` | **Alta** | — | DOCX/EPUB vía `ZipArchive` + XML; PDF con extractor de streams Flate + operadores `Tj/TJ` (o dependencia si está disponible); RTF con parser de grupos y `\u` escapes. | Prueba con archivos de cada formato generados en la prueba. |
| G-02 | `.rtf` se declara compatible pero se lee como texto crudo (`{\rtf1 ...}`), presentando como válido un formato no interpretado. | `DocumentImporter.cs:8,28` | **Alta** | Regla 8 del documento | Parser RTF real o quitar `.rtf` de la lista hasta implementarlo. | Prueba de que el contenido RTF leído no contiene backslashes de control. |
| G-03 | `File.ReadAllText` carga el archivo completo en memoria; sin streaming para documentos extensos. | `DocumentImporter.cs:28` | **Media** | — | Leer por fragmentos/stream y limitar el tamaño máximo con diagnóstico. | Prueba con documento de 10 MB y medición de memoria. |

### H. Compilación, dependencias y calidad (FASES 10-11)

| ID | Problema | Archivos afectados | Grav. | Dependencias | Solución propuesta | Pruebas necesarias |
|---|---|---|---|---|---|---|
| H-01 | `using Microsoft.Maui.ApplicationModel.Communication` para `TextToSpeech`/`ITextToSpeech`/`SpeechOptions`. El namespace correcto es **`Microsoft.Maui.Media`**. La app MAUI no compilaría. | `MauiProgram.cs:10`, `MauiSpeechEngine.cs:4` | **Crítica** | MAUI Essentials | Corregir imports y verificar compilación con workloads instalados. | `dotnet build src/Lector.App -f net8.0-windows...` y `-f net8.0-android`. |
| H-02 | `Directory.Build.props` fija `net8.0` mientras el SDK instalado es 10.0.404; el README afirma .NET 8 LTS. Los workloads de MAUI para net8 pueden no estar disponibles con SDK 10. | `Directory.Build.props`, `README.md`, `Lector.App.csproj` | **Media** | SDK/workloads | Alinear TFM de todas las bibliotecas con el canal de MAUI instalado (preferiblemente net10.0) y documentar la combinación verificada. | `dotnet workload list` y compilación real. |
| H-03 | Hay `bin/`, `obj/` y DLL/PDB en el paquete fuente (aunque `.gitignore` los excluye). | `src/*/bin`, `src/*/obj`, `tests/*/bin`, `tests/*/obj` | **Media** | — | Eliminar antes de entregar; mantener `.gitignore`. | Verificación de árbol limpio. |
| H-04 | `LocalStore.Dispose()` vacío y una conexión nueva por operación; sin `VoiceProfile` activo persistido. | `LocalStore.cs:122` | **Baja** | SQLite | Implementar `IDisposable` real o eliminar la interfaz si no aporta. | Prueba de que no quedan archivos `-wal` abiertos. |
| H-05 | Eventos `ProgressChanged`/`ErrorOccurred` de `MauiSpeechEngine` nunca se disparan. | `MauiSpeechEngine.cs:81-82` | **Baja** | UI | Conectar progreso del motor o quitar los eventos del contrato si no se usan. | — |
| H-06 | `GenerateDocumentationFile=false` aunque las interfaces están documentadas; contratos no exportados. | `Directory.Build.props:8` | **Baja** | — | Generar XML de documentación para los proyectos de biblioteca. | — |

---

## 4. Requisitos vs. código real (resumen)

| Requisito del documento maestro | Estado real |
|---|---|
| Sintetizar audio localmente | ❌ Solo `SpeakAsync` directo; `SynthesizeAsync` lanza excepción. |
| Salida de audio compatible | ❌ `IAudioOutput` sin implementaciones. |
| Cola de reproducción / pregeneración | ⚠️ Implementada en `SpeechPlaybackEngine`, **no conectada** a la app. |
| Sin pausas artificiales | ⚠️ Parcial: segmentación lingüística sí, pero sin control de silencios del motor. |
| Unica secuencia de reproducción | ✅ En `SpeechPlaybackEngine` (productor/consumidor); ❌ en el motor usado. |
| Control de memoria / liberación de recursos | ❌ Streams pregenerados no se liberan al detener. |
| Cancelación segura | ⚠️ Parcial; con esperas síncronas. |
| Pausa sin destruir fragmento | ❌ El motor usado cancela el fragmento. |
| Posición actual | ❌ No expuesta. |
| VoiceId real | ❌ Se interpreta como culture. |
| Velocidad / tono / volumen | ⚠️ Volumen y tono parciales; velocidad sin efecto. |
| Voces offline verificadas | ❌ Todas se marcan offline sin probar. |
| Perfiles integrados en UI | ❌ Guardados pero no aplicados. |
| Símbolos: omitir / interpretar / literal | ⚠️ Implementado, con lagunas en catálogo y modo Omit. |
| No destruir números/identificadores/cadenas | ✅ Cubierto por tests básicos. |
| Configuración enlazada en UI | ❌ `SymbolModes` declarado pero inactivo. |
| Análisis de código estructural | ⚠️ Léxico línea a línea (ADR-0002), sin analizadores registrados. |
| Importación PDF/DOCX/EPUB/RTF | ❌ No implementada; RTF mal presentado como compatible. |
| Pruebas de audio real / fluidez | ❌ No realizadas; dependen de dispositivo. |
| Funcionamiento offline | ⚠️ Diseño sin servicios remotos, pero sin verificación de voz local. |
| Android y Windows equivalentes | ❌ Sin adaptadores nativos; app probablemente no compila (H-01). |

---

## 5. Plan de corrección por fases (dependencias)

1. **FASE 2** — Corregir H-01, implementar `SynthesizeAsync` nativo (Windows/Android), `IAudioOutput` nativo, conectar `SpeechPlaybackEngine`, drenar y liberar streams, silencios a cero. *Sin esto, el resto no tiene efecto audible.*
2. **FASE 3** — Máquina de estados, pausa/reanudación sin destruir el fragmento, `StopAsync` totalmente asíncrono, posición, pruebas de interrupción.
3. **FASE 4** — VoiceId real, probe de offline, velocidad/tono/volumen, perfiles, enumeración de voces.
4. **FASE 5** — Catálogo completo, reglas de Omit/Interpret/Literal coherentes, pruebas por carácter.
5. **FASE 6** — Propiedades y controles enlazados, transmisión a procesadores reales.
6. **FASE 7** — Analizadores especializados, multilínea, anidamiento, declaraciones; mantener fallback técnico.
7. **FASE 8** — Extractores reales TXT/PDF/DOCX/EPUB/RTF/código, sin modificar el original.
8. **FASE 9** — Pruebas funcionales (no solo "no lanza excepción") y pruebas en dispositivo.
9. **FASE 10** — Limpieza, TFM alineado, eliminación de binarios de compilación.
10. **FASE 11** — Compilación y pruebas reales; informe con resultados honestos.

---

## 6. Riesgos y limitaciones conocidas

- **Sin workloads MAUI/Android/JDK** no se puede compilar ni probar la aplicación; los adaptadores nativos se escribirán siguiendo la documentación oficial, pero su compilación queda pendiente y se documentará como tal.
- **Tree-sitter** requiere binarios nativos por plataforma; se mantiene el analizador léxico con punto de extensión (ADR-0002) y se refuerza con analizadores especializados en managed code.
- **PDF** sin dependencias externas: un extractor propio cubre PDFs con streams `FlateDecode` y texto simple; no cubre escaneos (imágenes) ni cifrados. Se documentará.
- La fluidez perceptiva **solo se puede medir en dispositivo real**; las pruebas automatizadas miden continuidad estructural (sin solapes, sin words cortadas, sin streams sin liberar).

---

## 7. Seguimiento de la auditoría (resolución por fases)

> Esta sección se añadió después de completar la FASE 1. Durante la auditoría no se
> modificó ningún archivo de código; los cambios posteriores se documentan aquí.

| Hallazgo | Resolución |
|---|---|
| A-01, A-02, A-03 | Implementados `WindowsSpeechSynthesizer`, `AndroidSpeechSynthesizer`, `WindowsAudioOutput` y `AndroidAudioOutput`; `MauiSpeechEngine.SynthesizeAsync` delega al sintetizador nativo; DI registra `SpeechPlaybackEngine`. Ver ADR-0003. |
| A-04, A-05, A-06, A-08 | `StopAsync` asíncrono con semaphore, drenaje de streams pregenerados, posición/duración en `IAudioOutput` y `PlaybackStatus`. |
| A-07 | `AppendedSilence` y `PunctuationSilence` a cero en Windows; cola contigua en Android. |
| B-01, B-02, B-03 | Pausa diferida en el motor directo; pausa real con posición en el motor de streams; máquina de estados y 4 pruebas nuevas. |
| C-01 … C-06 | VoiceId real, velocidad/tono/volumen, verificación por síntesis con caché, perfiles activos y picker de voces en la UI. |
| D-01, D-02, D-04 | Catálogo ampliado; `*` ya no se omite; `PausePunctuation` se usa como referencia en pruebas. |
| D-03 | **Falso positivo:** el código ya devolvía un espacio para el guion entre letras en modo `Omit`. No se cambió. |
| E-01, E-02, E-03 | Todas las propiedades y controles enlazados; comandos Pausa/Reanudación. |
| F-01 … F-04 | Unión de líneas continuadas, profundidad de bloques, declaraciones de variables y operadores compuestos. |
| G-01, G-02, G-03 | Extractores reales para DOCX, EPUB, RTF y PDF; lectura asíncrona; formatos no interpretables se rechazan. |
| H-01 | Corregido: `Microsoft.Maui.Media` en `MauiProgram.cs` y `MauiSpeechEngine.cs`. |
| H-02 | TFM alineados a `net10.0` / `net10.0-android` / `net10.0-windows10.0.19041.0`. |
| H-03 | `bin/`/`obj/` eliminados del paquete fuente al finalizar. |
| H-04, H-05, H-06 | Parcial: documentación XML y eventos de progreso quedan como deuda menor documentada. |

**Resultado de validación tras las correcciones:** 119/119 pruebas del núcleo y 13/13 de
infraestructura en net10.0. Compilación MAUI/Android y pruebas en dispositivo **pendientes**
por falta de workloads y JDK; ver `docs/estado-de-etapas.md`.

*Fin del informe de FASE 1 y su seguimiento.*
