# Pruebas automatizadas de saltos y navegación de audio — PROMPT 11 (2026-12-16)

Alcance: navegación por fragmentos y párrafos de `SpeechPlaybackEngine` y
`DirectSpeechPlaybackEngine`, modelo de posición, integridad de la cola,
concurrencia de saltos rápidos, límites, integración con `MainViewModel` y
verificación multiplataforma. El árbol de trabajo ya contenía cambios sin confirmar
de sesiones anteriores; no se revirtió ni se reescribió nada fuera del alcance. No se
añadieron motores ni dependencias nuevas. El detalle de los cambios y de las cifras
medidas está en este informe.

---

## 1. Auditoría inicial (FASE A)

Flujo real de reproducción y navegación encontrado:

- `ReadingCoordinator` procesa el texto (`TextProcessor`) y delega en
  `ISpeechPlaybackEngine.PlayAsync` con `PlaybackRequest.SpokenText`.
- `LinguisticSegmenter` divide el texto en `TextSegment` con índice y longitud de
  carácter; antes de esta pasada no aportaba información de párrafo.
- `SpeechPlaybackEngine` usa un productor (síntesis con reintentos y prefetch
  adaptativo) y un consumidor (salida de audio) unidos por un canal acotado. Cada
  lectura es una `PlaybackSessionHandle` con generación, CTS enlazado y reserva del
  sintetizador (`ISpeechEngineCoordinator`). `DirectSpeechPlaybackEngine` usa un
  único worker con `SpeakAsync` y el mismo contrato de sesión.
- La posición vigente vivía en `PlaybackCursor` (`CurrentFragment`, `TotalFragments`,
  texto) y `PlaybackStatus` no exponía párrafo ni rango de caracteres. `SkipAsync`
  ya existía y se implementaba como detención de la sesión y reinicio desde el
  fragmento destino (`PlayCoreAsync`/`PlayFromAsync` con `startIndex`).
- La cola de prefetch se drenaba en el `finally` del pipeline; los saltos cancelaban
  la sesión anterior y creaban una nueva generación.
- En la interfaz, `MainViewModel` escuchaba `StatusChanged` y enviaba los saltos a
  través de `PlaybackPresentationCoordinator`; los comandos `SkipForwardCommand` y
  `SkipBackwardCommand` ya existían. No filtraba estados por `SessionGeneration`.
- `CliPlaybackCoordinator` traduce los comandos de consola al mismo motor.
- Las pruebas previas de saltos (`PlaybackSkipTests`, 4 casos) solo cubrían avance y
  retroceso básicos con un doble simple; no había pruebas de párrafos, concurrencia,
  cola, límites ni integración con la interfaz.

Riesgos concretos detectados en el código existente: el reinicio del cursor tras un
salto perdía el índice destino, la aritmética de `SkipAsync` podía desbordar con
deltas extremos, el orden de publicación de estados dependía de que la síntesis
fuera asíncrona y la UI aceptaba estados de sesiones ya superadas.

---

## 2. Contratos y modelo de posición (FASE B)

`PlaybackStatus` expone ahora, además de los campos existentes, la posición
confirmada por el motor:

| Campo | Significado |
|---|---|
| `CurrentFragment` / `TotalFragments` | Índice 0-based del fragmento vigente y total de la sesión. |
| `CurrentParagraph` / `TotalParagraphs` | Índice 0-based del párrafo lógico vigente (los párrafos vacíos no cuentan) y total de párrafos no vacíos comprimidos. |
| `FragmentStartIndex` / `FragmentLength` | Posición de carácter y longitud del fragmento en `PlaybackRequest.SpokenText`, tal como los reporta el segmentador. |
| `Position` / `Duration` | Tiempo de audio dentro del fragmento vigente (posición y duración informadas por `IAudioOutput`); en pausa se conserva la instantánea de pausa (`PausedPosition`). |
| `SessionGeneration` | Generación de la sesión que emitió el estado; permite descartar eventos tardíos de sesiones anteriores. |

