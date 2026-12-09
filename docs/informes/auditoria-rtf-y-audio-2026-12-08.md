# Auditoría RTF, reproducción de audio y propagación de idioma — 2026-12-08

Alcance: `src/Lector.Infrastructure/Documents/RtfTextExtractor.cs` y su
importador, el motor de reproducción (`SpeechPlaybackEngine`,
`DirectSpeechPlaybackEngine`), las salidas de plataforma
(`AndroidAudioOutput`, `WindowsAudioOutput`), los sintetizadores y
`VoiceManager`, y la propagación nombre-de-archivo/idioma hacia el motor de
lectura de código. El motor de lectura de código en sí ya fue auditado el
2026-12-08 ([`auditoria-motor-lectura-codigo-2026-12-08.md`](auditoria-motor-lectura-codigo-2026-12-08.md));
aquí solo se corrige su límite pendiente I2 (la evidencia por extensión no
llegaba desde la app ni la CLI).

Método: lectura directa del código actual y reproducción mental de los
contratos (RTF: especificación de grupos/destinos/páginas; Android:
`MediaDataSource.ReadAt`). Sin reescritura de arquitectura ni dependencias
nuevas: la decodificación por páginas usa el proveedor inbox
`CodePagesEncodingProvider` (el mismo que ya usaba `DocumentImporter` para
TXT), verificado en compilación Windows y Android.

## 1. Problemas encontrados y causas

### RTF (`RtfTextExtractor.cs`, `DocumentImporter.cs`)

| # | Problema | Causa |
|---|---|---|
| R1 | `\'hh` se convertía con `(char)byteValue` | Un byte 0x93 en cp1252 es « (U+201C), no el control U+0093; 0x80 es €, no U+0080. Los bytes altos de cualquier página distinta de Latin-1 salían como caracteres de control o símbolos equivocados, y el motor TTS recibía controles invisibles en mitad de palabra |
| R2 | `\ansicpgN`, `\ansi`, `\mac`, `\pc`, `\pca` se ignoraban | El parser solo reconocía destino, `\u`, `\uc`, `\par/\line/\tab/\emdash/\endash`; la página declarada nunca se aplicaba ni se restauraba al cerrar grupo |
| R3 | El importador leía el RTF con `File.ReadAllTextAsync` (UTF-8 por defecto) | Un byte crudo 0xE9 (página declarada) se convertía en U+FFFD de forma silenciosa e irreversible antes de que el extractor pudiera verlo |
| R4 | Secuencias multibyte imposibles | Aunque se hubiera decodificado byte a byte, un carácter Shift-JIS son dos escapes `\'hh` consecutivos: hacía falta acumularlos y decodificar la secuencia |
| R5 | `\cell`/`\row` no producían separación | Una tabla se leía como palabras pegadas; `\page` tampoco separaba |
| R6 | `\~` salía como `~`, `\-` como `-`, `\_` como `_` | Los símbolos de control eran «carácter literal» genérico |
| R7 | Destinos no cubiertos: `headerl/headerr/footerl/footerr/headerf/footerf`, `fldinst`, `objdata` | La lista de destinos ignorados era parcial: cabeceras laterales e instrucciones de campo se colaban en el texto |
| R8 | Escape hex dañado (`\'zz`, `\'` al final) inventaba texto | Caía en la rama genérica de símbolo y emitía la comilla; los números desbordados valían 0 y `\u999999999999` emitía U+0000 |

### Audio (`AndroidAudioOutput.cs`, `WindowsAudioOutput.cs`)

