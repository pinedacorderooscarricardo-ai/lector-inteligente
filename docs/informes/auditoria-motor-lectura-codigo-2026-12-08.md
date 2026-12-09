# Auditoría, corrección y mejora del motor de lectura de código — 2026-12-08

Alcance: `src/Lector.Core/CodeAnalysis/`, segmentación y reproducción continua
(`Speech/`, `Reading/`), símbolos, detección de lenguaje, ViewModel de la app y
pruebas automatizadas. Método: auditoría con cuatro subagentes en paralelo
(código, audio, tests e integración) + revisión directa del motor. Se conservó
el trabajo previo sin commitear que había en el árbol (lo traía la sesión) tras
verificarlo prueba a prueba; tres regresiones suyas se corrigieron.

## 1. Problemas encontrados

### Análisis de código (CodeAnalysis)

| # | Problema | Evidencia |
|---|---|---|
| A1 | CSS `@media` se clasificaba como decorador; SQL `WITH…CTE` como `with` — regresiones del diff previo | `CodeStructureParser`: decorador antes que CSS; rama `with` antes que `TrySql` |
| A2 | Cadenas interpoladas se cerraban en comillas anidadas (`$"{d["k"]}"`, plantillas JS, f-strings) | `Lexer.ReadString` sin pila de interpolación |
| A3 | Cadenas raw de C# con run de 3+ comillas mal cerradas; multilínea JS en comillas simples/dobles (inválidas) tragaba código | `ReadString`: cierre fijo de 3; `MultiLineQuotes` global |
| A4 | SQL sin escape `''`; números `1_000_000` / `1'000'000` partidos; faltaban `&&=`/`||=`; `>>` rompía genéricos anidados | lexer + parser |
| A5 | Regex JS tras salto de línea no se reconocía; tras `++` sí (falso positivo) | `IsRegexStart` no ignoraba saltos de línea |
| A6 | HTML en una línea (`<div><p>Hola</p></div>`) perdía etiquetas interiores; objetos multilínea se fragmentaban por línea | splitter genérico sin modo markup ni conciencia de literales |
| A7 | Llave de Allman (`{\n`) trataba el cuerpo como literal y lo agrupaba todo; clase con modificadores (`public class`) tampoco abría bloque | `IsBlockHeader` solo miraba el primer token |
| A8 | `elif` perdía el primer token de su condición («si igual a 0») | `conditionStart=2` fijo en la rama elif/elseif |
| A9 | Asignación buscada a cualquier profundidad (`foo(x = 5)` → destino `foo(x`); asignación múltiple y declaradores múltiples inventaban variables/tipos | `TryAssignment` sin `DepthAt`; `TryVariable` admitía comas como «tipo» |
| A10 | Parámetros: coma de genérico separaba (`Dictionary<string,int>` = 2 parámetros); `(void)` se narraba; nombres reservados se perdían; exceso con «…» impronunciable | `SplitParts` sin ángulo; `LastIdentifier` solo `Identifier` |
| A11 | Imports pegados sin espacios (`collections.abcimportOrderedDict`); bases de clase invisibles; decorador/atributo en la misma línea que la declaración se perdía | `Join` de concatenación; `TryClass` solo nombre; `TryDecorator/TryAttribute` de línea propia |
| A12 | Cuerpos inline de un solo nivel (`if (a) if (b) uno();` perdía `uno()`); `do` sin cuerpo | extracción inline no recursiva |
| A13 | `SymbolMode.Literal` ignorado en código (operadores, delimitadores, cadenas y asignación); `Omit` sin distinción | `ExpressionNarrator` solo distinguía `Verbatim` |
| A14 | Narración: tipos «entera» tras «devuelve»; `std::string` con `::`; SQL sin comas («nombre edad»); atributos HTML «class igual a caja»; contenido HTML tokenizado como código; `??` sin conector; `await` sin nombre con hueco; `return;` «devuelve .» | `StatementNarrator`/`ExpressionNarrator` |
| A15 | Modo técnico: comentarios aislados desaparecían; `Statements[].Natural` no reflejaba lo oído; palabras clave traducidas en lectura técnica | `CodeReadingEngine.SelectNarration` |
| A16 | Detección: fragmento C# `=>` detectado como JS; `${}` como bash; `SELECT 1`, `DROP TABLE`, `.a{}`, `[1,2,3]` sin detectar; alias (`C#`, `py`) sin normalizar; `CanAnalyze` nunca consultado; un especialista que lanzaba excepción bloqueaba la lectura | `LanguageDetector`, `CodeReadingEngine` |
| A17 | Notas de proceso siempre en español; aviso de anidamiento consumido por instrucciones vacías | `CodeReadingEngine` |
| A18 | Segunda pasada por `TextProcessor` reinterpretaba símbolos ya resueltos (el `+` de `"http://x/a+b"` se oía «más») | `ReadingCoordinator` |