`TextSegment` incorpora `ParagraphIndex` y `ParagraphCount` con valores por defecto
(`0`) para no romper segmentadores externos. `LinguisticSegmenter` calcula los
párrafos comprimiendo los vacíos y conservando tramos `[StartIndex, StartIndex+Length)`
monótonos y sin huecos de contenido no blanco. Si el segmentador no aporta metadatos
(o aporta metadatos incoherentes), el motor trata cada fragmento como un párrafo.

### Contrato de `SkipAsync(int fragmentDelta)`

- Positivo avanza, negativo retrocede; el destino se recorta siempre a
  `[0, totalFragmentos - 1]` con aritmética de enteros anchos (`long`), de modo que
  deltas extremos como `int.MaxValue`/`int.MinValue` no desbordan.
- Sin sesión activa, en estado terminal, con delta cero o si el destino recortado
  coincide con el actual, no tiene efecto.
- Las solicitudes concurrentes se serializan en `_sessionGate`: la última solicitud
  válida que llega a la compuerta fija el destino y las anteriores no reactivan su
  sesión.
- La cancelación mientras se espera la compuerta aborta sin tocar la sesión. Una vez
  adquirida la compuerta, la operación se completa de forma atómica e ignora nueva
  cancelación (limitación documentada).

### Contrato de `SkipParagraphAsync(int paragraphDelta)`

Documentado en el XML de `ISpeechPlaybackEngine.SkipParagraphAsync` y resuelto por
`ParagraphNavigation.ResolveTarget`:

- Hacia adelante salta al primer fragmento del párrafo destino; si no existe un
  párrafo posterior, no tiene efecto.
- Hacia atrás, si el fragmento vigente no es el primero de su párrafo, primero se
  coloca en el inicio de ese párrafo y los pasos restantes retroceden párrafos
  completos; el resultado se recorta al primer fragmento del documento.
- Los párrafos vacíos no son destinos. Delta cero, estado terminal o ausencia de
  sesión son no-op.
- Metadatos ausentes o malformados (índices negativos, no contiguos, fuera de rango)
  degradan de forma segura: sin metadatos cada fragmento es un párrafo; con
  metadatos incoherentes no hay destino y la operación es no-op (nunca produce
  índices negativos ni fuera de rango).

### Límites definidos y documentados (FASE F)

| Caso límite | Comportamiento esperado y verificado |
|---|---|
| Documento vacío o solo espacios | Sin fragmentos: estado `Idle`/cero, `SkipAsync` y `SkipParagraphAsync` son no-op. |
| Saltar antes del primer fragmento | Se recorta al fragmento 0; si ya está en 0, no-op. |
| Saltar después del último fragmento | Se recorta a `total - 1`; si ya está en el último, no-op; completa el último fragmento. |
| Documento de un solo párrafo | Avance por párrafo: no-op. Retroceso desde mitad: inicio del párrafo; ya en el inicio: no-op. |
| Párrafos vacíos / consecutivos | Se comprimen; no son destinos ni cuentan en `TotalParagraphs`. |
| Fragmentos de un solo carácter | Todos los saltos permanecen en rango y `FragmentLength == 1`; sin metadatos de párrafo se degrada a pasos de fragmento. |
| Texto muy extenso | Índices válidos, recorte a extremos, sin pérdida ni duplicación de fragmentos; el segmentador real produce tramos monótonos. |
| Fragmentación irregular | Los saltos usan los índices reales de los segmentos; nunca producen índices inválidos. |
| Deltas que exceden el documento (`±int.MaxValue`, negativos) | Recorte seguro a extremos con aritmética `long`, sin desbordamiento. |
| Metadatos de párrafo negativos o colgantes | Fallback seguro o no-op; ninguna operación deja índices negativos o fuera de rango. |

---

## 3. Pruebas implementadas (FASES C–G)