| # | Problema | Causa |
|---|---|---|
| A1 | `StreamMediaDataSource.ReadAt` no validaba nada | Posición negativa → excepción al buscar; `offset+size` fuera del búfer → excepción; ambas cruzaban el callback JNI. EOF devolvía 0 (que el reproductor puede interpretar como «sin datos pero no EOF») en vez de -1, que es el contrato de `MediaDataSource`. Sin bucle: un `Read` parcial se devolvía tal cual |
| A2 | En streams no buscables, `ReadAt` ignoraba `position` | Devolvía el siguiente tramo secuencial pidiera la posición que pidiera: datos incorrectos con aspecto de correctos, p. ej. al releer la cabecera WAV |
| A3 | Seek+Read no atómico | Dos llamadas concurrentes de `MediaPlayer` podían entrelazar búsqueda y lectura y cruzar fragmentos |
| A4 | `IsPlaying`/`CurrentPosition`/`Duration` de Android lanzaban `IllegalStateException` en estado Idle/Error | El motor consulta posición/duración en cada `StatusChanged` (fuera de su red de seguridad, que solo cubría `ObjectDisposedException`): un error del reproductor podía tumbar el worker |
| A5 | `ResumeAsync` borraba `_pausedByUs` antes de `Start()` | Si `Start` lanzaba, la marca ya no reflejaba la pausa real |
| A6 | Windows: `CopyAsync` fugaba el `MemoryStream` si la copia se cancelaba | La copia solo se asignaba a `_ownedBuffer` tras copiar; un fallo dejaba el stream sin dueño ni liberación. Y `_ended` se asignaba sin escritura atómica mientras `Complete()` lo intercambiaba |

El núcleo (`SpeechPlaybackEngine`, canal acotado productor/consumidor,
prefetch adaptativo, generación anti-eventos tardíos, drenaje y liberación de
streams) y el motor directo ya habían sido corregidos en la auditoría de
lectura de código del mismo día y no presentaban defectos nuevos: se
verificó leyéndolos y con sus pruebas. `VoiceManager` y los sintetizadores
tampoco mostraron defectos nuevos (verificación de voz por síntesis real,
diccionarios concurrentes, limpieza de huérfanos: ya correctos).

### Propagación de idioma (límite I2 previo)

| # | Problema |
|---|---|
| I2 | El nombre del archivo importado (evidencia por extensión para el detector: `.py`, `.cs`, `.sql`…) se descartaba en `MainViewModel.ImportAsync` y en la CLI; no existía forma de forzar el lenguaje desde la consola |

## 2. Soluciones implementadas

**RTF.**
- El extractor mantiene la página de códigos como estado de grupo
  (pila `(emit, uc, encoding)`): `\ansicpgN` (0 = 1252), `\ansi` (1252),
  `\mac` (10000), `\pc` (437), `\pca` (850). Se vacía lo pendiente con la
  página anterior antes de cambiar, y la página se restaura al cerrar el
  grupo.
- Los bytes `\'hh` consecutivos se acumulan y se decodifican juntos con
  `Encoding.GetString` de la página vigente: single-byte y multibyte
  (p. ej. cp932) correctos, sin asignación por byte. Los escapes rotos por
  un salto de línea crudo no se parten (el `\r\n` del archivo no vacía).
- Página desconocida/no disponible: degradación a Latin-1 en caché, sin
  lanzar (el documento dañado conserva texto legible; nunca se inventan
  caracteres, nunca U+FFFD introducido por el importador).
- `DocumentImporter` lee el RTF en bytes: UTF-8 estricto si es válido
  (generadores que escriben literal UTF-8), Latin-1 sin pérdida si no
  (bytes de la página declarada, que el extractor reinyecta como bytes).
  BOM UTF-8 descartado.
- `\cell`→tab, `\row`/`\page`→párrafo, `\~\{\_\-\}` con su significado,
  destinos añadidos (`headerl…`, `fldinst`, `objdata`),
  `\bullet/\lquote/\rquote/\ldblquote/\rdblquote`, tolerancia a llaves
  desbalanceadas (ya existía), escapes hex dañados descartados sin emitir
  comilla, y números fuera de rango tratados como sin valor.
- Presupuesto de importación intacto: todo sigue pasando por
  `BudgetStringBuilder`; la acumulación de bytes está acotada por la propia
  salida (se vacía en cada carácter no pendiente).

**Audio.**
- Nuevo `PositionedStreamReader` en `Lector.Core.Audio`: semántica
  `ReadAt` completa (validación, bucle hasta llenar o EOF, -1 en EOF/posición
  inválida, no-buscable solo secuencial y sin consumir ante posición
  inatendible, seek+read bajo lock, propiedad del stream opcional). Es
  lógica pura de núcleo: probada sin plataforma.