### Continuidad de audio (Speech/Reading)

| # | Problema | Evidencia |
|---|---|---|
| S1 | `PrefetchFragments` ignorado por el controlador adaptativo (siempre arrancaba en 2) | `SpeechPlaybackEngine` construía `AdaptivePrefetchController(2,1,8)` y `Reset()` sin semilla |
| S2 | Segmentador cortaba a mitad de oración/cláusula al llenar el límite y podía partir pares surrogados | `Pack` aplanaba niveles; `Substring` en UTF-16 |
| S3 | Estado `Buffering` inalcanzable en el consumidor (condición imposible tras `WaitToReadAsync`) | `SpeechPlaybackEngine.ConsumeAsync` |
| S4 | Métricas contaban síntesis fallidas como sintetizadas | registro antes del chequeo de nulo |
| S5 | `DirectSpeechPlaybackEngine`: sin limpieza si `SetRate` lanzaba (estado atascado en `Initializing`, CTS fugado); al terminar no liberaba worker/CTS; Play y Stop con compuertas distintas (un Stop podía perderse en el arranque) | DSPE |
| S6 | Reintentar `SpeakAsync` tras fallo parcial repetía en voz alta lo ya oído; al agotar reintentos abortaba toda la lectura restante | DSPE (3 intentos + `break`) |
| S7 | Pausa/Reanudar del motor con búfer capturaban la generación tras el `await`: un Stop+Play intermedio podía liberar la pausa ajena | SPE |
| S8 | Inspector WAV: una `IOException` al leer la cabecera abortaba la reproducción | `WavFormatInspector` |
| S9 | Sin negociación de límite de longitud del proveedor; validación `Rate/Volume/Pitch` a mitad del pipeline | `ISpeechEngine`, SPE |

### Integración App/CLI

| # | Problema | Evidencia |
|---|---|---|
| I1 | Los selectores `SymbolMode/EmojiMode/NumberMode/CodeReadingMode/ReadingCulture` no persistían (cada reinicio volvía a valores por defecto) | `MainViewModel` (corregido) |
| I2 | Sin selector de lenguaje de programación ni `--lenguaje`; el nombre de archivo importado se descarta (la evidencia por extensión no llega) | `MainViewModel`, `Program.cs` CLI, `ReadingRequestFactory` (pendiente, ver §11) |
| I3 | El motor directo (CLI/SAPI) no pregenera: cada fragmento espera a que termine el anterior (documentado como limitación de ese host) | DSPE — misma situación inherente en S6 |

## 2. Causas técnicas

- El parser/lexer manual crecía por casos especiales sin una pasada de
  auditoría cruzada lenguaje × construcción: varias regresiones venían de
  ramificaciones nuevas (decorador antes que CSS, `with` antes que SQL,
  `literalBraces` suprimiendo cortes Allman).
- La narración duplicaba decisiones de modo de símbolos en tres sitios
  (operadores, delimitadores, palabra de asignación) y solo una distinguió
  `Verbatim`, dejando `Literal` sin rama.
- La reproducción tenía dos implementaciones completas (con búfer y directa);
  las correcciones de ciclo de vida se habían aplicado solo a la primera.
- Las pruebas de cobertura eran en parte circulares (esperado calculado con
  el propio segmentador) y el `NarrationProbeTests` no tenía ningún `Assert`.

## 3. Archivos modificados

- `src/Lector.Core/CodeAnalysis/Lexer.cs` — interpolación anidada, run raw,
  multilínea solo backtick/verbatim/triple, `''` SQL, separadores en números,
  operadores `&&=/||=`, regex tras salto de línea/`++`, splitter: literales
  multilínea, markup en una línea, splitter SQL `BEGIN…END`/`GO`, CSS
  anidado, `IsBlockHeader` con modificadores y `namespace`.
- `src/Lector.Core/CodeAnalysis/CodeStructureParser.cs` — A8 (`elif`), A9,
  A10, A11 (imports, bases, decorador/atributo en línea), A12 (recursión
  inline + `do`), A1 (`with` CTE, decorador ≠ CSS), contenedores Allman,
  `pendingBlock` que caduca, `css-declaration`, genéricos `>>`, `[angleAware]`,
  retorno final C++ y restricción `where…new()`.