Todas las pruebas usan proveedores TTS y salida de audio simulados, compuertas
`TaskCompletionSource`, `CancellationToken` y esperas por condición/estado (sin
`Thread.Sleep` ni dependencia de velocidad del dispositivo). La única espera
periódica es el sondeo acotado con plazo de `Wait.UntilAsync` para continuaciones
fire-and-forget de la UI, con plazo máximo como detector de bloqueo.

| Fase | Archivo | Pruebas | Cobertura principal |
|---|---|---:|---|
| C | `tests/Lector.Core.Tests/PlaybackSkipNavigationTests.cs` | 19 | Avance a siguiente fragmento y multi-posición con posición exacta y sin repetir el anterior; salto durante reproducción, pausa, síntesis pendiente y cola preparada; retroceso durante reproducción/pausa, desde el último fragmento y con síntesis pendiente; párrafos hacia adelante/atrás, multi-paso con recorte, desde mitad de párrafo y desde el primero; fallback sin metadatos; delta cero/sin sesión; paridad del motor directo; pausa y reanudación tras salto. |
| B/C | `tests/Lector.Core.Tests/PlaybackSkipPositionTests.cs` | 4 | Segmentador real: compresión de párrafos vacíos, rangos de carácter y contenido no blanco monótono; saltos por párrafo con motor real y estado con índices exactos de documento; posición/duración dentro del fragmento y fracción en pausa. |
| D | `tests/Lector.Core.Tests/PlaybackSkipConcurrencyTests.cs` | 8 | Saltos concurrentes rápidos: gana la última solicitud válida; la sesión antigua nunca reproduce; síntesis tardía se libera y no sobrescribe el destino; salto cancelado esperando la compuerta no altera la sesión; direcciones opuestas sin duplicados entre sesiones; salto con cambio de voz sin bloqueo mutuo ni reserva obsoleta; salto tras error/completado es no-op; salto durante liberación no reactiva la sesión; saltos rápidos del motor directo con `SpeakAsync` cancelado que no revive. |
| E | `tests/Lector.Core.Tests/PlaybackQueueIntegrityTests.cs` | 4 | La cola antigua se drena y todos sus streams se liberan sin sonar; la nueva sesión sintetiza desde el destino en orden exacto; retroceso descarta el futuro preparado y reproduce la cola restante una sola vez; salto al último completa solo ese fragmento y descarta la cola sobrante; salto desde pausa descarta la cola retenida y reinicia desde el destino; generaciones no retroceden ni se mezclan. |
| F | `tests/Lector.Core.Tests/PlaybackSkipLimitsTests.cs` | 10 | Documento vacío/blanco; un solo párrafo; párrafos vacíos; fragmentos de un carácter; deltas extremos con `int.MaxValue`/`int.MinValue` en ambos motores; documento largo con recorte y sin pérdida/duplicación; segmentador real con texto muy extenso; metadatos irregulares, negativos o colgantes; prueba de propiedad con semilla fija que aleatoriza saltos de fragmento y párrafo y comprueba índices siempre dentro del documento. |
| G | `tests/Lector.App.Tests/MainViewModelSkipIntegrationTests.cs` | 4 | Filtro de generación: estados tardíos de sesiones anteriores no retroceden estado/posición/indicador; `CanExecute` de botones según estado y envío real de avance/retroceso al motor; pulsaciones concurrentes: el mismo botón coalesce mientras está en vuelo y el botón opuesto llega al motor; prueba de extremo a extremo con `SpeechPlaybackEngine` real, proveedores de voz/audio simulados con compuertas, `MainViewModel` y `ReadingCoordinator`: avance, pausa, retroceso desde pausa, finalización y coincidencia exacta UI↔motor en cada paso. |
| A-G | `tests/Lector.Core.Tests/SkipTestKit.cs` | — | Infraestructura determinista de pruebas: `StatusRecorder`, `ParagraphSegmenter`, `LegacyPipeSegmenter`, `GatedAudioOutput`, `ScriptedSpeechEngine` (streams creados/liberados y compuertas de síntesis), `ScriptedDirectEngine`, `SkipTrackingStream`. |
| A/G | `tests/Lector.App.Tests/Fakes.cs`, `tests/Lector.App.Tests/Wait.cs` | — | `FakePlayback` registra saltos y expone `SkipGate`; `RaiseStatus` actualiza estado solo para generaciones no anteriores; `Wait.UntilAsync` admite diagnóstico perezoso para fallos con el estado real al agotarse el plazo. |