- `AndroidAudioOutput.StreamMediaDataSource` delega en él y nunca propaga
  excepciones al callback nativo (devuelve -1). En `PlayAsync`, un stream no
  buscable se materializa en copia propia acotada antes de entregarse al
  reproductor (el llamador conserva su stream); si `SetDataSource` falla,
  la copia se libera.
- `IsPlaying`/`Position`/`Duration` de Android no lanzan en Idle/Error;
  `ResumeAsync` solo retira la marca de pausa tras confirmar el sonido.
- Windows: la copia de `CopyAsync` se libera ante cualquier fallo de la
  copia; `_ended` se asigna con `Interlocked.Exchange`.
- Sin cambios en el núcleo de reproducción: la continuidad (cola acotada,
  prefetch mientras suena, orden, sin duplicados/pérdidas, pausa diferida
  vs. real) ya estaba implementada y cubierta por las pruebas previas.

**Idioma.**
- `ReadingPreferences.SourceFileName/ProgrammingLanguage` (opcionales) →
  `ReadingRequestFactory` → `CodeReadingOptions.FileName/Language`.
- `MainViewModel`: guarda título y contenido importados; la extensión solo
  se usa mientras el texto no se haya editado.
- CLI: `ReadFileAsync` propaga el título; nueva opción `--lenguaje <id>`
  (`--language`) en `CliState`/`CliCommandLine` + ayuda.

## 3. Archivos modificados / nuevos

Modificados: `RtfTextExtractor.cs`, `DocumentImporter.cs`,
`AndroidAudioOutput.cs`, `WindowsAudioOutput.cs`, `ReadingRequestFactory.cs`,
`MainViewModel.cs`, `Program.cs` (CLI), `CliCommandLine.cs`, `CliState.cs`,
y los tres proyectos de pruebas existentes (2+2 casos nuevos en Core/CLI;
las RTF van en archivo nuevo).

Nuevos:
- `src/Lector.Core/Audio/PositionedStreamReader.cs`
- `tests/Lector.Infrastructure.Tests/RtfTextExtractorTests.cs` (25 casos)
- `tests/Lector.Core.Tests/PositionedStreamReaderTests.cs` (13 casos
  contando teorías: parciales, EOF, no buscable sin consumir, concurrencia,
  propiedad/disposición)
- Este informe.

## 4. Pruebas ejecutadas y resultados reales

### Suites completas (ejecutadas tras todos los fixes, 2026-12-08/09)

| Suite | Resultado |
|---|---|
| `Lector.Core.Tests` | ✅ **423/423** |
| `Lector.Infrastructure.Tests` | ✅ **128/128** |
| `Lector.Cli.Tests` | ✅ **23/23** |
| **Total** | ✅ **574/574** |

Pruebas nuevas en esta sesión: RTF 39 casos en total en
`RtfTextExtractorTests` (25 iniciales + 14 de la revisión cruzada:
`\bin`, `\<CRLF>`, `\*\shptext`, `\upr`/`\ud`, anidamiento profundo,
50.000 `\par`, UTF-8 literal no reinterpretado, surrogado solitario,
desborde de `\u`, `\uc0`, tablas de archivo/revisión, celdas/secciones
anidadas y discriminantes de página en la ruta de bytes), lector
posicionado 13 casos en `PositionedStreamReaderTests`, 17 casos en
`CodeReadingSubagentFixTests` (HTML mixto, defaults, genéricos, ternario,
Literal, incrementos, SQL, punteros, doc-comments, docstrings, segunda
pasada y lenguaje forzado), 3 en la fábrica de peticiones y 3 en la CLI.

Durante el desarrollo cada bloque se verificó además por separado antes
de integrar (RTF: 69/70 con un fallo en el propio test —«\parfin» como una
sola palabra de control— corregido y reverificado 1/1; Core filtrado
33/33; CLI 22/22 antes del último caso).

### `scripts/verificar.ps1`