- `src/Lector.Core/CodeAnalysis/StatementNarrator.cs` — casos
  `namespace/with/new/css-declaration`, bases de clase, tipos nominales y
  estilo de identificador en tipos/parámetros, `Literal`/excepciones en la
  palabra de asignación, SQL con comas y estilo del usuario, contenido HTML
  como texto, atributos naturales, `await`/`return` vacíos, inglés sin
  «de tipo» fijo.
- `src/Lector.Core/CodeAnalysis/ExpressionNarrator.cs` — `Literal` real
  (operadores simples y compuestos, delimitadores, cadenas), coma como pausa,
  keywords en Verbatim sin traducir, `??`/`::` con lectura natural, acrónimos,
  regex narrada sin banderas pegadas, escapes extendidos (`\b\f\v\a\e`,
  `\UXXXXXXXX`, `\u{…}`), comilla doblada verbatim e interpolación narrada.
- `src/Lector.Core/CodeAnalysis/LanguageDetector.cs` — `NormalizeLanguageId`
  (único punto de normalización), patrones JS/Bash acotados, SQL/CSS/JSON
  fragmentarios, fuera el refuerzo Java `.add/.size/.equals`.
- `src/Lector.Core/CodeAnalysis/LanguageDetection.cs` — `DetectionSource.Forced`.
- `src/Lector.Core/CodeAnalysis/CodeReadingEngine.cs` — analizadores por
  `CanAnalyze` + constructor por colección + alias normalizados, degradación
  ante especialista que falla (`CODE_ANALYZER_FAILED`), detección forzada
  coherente, notas localizadas, modo técnico reflejado en `Statements`,
  comentario técnico visible, profundidad solo de instrucciones emitidas.
- `src/Lector.Core/CodeAnalysis/GenericCodeAnalyzer.cs` — normalización del
  idioma forzado.
- `src/Lector.Core/Speech/LinguisticSegmenter.cs` — corte preferente en
  límite de oración/cláusula ≥60 % y sin partir surrogados.
- `src/Lector.Core/Speech/SpeechPlaybackEngine.cs` — semilla de prefetch desde
  la petición, límite efectivo por proveedor, validación previa, métricas
  solo con audio real, `Buffering` alcanzable, generación capturada al entrar
  en pausa/reanudar.
- `src/Lector.Core/Speech/DirectSpeechPlaybackEngine.cs` — una compuerta de
  ciclo de vida, limpieza ante fallo de configuración, liberación
  worker/CTS al terminar, un intento por fragmento y continuar con el
  siguiente (estado final `Failed` honesto).
- `src/Lector.Core/Speech/AdaptivePrefetchController.cs` — `Reset(int)`.
- `src/Lector.Core/Audio/WavFormatInspector.cs` — `IOException` → `false`.
- `src/Lector.Core/Abstractions/SpeechInterfaces.cs`—
  `ISpeechEngine.MaxUtteranceLength` (miembro por defecto, sin límite extra).
- `src/Lector.Core/Reading/ReadingCoordinator.cs` — la segunda pasada conserva
  símbolos (`Verbatim`) para no reinterpretar lo ya narrado.
- `src/Lector.App/ViewModels/MainViewModel.cs` — persistencia y carga validada
  de los cinco selectores (I1).
- `docs/arquitectura/ADR-0002-analisis-de-codigo.md` — reevaluación de Roslyn.
- `docs/estado-de-etapas.md`, `README.md` — evidencia y limitaciones al día.

Además se conserva y verifica el trabajo previo sin commitear sobre
`CodeAnalysis/` (splitters SQL/CSS/markup, propiedades, `await/new/increment`,
detección JS/Java), corrigiendo sus tres regresiones (A1 y la redacción de
`i--`, ahora «Decrementa i en uno» con su aserción actualizada).

## 4. Archivos nuevos

- `tests/Lector.Core.Tests/CodeNarrationCoverageTests.cs` — 59 pruebas
  asertadas (sustituye al probe sin asserts, eliminado):
  `CodeNarrationCoverageTests` (clases con varios métodos, else/elif/while/
  switch, comentarios de bloque, SQL multilínea/procedimientos/GO, HTML
  multilínea y anidado en una línea, C/C++/Java/TS/CSS, genéricos, `where`,
  retorno final C++, decoradores en línea, objetos multilínea, interpolación
  y raw, regex, separadores numéricos, `Literal`/`Omit`, técnico, alias
  forzados, especialista y su degradación, segunda pasada real) y
  `SpeechContinuityFixTests` (segmentador por oraciones y surrogados, semilla
  de prefetch, motor directo sin re-hablar, inspector WAV).
- Este informe.

## 5. Arquitectura resultante