Las pruebas de regresión exigidas quedan cubiertas por los casos anteriores:
fragmentos anteriores tras saltar (navegación y cola), síntesis anterior no cancelada
(concurrencia: cancelación y liberación de streams), posiciones desactualizadas
(UI por generación y posición exacta del motor), duplicados y pérdidas (cola y
generaciones), motor bloqueado (saltos tras error/completados/liberación y cambio de
voz), reinicio incorrecto de cola (integridad de cola) y desincronización UI↔motor
(`MainViewModelSkipIntegrationTests`).

---

## 4. Problemas encontrados, causas raíz y correcciones (FASE I)

| ID | Componente | Problema encontrado | Causa raíz | Corrección |
|---|---|---|---|---|
| P1 | `PlaybackCursor.Reset` | Tras un salto, el cursor se reiniciaba en el fragmento 0 aunque la sesión arrancara en otro índice; un segundo salto inmediato calculaba su destino desde 0 y el estado podía reportar un fragmento incorrecto. | `Reset(total, first)` asignaba `_currentFragment = 0` en lugar de `first?.FragmentIndex ?? 0`, asumiendo que toda sesión empieza en el primer fragmento. | `Reset` usa `first?.FragmentIndex ?? 0`; cubierto por pruebas de saltos encadenados/concurrentes y de cola. |
| P2 | `SpeechPlaybackEngine.SkipAsync` / `DirectSpeechPlaybackEngine.SkipAsync` | Deltas extremos (p. ej. `int.MaxValue` desde un índice > 0) desbordaban la suma `int` y producían destinos negativos o incorrectos. | Aritmética `int` sin conversión ancha antes del recorte. | Cálculo con `(long)` y `Math.Clamp` a `[0, total - 1]` en ambos motores; prueba dedicada con `int.MaxValue`/`int.MinValue`. |
| P3 | `SpeechPlaybackEngine.RunPipelineAsync` | Con proveedores síncronos (síntesis y salida que completan sin ceder el hilo), el consumidor podía publicar `Playing` y acto seguido `RunPipelineAsync` publicaba `Buffering`, dejando la UI en «Cargando…» aunque el fragmento ya estaba sonando. | La transición a `Buffering` se hacía después de lanzar productor y consumidor, que podían ejecutar su parte síncrona antes de esa línea. | La transición y publicación de `Buffering` se realizan antes de arrancar productor y consumidor; regresión cubierta por la prueba de integración UI↔motor con proveedor síncrono simulado. |
| P4 | `MainViewModel` | Un estado tardío de una sesión anterior (tras un salto o stop+play) podía sobrescribir la posición/estado visibles de la sesión vigente. | El manejador de `StatusChanged` aplicaba todo evento sin comparar `SessionGeneration`. | `_playbackGeneration` rechaza estados con generación menor y acepta transiciones de la misma generación o de una nueva; cubierto por `StaleSessionStatus_CannotRegressUiPositionOrState` y la prueba de extremo a extremo. |
| P5 | Modelo de posición y navegación | No existía contrato de párrafo ni rango de caracteres en el estado, ni salto por párrafo; no era posible verificar la posición lógica exacta ni el salto entre párrafos. | `TextSegment`/`PlaybackCursor`/`PlaybackStatus` solo modelaban índices de fragmento y el motor solo exponía `SkipAsync`. | Metadatos de párrafo en `LinguisticSegmenter` con compresión de vacíos, resolución centralizada en `ParagraphNavigation`, `SkipParagraphAsync` en ambos motores, campos de posición ampliados y fallback seguro para segmentadores externos. |

Causas raíz transversales:

1. **Suposiciones implícitas sobre el índice inicial**: el cursor asumía que una
   sesión siempre arranca en 0, aunque los saltos ya existentes arrancaban en
   `startIndex`.
2. **Aritmética de índices sin protección**: los deltas públicos no se validaban
   contra el rango antes de sumar; los extremos de `int` podían desbordar.
3. **Orden de publicación de estados no independiente del proveedor**: la secuencia
   de estados dependía de que la primera espera asíncrona cediera el hilo.
4. **Falta de filtro de generación en la UI**: el contrato ya emitía
   `SessionGeneration`, pero la presentación no lo usaba para descartar estados
   obsoletos.
5. **Modelo de posición insuficiente**: sin párrafo, rango de caracteres ni tiempo
   dentro del fragmento no se podía comprobar la precisión exigida.

---

## 5. Archivos modificados

### Código de producción

| Archivo | Cambio |
|---|---|
| `src/Lector.Shared/Models/PlaybackModels.cs` | `PlaybackStatus` ampliado con `CurrentParagraph`, `TotalParagraphs`, `FragmentStartIndex`, `FragmentLength`. |
| `src/Lector.Core/Abstractions/SpeechInterfaces.cs` | `SkipParagraphAsync` por defecto con contrato XML de límites; campos de párrafo en `TextSegment`; documentación de defaults de `PlaybackRequest`. |
| `src/Lector.Core/Speech/LinguisticSegmenter.cs` | Cálculo de párrafos comprimidos por segmento y fallback de un párrafo ante timeout. |
| `src/Lector.Core/Speech/ParagraphNavigation.cs` (nuevo) | Resolución de destino por párrafo con validación de metadatos, compresión y recorte. |
| `src/Lector.Core/Speech/PlaybackCursor.cs` | Metadatos de párrafo/rango de caracteres, `Snapshot`/`Take`, `PausedPosition`; corrección de `Reset` (P1). |
| `src/Lector.Core/Speech/SpeechPlaybackEngine.cs` | `SkipParagraphAsync`, posición ampliada en estado, corrección de desbordamiento (P2), limpieza de segmentos en documento vacío, orden de `Buffering` (P3). |
| `src/Lector.Core/Speech/DirectSpeechPlaybackEngine.cs` | Paridad de `SkipParagraphAsync`, posición ampliada en estado y corrección de desbordamiento (P2). |
| `src/Lector.Presentation/ViewModels/MainViewModel.cs` | Filtro de generación para estados obsoletos (P4). |

### Pruebas

| Archivo | Cambio |
|---|---|
| `tests/Lector.Core.Tests/SkipTestKit.cs` | Nuevo kit determinista de dobles y compuertas. |
| `tests/Lector.Core.Tests/PlaybackSkipNavigationTests.cs` | Nuevo, 19 pruebas (Fase C y paridad directa). |
| `tests/Lector.Core.Tests/PlaybackSkipPositionTests.cs` | Nuevo, 4 pruebas (modelo de posición con segmentador real). |
| `tests/Lector.Core.Tests/PlaybackSkipLimitsTests.cs` | Nuevo, 10 pruebas (Fase F y propiedad aleatoria con semilla fija). |
| `tests/Lector.Core.Tests/PlaybackSkipConcurrencyTests.cs` | Nuevo, 8 pruebas (Fase D). |
| `tests/Lector.Core.Tests/PlaybackQueueIntegrityTests.cs` | Nuevo, 4 pruebas (Fase E). |
| `tests/Lector.App.Tests/Fakes.cs` | `FakePlayback` con registro de saltos, `SkipParagraphAsync`, `SkipGate` y actualización de estado filtrada por generación. |
| `tests/Lector.App.Tests/MainViewModelSkipIntegrationTests.cs` | Nuevo, 4 pruebas (Fase G, incluida integración extremo a extremo con motor real). |
| `tests/Lector.App.Tests/Wait.cs` | Sobrecarga con diagnóstico perezoso para el mensaje de timeout. |

### Documentación