La puerta completa se lanzó dos veces y **el servidor canceló ambas
ejecuciones a mitad** (reinicios del entorno, 2026-12-08 por la noche):
no se declara como superada. La evidencia real obtenida de esas dos
corridas, hasta el corte, es:

- Restauración en modo bloqueado (`--locked-mode`) de los 7 proyectos:
  correcta en ambas corridas.
- Compilaciones con `-warnaserror`: Shared, Core, Infrastructure y CLI,
  **0 advertencias y 0 errores** en ambas corridas; `Lector.App`
  (Windows) **0/0** en la segunda corrida; el ensamblado
  `net10.0-android` de la app llegó a compilar en esa corrida antes del
  corte (empaquetado APK incompleto).
- Las suites completas y los guardas de capas de `verificar.ps1` no
  llegaron a ejecutarse dentro de la puerta en ninguna de las dos
  corridas; en su lugar se ejecutaron las tres suites completas por
  separado (tabla de arriba, tras los fixes) y los guardas de capas se
  revisaron por código (ver §5).

### Formateador

`dotnet format --verify-no-changes` sobre los archivos tocados: limpio en
Infrastructure, en las pruebas nuevas y en las zonas editadas de Core/CLI.
Quedan avisos WHITESPACE **preexistentes** en zonas no tocadas
(`Program.cs` líneas ~152–261, un test anterior de `CliCommandLineTests`
y los diccionarios compactos de `ExpressionNarrator`/`Lexer`); no se
reformatearon archivos enteros para no meter ruido ajeno al cambio.

## 5. Compatibilidad comprobada

- Compilación verificada tras todos los fixes: `net10.0`
  (Shared/Core/Infrastructure/CLI y las tres suites) y
  `net10.0-windows10.0.19041.0` (**app Windows 0 advertencias, 0 errores**
  con `-warnaserror`, ejecución independiente posterior a los fixes) y
  `net10.0-android` (**app Android 0/0** tras limpiar el `bin/obj`
  corrupto que dejaron los builds cancelados por los reinicios — fallaba
  leyendo el manifiesto generado con 0x00, no por el código—).
- Páginas de códigos en tiempo de ejecución: verificadas en Windows
  (cp1252/1250/437/850/10000/932 y degradación Latin-1 por las pruebas
  RTF). En Android el tipo `CodePagesEncodingProvider` ya era referenciado
  por la app (ruta TXT) y el ensamblado Android compiló, pero **no hay
  evidencia en dispositivo** de que cada página se resuelva allí.
- Los demás formatos (TXT/DOCX/EPUB/PDF) siguen cubiertos por sus suites
  dentro de los 128/128 de Infrastructure.

### 3bis. Segunda ronda: revisión cruzada con subagentes

Cuatro revisiones independientes (RTF, audio, motor de código y
capas/integración) encontraron defectos adicionales, corregidos con
pruebas de regresión. Archivos de esta ronda (además de los de §3):
`Lexer.cs`, `ExpressionNarrator.cs`, `StatementNarrator.cs`,
`CodeStructureParser.cs`, `SpeechPlaybackEngine.cs`,
`DirectSpeechPlaybackEngine.cs`, `WavFormatInspector.cs`,
`TempAudioFileStream.cs`, `ReadingCoordinator.cs`, `VoiceManager.cs`,
`AndroidSpeechSynthesizer.cs`, `MauiSpeechEngine.cs` y las pruebas
`CodeReadingSubagentFixTests.cs` (nuevas).

- **RTF**: `Normalize` era cuadrático con miles de `\par` (reescrito en un
  recorrido); `SkipFallback` tragaba llaves y contaba mal los control
  words (reescrito según la spec, con `\binN` como unidad); `\<CRLF>` no
  equivalía a `\par`; `\binN` no existía (una llave binaria podía romper
  un grupo visible); los literales UTF-8 se reinterpretaban como bytes de
  la página declarada (ruta separada UTF-8/Latin-1 en el importador);
  `\*\shptext` y `\upr`/`\ud` perdían texto (ahora legibles); la pila de
  grupos sin tope (máx. 512 + contador de desborde); destinos
  `filetbl/revtbl/liststyles/datastore` y saltos
  `\sect/\column/\nestcell/\nestrow` sin mapear; `\uN` desbordado no
  saltaba su reserva; surrogados solitarios ahora son U+FFFD.