Sin cambios de capas ni dependencias nuevas. `Lector.Core` sigue sin
referencias a plataforma/TTS concreto; `CodeAnalysis` no conoce `Speech`.
Texto y código convergen en un único `SpokenText` + `ISpeechPlaybackEngine`
(`ReadingCoordinator`); la lectura de código prepara su narración y la segunda
pasada ya no reinterpretará símbolos. La extensibilidad por lenguaje queda
así: idioma canónico único (`NormalizeLanguageId`) → perfil de lexer →
span splitter por familia (genérico/SQL/CSS/markup) → clasificador
estructural → narrador por `Kind`; un analizador especializado se registra
con `RegisterAnalyzer` o por constructor enumerable, se consulta con
`CanAnalyze` y, si falla, el motor degrada al genérico con nota.

## 6. Mejoras en el análisis del código

Las de la tabla §1 (A1–A17), en síntesis: lexer con interpolación y raw
correctos y recuperación tras comillas sin cerrar; splitter consciente de
literales, bloques Allman y markup; parser con asignación a profundidad
cero, declaradores seguros, parámetros con genéricos, `(void)` vacío,
imports legibles, bases de clase, decoradores/atributos en línea, cuerpos
inline recursivos y `do`; detección fragmentaria SQL/CSS/JSON y patrones
acotados JS/Bash/Java; alias de lenguaje normalizados en todo el pipeline.

Soporte por lenguaje (reconocimiento básico/estructural, **no** completo):
C# (clases con bases, métodos y genéricos, propiedades con llaves y cuerpo
de expresión, `await`, atributos, raw e interpoladas), Python (def/class con
bases, decoradores, triples, `with`, elif), Java (clase, `main`, llamadas),
JavaScript/TypeScript (flechas, regex vs división, plantillas, interfaces y
tipos con opcional), C/C++ (`#include`/directivas, retorno final, `where` no
aplica), HTML/XML (atributos naturales, anidado en una línea), CSS
(selectores, declaraciones, at-rules anidadas, `@font-face`), SQL
(multilínea con comas, CTE, `BEGIN…END`, `GO`).

## 7. Mejoras en la narración

Ejemplo corregido:

```csharp
public int Sumar(int a, int b) { return a + b; }
```

se oye: «Función Sumar con parámetros a y b, que devuelve entero. Devuelve
el valor de a más b.» Tipos en forma nominal también tras «de tipo»; sin
símbolos ambiguos (`std string`); listas con su coma-pausa; atributos HTML
«clase caja, identificador principal»; interpolaciones narradas como
expresiones; regex como «expresión regular … con banderas …». No se inventa
significado: lo no reconocido cae a lectura literal controlada
(`Código: …`, `WasFallback`) y las asignaciones múltiples/declaradores
múltiples no se disfrazan de variable única. Los tipos de los parámetros no
se listan (solo nombres): mejora futura, no invención.

Modo de símbolos (interruptor existente respetado en código): `Interpret`
frases naturales; `Literal` nombre del símbolo («signo de más»); `Omit`
delimitadores mudos pero operadores siempre con significado («distinto
de»); `Verbatim` (interruptor desactivado) caracteres y nombres de
delimitador para que el TTS los pronuncie; excepciones del usuario mandan
en todas las rutas, incluida la palabra de asignación. El modo técnico
sigue siendo literal por definición (fuerza `Verbatim` internamente).

## 8. Mejoras en la continuidad del audio

Sin `Task.Delay` entre fragmentos (ya era así) y ahora: prefetch sembrado
desde `PlaybackRequest.PrefetchFragments`; segmentación que prefiere cerrar
en oración/cláusula antes que a mitad de frase y nunca parte palabras ni
surrogados salvo palabra mayor que el límite (trozos pegados sin espacio);
`Buffering` real cuando la cola se vacía; métricas sin síntesis fantasma;
validación de velocidad/volumen/tono antes de abrir sesión; límite efectivo
`min(petición, MaxUtteranceLength del proveedor)`. En el motor directo (CLI):
un intento por fragmento —nada de re-hablar lo ya oído—, se salta al fragmento
fallido y se termina en `Failed`, no en un falso `Completed`; arranque y
parada comparten compuerta (un Stop ya no puede perderse) y la sesión libera
worker/CTS al terminar. Siguen sin medirse silencios reales en dispositivo:
la pregeneración y el pre-prepare de salida son de núcleo; el handoff
gapless nativo por plataforma queda pendiente (§12).

## 9. Pruebas ejecutadas