| Archivo | Cambio |
|---|---|
| `docs/informes/pruebas-saltos-navegacion-2026-12-16.md` | Este informe. |
| `README.md` | Cifras de pruebas re-medidas (973/973) y referencia al informe. |
| `docs/estado-de-etapas.md` | Sección nueva con la evidencia medida de esta pasada. |

---

## 6. Resultados de ejecución

Medido el 2026-12-16 con .NET SDK 10.0.404 (SDK del perfil en `PATH`), después del
último cambio de código. Comandos ejecutados:

| Suite | Comando | Resultado |
|---|---|---|
| Core | `dotnet test tests/Lector.Core.Tests/Lector.Core.Tests.csproj` | ✅ **625/625** (28 s) |
| App (presentación, sin UI MAUI real) | `dotnet test tests/Lector.App.Tests/Lector.App.Tests.csproj` | ✅ **145/145** (2 s) |
| CLI | `dotnet test tests/Lector.Cli.Tests/Lector.Cli.Tests.csproj` | ✅ **34/34** (13 s) |
| Infrastructure | `dotnet test tests/Lector.Infrastructure.Tests/Lector.Infrastructure.Tests.csproj` | ✅ **169/169** (59 s) |
| **Total** | | ✅ **973/973** |

Relación con la línea base medida al inicio (PROMPT 09): Core 580 → 625 (+45),
App 141 → 145 (+4), CLI 34 y Infrastructure 169 sin cambios; total 924 → 973
(+49 pruebas nuevas), sin eliminar ni omitir ninguna prueba previa.

Guardas y compilaciones:

| Comprobación | Resultado |
|---|---|
| `scripts/comprobar-capas.ps1` | ✅ EXIT=0 (límites de UI y presentación, pureza, CLI y grafo de referencias) |
| `Lector.Core`, `Lector.Presentation`, `Lector.Infrastructure`, `Lector.Cli` | ✅ 0 errores, 0 advertencias (compilación correcta) |
| `Lector.App` Windows (`-f net10.0-windows10.0.19041.0 -c Debug -warnaserror`) | ✅ 0 errores, 0 advertencias (1 m 46 s) |
| `Lector.App` Android (`-f net10.0-android -c Debug -warnaserror`) | ✅ 0 errores, 0 advertencias (1 m 42 s) |

Notas de ejecución:

- La primera corrida filtrada del núcleo (49 pruebas del filtro `PlaybackSkip` +
  `PlaybackQueueIntegrityTests`, que incluye las 4 pruebas previas de
  `PlaybackSkipTests`) terminó 49/49 tras corregir una expectativa incorrecta de la
  prueba de cola sobre el fallback de párrafos del segmentador legado.
- La primera corrida de la prueba de integración UI↔motor destapó la carrera P3
  (`Buffering` sobrescribía `Playing` con proveedor síncrono); corregida en el motor
  y re-ejecutada, quedó 4/4 y después la suite App completa 145/145.
- Todas las cifras anteriores son de ejecuciones reales de `dotnet test`; no se
  declara ninguna prueba como superada sin haberla ejecutado.

---

## 7. Cobertura alcanzada

La cobertura se mide por escenarios y contratos verificados (el repositorio no tiene
configurado un recolector de cobertura de líneas tipo Coverlet, por lo que no se
afirma un porcentaje de líneas no medido):

| Fase / criterio | Estado verificado |
|---|---|
| A. Auditoría de navegación existente | ✅ Realizada y documentada en la sección 1. |
| B. Contratos y posición de reproducción | ✅ Campos de párrafo/rango/tiempo dentro del fragmento, contrato de párrafo y límites documentados en XML y probados. |
| C. Avance y retroceso (fragmento, multi-posición, pausa, síntesis pendiente, párrafos, ambos motores) | ✅ 19 + 4 pruebas de navegación/posición, con secuencias de reproducción exactas y ausencia de repetición del fragmento anterior. |
| D. Concurrencia y saltos rápidos | ✅ 8 pruebas deterministas con TCS/CTS/compuertas; última solicitud válida gana; sesiones obsoletas no reproducen ni sobrescriben. |
| E. Integridad de la cola | ✅ 4 pruebas: drenaje y liberación de cola antigua, orden sin duplicados/pérdidas, reinicio de prefetch en destino, finalización `Completed`. |
| F. Límites y casos extremos | ✅ 10 pruebas, incluida propiedad aleatoria con semilla fija y deltas extremos sin desbordamiento. |
| G. Integración con la interfaz | ✅ 4 pruebas: botones, indicador, estado tras salto, sincronización UI↔motor con motor real y filtro de generación. |
| H. Validación Android y Windows | ⚠️ Parcial: compilación y pruebas simuladas (ver sección 8); dispositivo/emulador real pendiente. |
| I. Informe final | ✅ Este documento. |