- **Audio**: marca de pausa de Windows liberada antes de `Play()` (un
  reintento tras fallo creía que sonaba); getters de Windows sin proteger
  tras `Dispose`; doble lectura de `_player` en `IsPlaying` de Android;
  `CleanupStale` sin envolver la enumeración; `WavFormatInspector` lanzaba
  si el stream llegaba cerrado; `DisposeAsync` no idempotentes en ambos
  motores; el motor directo cancelaba un CTS ya liberado en una carrera y
  abría la compuerta de pausa de otra generación; un Play vacío dejaba
  estado obsoleto (ahora `Idle`); `_segments` retenido hasta el siguiente
  Play (limpiado al detener); revalidación de generación antes de tocar la
  salida en pausa/reanudación; huérfanos de síntesis Android retirados
  aunque el nativo siguiera escribiendo; liberaciones del semáforo de
  síntesis protegidas ante dispose concurrente; carga de locales de
  `MauiSpeechEngine` sin sincronizar (ahora con semáforo); persistencia de
  la voz seleccionada fuera de la compuerta del motor (ahora dentro).
- **Código**: `--texto` no forzaba texto plano y `--lenguaje` solo no
  forzaba código (indicador `ForceText`, forzado por idioma en el
  coordinador y por `IsCode` al importar en CLI); el HTML mixto perdía
  texto tras la primera etiqueta anidada y sin cierre; los valores por
  defecto de parámetros y la desestructuración desaparecían; genéricos en
  expresiones se oían como comparaciones; el ternario perdía la
  alternativa; `Literal` no nombraba los compuestos (`+=`, `**`, `<<`…);
  `i++` ignoraba Literal/excepciones; la segunda pasada reaplicaba
  excepciones de símbolos sobre contenido de cadenas; los punteros C++
  se anunciaban sin «puntero»; los doc-comments `///` salían con basura
  XML; SQL `<>` se partía en «menor que mayor que» y las comillas dobladas
  no se colapsaban; un docstring suelto se oía como «Código:»; la fábrica
  no copiaba `SymbolMode` a `CodeOptions`; importar un documento
  sobrescribía (y persistía) la preferencia de modo código del usuario.

No corregidos (documentados como limitación, sin cambio de conducta):
sonda de voz de `VoiceManager` frente a una lectura que empiece durante
la carga de voces (la app ya evita el camino inverso), serialización
completa de pausa/reanudación con la compuerta de sesión (riesgo de
interbloqueo con suscriptores; mitigado con revalidación), rutas laterales
de narración que no pasan por `NarrateTokens` en `Literal`/`Verbatim`,
miembros de `enum` como fallback, Roslyn (ADR-0002) y la medición en
dispositivo.

## 6. Limitaciones pendientes y riesgos residuales

- Sin medición en dispositivo: silencios reales entre fragmentos Android/
  Windows, pausas a mitad de fragmento y el comportamiento de
  `MediaDataSource` con el lector posicionado siguen sin evidencia física.
  La ruta habitual de Android (temporal WAV del sintetizador) ni siquiera
  pasa por `ReadAt`; esta ruta es defensa para streams en memoria ajenos.
- Un RTF que mezcle UTF-8 literal con una página declarada distinta de
  cp1252 es no conforme en ambas lecturas posibles; se degrada sin lanzar,
  pero los caracteres latin-1 literales se interpretan según la página.
- `\fcharsetN` por fuente (fonttbl) no se aplica: solo la página global del
  documento. Los RTF que cambian de juego por fuente son raros y el texto
  `\'hh` habitual lleva `\uN` paralelo.
- Notas al pie se siguen leyendo en línea (comportamiento previo conservado
  a propósito: es contenido).
- La app sigue sin selector visual de lenguaje de programación; el núcleo
  y la CLI ya lo aceptan (`--lenguaje` / `ProgrammingLanguage`).
- Roslyn no adoptado (decisión ADR-0002, sin cambios).