Ver §10 para el resultado global de la verificación. Nuevas: 59 pruebas
asertadas (§4) que cubren métodos simples y múltiples, funciones anidadas,
condicionales/`else`/`elif`, bucles/while/switch, expresiones complejas,
cadenas con símbolos e interpolación, comentarios de línea y bloque, código
incompleto (llave, cadena, clase truncada) y con errores (reserva sin
inventar), identificadores largos y acrónimos, operadores compuestos,
Unicode en código, cambio texto↔código por coordinador con el
`TextProcessor` real, y reproducción: corte por oración, surrogados,
prefetch sembrado, fragmento directo fallido sin reintentos ni pérdida del
resto, inspector WAV ante `IOException`.

## 10. Resultados de compilación

Ejecutado el 2026-12-08 con .NET SDK 10.0.404 (`global.json`):

- `scripts/verificar.ps1`: compilaciones de Shared, Core, Infrastructure y
  CLI con **0 errores y 0 advertencias**, y `Lector.App` para Windows
  (`-warnaserror`) también 0/0. El entorno se reinició durante la compilación
  de Android (quedaba el empaquetado), así que ese paso y las pruebas se
  reejecutaron por separado (abajo), con el mismo resultado.
- `dotnet build src/Lector.App -f net10.0-android -c Debug -warnaserror`:
  **correcta, 0 advertencias, 0 errores** (JDK 17 y Android SDK del perfil,
  mismo entorno que fija `verificar.ps1`).
- Pruebas (sin ejecutarlas en paralelo contra el mismo árbol):
  - `Lector.Core.Tests`: **391/391** ✅ (332 previas −1 probe sin asserts
    sustituido por 59 pruebas asertadas nuevas y ajustes de expectativas).
  - `Lector.Infrastructure.Tests`: **89/89** ✅ en la segunda ejecución
    completa. La primera dio 88/89: `Store_SupportsConcurrentReadsAndWrites`
    falló con `SQLite Error 5: 'database is locked'` bajo carga; aislada
    pasó (9 s) y la repetición completa también. Es el fallo intermitente ya
    documentado en `docs/estado-de-etapas.md`; esta auditoría no tocó
    Infrastructure ni `LocalStore`.
  - `Lector.Cli.Tests`: **20/20** ✅.
  - **Total: 500/500.**
- Sin dispositivo/emulador conectado: las pruebas de audio reales (huecos
  entre fragmentos, pausa en dispositivo) siguen pendientes, como constaba.

## 11. Limitaciones pendientes

- **Roslyn no adoptado** (decisión documentada en ADR-0002): C# sigue con el
  lexer/parser propio reforzado. `record` posicional, patrones y consultas
  complejas se narran de forma aproximada o con reserva.
- **Hosts sin selector de lenguaje**: el núcleo acepta `Language`/`FileName`
  forzados y normalizados, pero ni la app ni la CLI los exponen, y el nombre
  del archivo importado no se propaga como evidencia de extensión (I2).
- **Procedimientos SQL y HTML `<script>`/`<style>`**: el cuerpo de
  `BEGIN…END` ya no se fragmenta, pero su contenido se narra plano; el
  contenido de script/style se lee como texto.
- **Bash**: el anidamiento es por indentación; los bloques por palabras
  clave (`then/fi`) no forman niveles.
- **Tipos de parámetros** no anunciados (solo nombres).
- **Motor directo sin pregeneración** en CLI/SAPI (I3) y **sin medición en
  dispositivo** de silencios entre fragmentos en ninguna plataforma.
- Etiquetado offline de voces de Windows/SAPI por heurística (informe de
  integración, F6): no se tocó en esta auditoría del motor de lectura; el
  filtro de la app sigue apoyándose en la verificación por síntesis real.

## 12. Riesgos que todavía existen

- **Heurísticas de detección** sobre texto crudo: patrones dentro de
  cadenas/comentarios pueden sesgar el idioma en fragmentos ambiguos; la
  nota `CODE_AMBIGUOUS` y la confianza lo hacen visible, y forzar idioma
  siempre es posible.
- **Regex JS** sigue siendo heurística contextual (p. ej. tras `)` de control
  puede confundir división/regex en casos raros).
- **Interpolación**: las llaves de formato complejas de C# (alineación,
  `:formato`) se narran como parte de la expresión del agujero, sin
  interpretación de formato.
- **Doble pasada de texto en modo código**: números y emojis del contenido
  narrado aún se reprocesan (los símbolos ya no); una cadena con dígitos
  «2024-01-01» puede oírse con números convertidos.
- **Plataformas**: la evidencia es de compilación y pruebas con simuladores;
  el audio real (huecos, pausa a mitad de fragmento en Android/Windows)
  sigue sin verificarse en dispositivo, como ya constaba.