Regresiones exigidas por el prompt: cubiertas y ejecutadas en las suites Core y App
(ver sección 3). No se añadieron pruebas dependientes del reloj o de la velocidad del
dispositivo; los plazos máximos solo convierten bloqueos en fallos diagnosticables.

---

## 8. Validación multiplataforma (FASE H)

### Pruebas simuladas (ejecutadas)

Las pruebas de Core y App se ejecutan sobre `net10.0` sin MAUI ni dispositivos y
cubren la lógica común a Android y Windows con proveedores TTS/audio simulados:

| Plataforma | Escenario exigido | Evidencia simulada |
|---|---|---|
| Android | Avance y retroceso | `PlaybackSkipNavigationTests` (buffer y directo), `PlaybackSkipPositionTests`, `MainViewModelSkipIntegrationTests`. |
| Android | Saltos rápidos | `PlaybackSkipConcurrencyTests` (última solicitud válida gana, sin duplicados entre generaciones). |
| Android | Navegación durante reproducción | Saltos durante `Playing` con salida retenida y cola preparada; pausa/reanudación tras salto. |
| Android | Pausa y reanudación después de saltar | `Buffered_SkipForward_DuringPause_ResumesFromTarget`, `Buffered_SkipBackward_DuringPause_LandsOnExactTarget`, `Buffered_PauseAndResumeAfterSkip_ContinuesFromTarget`, integración UI. |
| Android | Reinicio de síntesis | Cola: nueva sesión sintetiza desde el destino, streams antiguos liberados (`CreatedCount == DisposedCount`), prefetch reiniciado. |
| Windows | Avance y retroceso | Mismas suites de navegación/posición (buffer y directo) y App. |
| Windows | Cancelación de la síntesis anterior | `PlaybackSkipConcurrencyTests` (síntesis pendiente/tardía cancelada y liberada, no sobrescribe destino) y `PlaybackQueueIntegrityTests`. |
| Windows | Navegación rápida | `Buffered_RapidConcurrentSkips...`, `Direct_RapidSkips...`, pulsaciones concurrentes en la UI. |
| Windows | Reinicio de reproducción | Reinicio desde destino en ambos motores tras pausa, salto o error; finalización correcta. |
| Windows | Liberación de recursos antiguos | `ScriptedSpeechEngine`/`SkipTrackingStream` verifican creación vs liberación de streams y drenaje de la cola antigua; prueba de salto mientras la sesión se libera. |

### Proveedores reales / dispositivo (pendiente)

- **Android — PENDIENTE de dispositivo/emulador real.** En el entorno existe
  `C:\Users\cordero\AppData\Local\Android\Sdk\platform-tools\adb.exe`, pero
  `adb devices` no lista ningún dispositivo y el emulador Android no está instalado
  (`emulator.exe` ausente / sin AVD). No se instaló ni ejecutó la app, no se probó el
  sintetizador/`MediaPlayer` nativo y no hay medición acústica. Los escenarios de la
  tabla anterior están cubiertos solo en simulación.
- **Windows — PENDIENTE de prueba con proveedores reales en la app.** No se ejecutó
  la app Windows con `Windows.Media.SpeechSynthesis`/`WindowsAudioOutput` reales ni
  captura acústica; las pruebas de la tabla son simuladas. La compilación de la app
  no valida el comportamiento nativo en tiempo de ejecución ni la liberación real de
  recursos del reproductor del sistema.

No se presenta ninguna de estas validaciones reales como completada.

---

## 9. Pruebas pendientes y limitaciones detectadas

### Pruebas pendientes

1. Android en dispositivo o emulador real: avance/retroceso, saltos rápidos,
   navegación durante reproducción, pausa/reanudación tras salto, reinicio de
   síntesis con `TextToSpeech`/`MediaPlayer` reales, liberación de recursos y
   ausencia de audio residual de sesiones antiguas.
2. Windows con la app y proveedores reales: avance/retroceso, cancelación de
   síntesis anterior, navegación rápida, reinicio de reproducción, liberación de
   recursos nativos y comportamiento sin huecos (sin medición acústica).
3. Pruebas de UI MAUI real (hilos de interfaz, enlace XAML de botones/indicador):
   las pruebas de Fase G usan `MainViewModel` con despacho inline y fakes de
   servicios, más una integración con motor real y proveedores simulados.
4. Medición de cobertura de líneas con una herramienta (no configurada en el
   repositorio).

### Limitaciones detectadas

- **Coordenadas de carácter**: `FragmentStartIndex`/`FragmentLength` son exactos en
  `PlaybackRequest.SpokenText`, el texto procesado que se entrega al motor y del que
  se segmenta. No existe un mapeo de vuelta carácter a carácter al documento crudo
  anterior a `TextProcessor` (símbolos/números pueden transformar el texto); la
  correspondencia verificada es la del texto hablado segmentado. Un mapeo al
  documento original queda pendiente si se requiere resaltado exacto sobre el
  original.
- **Coalescencia en la UI**: `ViewModelCommand` ignora pulsaciones repetidas del
  mismo comando mientras su ejecución asíncrona sigue en vuelo (comportamiento
  existente probado). El botón opuesto sí llega al motor y el motor aplica la última
  solicitud válida. Pulsaciones rápidas del mismo botón durante un salto en curso no
  se encolan.
- **Cancelación de `SkipAsync`**: la cancelación mientras se espera `_sessionGate`
  aborta la operación sin alterar la sesión; una vez adquirida la compuerta la
  operación se completa de forma atómica y no atiende cancelación posterior.
- **Motor directo**: `DirectSpeechPlaybackEngine.PauseAsync`/`ResumeAsync` no están
  serializados por `_sessionGate` (deuda previa documentada, no modificada en esta
  pasada); los saltos del motor directo sí están cubiertos por pruebas.
- **`RaiseStatus` y generación**: la generación se lee al emitir; un suscriptor muy
  tardío podría recibir un estado de generación ya superada. La UI lo filtra por
  `SessionGeneration`; el CLI mantiene su manejo existente.
- **Proveedores simulados**: las pruebas no miden tiempos reales de síntesis,
  latencia de `MediaPlayer`/WinRT, silencios entre fragmentos ni comportamiento de
  adaptadores nativos ante llamadas concurrentes del sistema; solo validan la lógica
  del motor y la presentación.
- **Plazos de espera**: las pruebas de UI usan sondeo acotado con plazo máximo para
  continuaciones fire-and-forget; los plazos son detectores de bloqueo, no el
  mecanismo de sincronización del motor (que usa compuertas y eventos).

---

## 10. Conclusión

Se implementó el sistema de pruebas de saltos y navegación en las fases A–G e I, con
49 pruebas nuevas deterministas y 973/973 pruebas pasando en las cuatro suites. La
auditoría y las pruebas destaparon y corrigieron cuatro defectos reales (reinicio del
cursor tras salto, desbordamiento de deltas, orden de publicación `Buffering`/`Playing`
con proveedores síncronos y filtro de generación ausente en la UI) y se completó el
contrato de posición y navegación por párrafos. La validación con dispositivos y
proveedores reales Android/Windows (incluida cualquier medición acústica) queda
explícitamente pendiente y no se declara completada.
