# Refactorización del analizador de código — mitad LEXER / DETECTOR / PARSERS (PROMPT 4)

Informe parcial del agente dueño de lexer, detector y parsers. El informe
principal `refactor-analizador-codigo.md` no se ha tocado (otro agente).

**Regla aplicada:** se preserva exactamente el comportamiento funcional
existente salvo corrección demostrada con prueba ejecutada antes del cambio.
No se reconstruyó nada desde cero, no se sustituyó ningún parser por regex
generales (las regex del detector ya existían y no cambiaron), no se ejecuta
código importado, no se eliminó ningún lenguaje ni regla de pronunciación,
sin dependencias nuevas y sin red (offline intacto).

Archivos ajenos NO tocados: `StatementNarrator.cs`, `ExpressionNarrator.cs`,
`CodeVocabulary.cs`, `CommentTextNormalizer.cs` y `TypeSyntax.cs` (este último
no está en mi propiedad). Sin cambios en contratos de narración:
`ParsedStatement` conserva su forma exacta y los narradores recibieron los
mismos datos que antes.

---

## 1. Problemas encontrados (con evidencia previa al cambio)

Se ejecutaron probes temporales (archivo de tests creado solo para medir y
borrado después) contra el código sin modificar:

1. **Alias de idioma sin normalizar en el lexer.** `SourceLexer.Tokenize`
   comparaba `languageId == "csharp"` en crudo para `@identificador`.
   - `csharp` → `Identifier:@miVariable`
   - `C#`, `cs`, `CSharp` → `Other:@` + `Identifier:miVariable` (roto)
   Contradice el contrato documentado de `NormalizeLanguageId` («único punto
   de normalización; lexer y parser comparan contra ids canónicos»).
2. **Parsers que lanzan con tokens vacíos** (`ArgumentOutOfRangeException`):
   `ControlFlowParser` (7 probes: ControlFlow, ExpressionStatement, Sql,
   Markup, CSS, Decorator, Attribute) accedían a `tokens[0]` sin guarda.
   `CodeStructureParser.Classify` ya filtraba vacíos en el flujo normal, así
   que era un contrato frágil para cualquier otro llamador interno.
3. **`DeclarationParser.TryAssignment` cuadrático.** Por cada candidato
   llamaba a `TokenSpan.DepthAt(tokens, i)` (O(i)). Medido aislado con
   asignaciones solo anidadas `f(x = 1, x = 1, …)` (bajo carga paralela de
   otros agentes, artefactos aislados, Debug):
   n=2000 → **7800 ms**; n=4000 → 9104 ms; n=8000 → 58979 ms; n=16000 →
   **140759 ms**. La rama solo se dispara con operadores de asignación
   (con `+` el cortocircuito no llama a `DepthAt`).
4. **Decisión SQL `WITH` duplicada.** `ControlFlowParser` reimplementaba
   (CTE / sentencia directa) exactamente la misma lógica que
   `SqlStatementParser.TrySql`, con la misma construcción del resultado.
   Como `Classify` prueba control-flow antes que SQL, la rama `with` de
   `SqlStatementParser` era inalcanzable por esa vía: dos fuentes para una
   decisión.
5. **Diccionarios de palabras repetidos.** El lexer tenía su literal de
   reservadas y `LanguageDetector` repetía diez conjuntos por familia con
   solape casi total. Además el detector redefinía la regla de «qué es una
   palabra» (`IsWordStart`/`IsWordPart`) idéntica a la del lexer.
6. **Cortes repetidos.** El patrón `Slice(...).TakeWhile(!terminador)` se
   repetía en 10+ sitios de `DeclarationParser`/`ControlFlowParser`, y el
   escaneo de `:` a nivel superior de `TryInlineSuite` reimplementaba a mano
   la noción de profundidad de `TokenSpan`.
7. **Documentación del detector:** dos `<summary>` apilados antes de
   `NormalizeLanguageId` (el primero describía en realidad a `Detect`).

Comportamientos verificados y **preservados tal cual** (sin cambio):
la confianza del detector ya permitía «sin evidencia suficiente»
(`Unknown`/`text` por debajo de 0.12, o solo-palabras-clave < 0.30) y
marcaba ambigüedad con segundo candidato y tope 0.78; la lectura de código
con lenguaje desconocido ya funcionaba vía analizador genérico con nota
`CODE_UNKNOWN`; los límites existentes quedaron intactos (muestra del
detector 32768 + cola, profundidad de interpolación 32 en el lexer,
descarga a hilo solo >16000 caracteres en `ReadAsync`, caché acotada a 8,
máximo 8 parámetros nombrados con marcador «etc» en `FunctionParser`).

## 2. Cambios

### Lexer (`Lexer.cs`)
- Nueva tabla única **`KeywordTable`**: `Generic` + subconjuntos reservados
  por familia (`Python`, `CSharp`, `Java`, `JavaScript`, `TypeScript`,
  `CLike`, `Cpp`, `Sql`, `Php`, `Bash`) y `All` = unión. Se elimina el
  literal duplicado del lexer.
- `Tokenize` normaliza el idioma **una vez al entrar**
  (`NormalizeLanguageId`) y usa el id canónico en todas las comparaciones.
  Corrige el punto 1. `ArgumentNullException` si `source` es null
  (error de programación distinguido del código malformado, que se tolera).
- Regla única de identificador: `SourceLexer.IsIdentifierStart/Part`,
  usada por el lexer y por el detector.
- `StringPrefixLength` extraído: la escaneo de prefijos `f""/r''/$""` vivía
  duplicado en `IsPrefixedString` y `ReadString`.

### Detector (`LanguageDetector.cs`, `LanguageDetection.cs`)
- Los diez conjuntos de evidencia se construyen como
  `Evidence(KeywordTable.<familia>, extras...)`. Los extras son solo palabras
  de evidencia NO reservadas (`lambda`, `pass`, `override`, `typeof`,
  `declare`, `abstract`, `sizeof`, `unsigned`, `std`, `cout`, `cin`,
  `vector`, `iostream`, `nullptr`, `into`, `having`, `distinct`, `drop`,
  `alter`, `array`, `grep`, `chmod`, `cd`, `local`, `source`, `printf` y la
  lista CSS completa, que no tiene subconjunto reservado).
- `AddWords` usa ahora `SourceLexer.IsIdentifierStart/Part`; se borran las
  copias locales.
- Resumen XML recolocado en `Detect`. **Sin cambios de pesos ni umbrales.**
- `LanguageDetection.IsCodeLike`: documentación aclarada de los tres estados
  (desconocido / conocido-bajo-umbral / code-like) y de que un ambiguo puede
  ser code-like pero queda marcado con su runner-up. Solo documentación.

### Parsers y utilidades de tokens
- `TokenSpan`: `IsAssignmentOperator` (única definición usada por
  `DeclarationParser` y `FunctionParser`), `TakeUntil` (corte hasta el primer
  terminador), `FirstTopLevelIndex` (separador en nivel superior),
  guarda en `Matching` (`open` fuera de rango → -1) y en `TextBetween`
  (span sin tokens → vacío).
- `DeclarationParser.TryAssignment`: **una pasada** llevando la profundidad
  (equivalente exacta a `DepthAt(tokens, i)` en cada índice). Guardas de
  vacío en sus cinco métodos `Try*`.
- `ControlFlowParser`: el caso `with` delega en `SqlStatementParser.TrySql`
  (única fuente). `TakeUntil` en foreach/for/catch/return/case.
- `FunctionParser`: guarda de vacío + `IsAssignmentOperator` en 3 sitios.
- `SqlStatementParser`, `ExpressionStatementParser`, `MarkupParser`,
  `StyleSheetParser`, `DecoratorDirectiveParser`: guardas de vacío /
  reordenación de guardas (`TryDecorator`/`TryPreprocessor` evaluaban
  `tokens[0]` antes que el conteo).
- `CodeStructureParser.TryInlineSuite`: usa `FirstTopLevelIndex`.
  Bucle de suites inline con cota defensiva (`inlineSuites.Count >
  codeTokens.Length` corta): cada suite consume ≥1 token, así que la cota es
  inalcanzable con la lógica actual y solo evita un ciclo infinito si un
  parser futuro devolviera un cuerpo sin consumir.
- `GenericCodeAnalyzer`: `ThrowIfNull(options)` (antes, NRE en
  `options.Language`).

Sin cambios: `StatementSplitter.cs`, `CodeReadingEngine.cs`,
`ParsedStatement.cs` (verificados correctos para esta mitad; el splitter ya
es iterativo con contadores acotados en 0 y el motor ya distingue fallo de
analizador especializado —degrada con nota `CODE_ANALYZER_FAILED`— de fallo
del genérico, que se propaga).

## 3. Equivalencia de vocabularios (verificada ejecutando)

- Volcado por reflexión antes/después de los diez conjuntos del detector:
  idénticos salvo la capitalización almacenada de `true/false` (antes
  `True/False`, ahora minúsculas desde la tabla; el comparador es
  `OrdinalIgnoreCase`, la semántica es la misma).
- `KeywordTable.All` frente al literal anterior: igualdad exacta de conjunto
  comprobada por test permanente (`Lexer_ReservedTableIsExactlyThePreviousSet`,
  95 palabras) y token a token (`Lexer_EveryReservedWordTokenizesAsKeyword`).
- Narraciones de control idénticas antes/después en longitud:
  paréntesis profundos (12), 5000 líneas (137779 caracteres, 5000
  instrucciones), 2000 bloques `if` en una línea (32012, 2001 instrucciones).

## 4. Malformado, límites y errores

- **Recuperable (entrada):** cadenas/comentarios sin cerrar (se conserva lo
  disponible), operadores sueltos, bloques sin cerrar, profundidad extrema:
  todo el pipeline lexer→splitter→parser es iterativo (sin recursión sobre
  anidación, salvo la interpolación del lexer ya acotada a 32 y el caso PHP
  de `Classify`, que consume tokens). Lo no reconocido sale como
  `fallback` conservando el texto original.
- **No añadí un tope duro de tamaño**: truncar un archivo legítimo grande
  cambiaría la narración; la entrada enorme se procesa en tiempo lineal
  (test de 3000 líneas) y el `ReadAsync` existente ya deriva >16000
  caracteres fuera del hilo llamante. El cuadrático eliminado era el único
  comportamiento superlineal encontrado en esta mitad.
- **Error de programación (interno):** nulos de API lanzan
  `ArgumentNullException`; el fallo del analizador genérico se propaga (no
  se oculta). Se mantiene sin tocar el `catch` total de `SafeCanAnalyze`
  del motor (preexistente; si un `CanAnalyze` ajeno falla se trata como
  «no puede», decisión ya documentada en el motor).

## 5. Rendimiento medido (sin inventar cifras)

Mismo entorno (Debug, artefactos aislados `--artifacts-path`, con otros
agentes compilando en paralelo; úsese como orden de magnitud):

| Medición aislada `TryAssignment` | Antes | Después |
|---|---:|---:|
| 2000 asignaciones anidadas | 7800 ms | 1 ms |
| 4000 | 9104 ms | 3 ms |
| 8000 | 58979 ms | 6 ms |
| 16000 | 140759 ms | 12 ms |

Motor completo (sin afirmación de mejora, solo no-regresión observada):
5000 líneas 481→375 ms; 2000 `if` 276→225 ms; 5000 paréntesis 97→44 ms.

## 6. Tests — resultados reales

- **Baseline (antes de tocar código)**, tests dirigidos de código del
  proyecto de tests: `Correctas! - Con error: 0, Superado: 108, Omitido: 0, Total: 108`.
- **Tras los cambios de código fuente** (mismos 108 dirigidos, repo original):
  `Correctas! - Con error: 0, Superado: 108, Omitido: 0, Total: 108`.
- **Archivo nuevo** `CodeLexerParserRefactorTests.cs` (66 casos: lexer
  identificadores/reservadas/alias/cadenas-escapes/comentarios/operadores
  compuestos/números/Unicode/malformado/posiciones; detector
  confianza/ambiguo/desconocido/bajo-umbral/incompleto; parsers guardas,
  asignación, cortes, declaraciones-funciones-condicionales-bucles vía motor,
  incompleto, profundidad excesiva 5000 paréntesis / 1000 bloques, entrada
  enorme 3000 líneas; integración detección automática, lenguaje desconocido
  con `CODE_UNKNOWN`, ambiguo con `CODE_AMBIGUOUS`, WITH SQL/Python, alias).
  Primera ejecución: 64/66. Los 2 fallos fueron expectativas **de mi test**
  incorrectas, no del código: conteo «98» (el conjunto real y esperado por
  igualdad de texto es 95) y omisión del token `1` final de `0xFE-1` en la
  lista esperada. Corregidas solo esas expectativas con los valores reales
  mostrados por la propia ejecución.
- **Ejecución final**: `Correctas! - Con error: 0, Superado: 174, Omitido: 0, Total: 174`
  (108 dirigidos + 66 nuevos). No se ejecutó build de solución completa
  (integración del coordinador, según instrucciones).

### Bloqueadores durante la verificación (reportados, no ocultos)
- Al inicio, otro agente compilaba en paralelo sobre el mismo `obj/bin`
  (`project.assets.json` corrupto, `deps.json` en uso). Reintentado una vez;
  resuelto usando `--artifacts-path` aislado en Temp (el repo no se tocó por
  esto).
- En la última re-ejecución en el repo original, el proyecto de tests no
  compila por un archivo ajeno corrupto a media escritura:
  `tests/Lector.Core.Tests/SynthesisRetryTests.cs` línea 177 con caracteres
  NUL (`error CS1056`). Es de otro agente; no lo he tocado. Reintentado una
  vez con el mismo resultado. La ejecución 174/174 citada se hizo sobre una
  **copia idéntica de los proyectos implicados en Temp**, excluyendo en la
  copia —solo allí— ese archivo corrupto ajeno. El coordinador debe
  restaurarlo antes de la integración final.

## 7. Líneas antes/después

Conteo con el mismo método en ambos momentos (`(Get-Content).Count`) sobre
el árbol de trabajo inicial (que ya traía tres cambios de una línea
preexistentes en `Lexer.cs`, `FunctionParser.cs` y
`ExpressionStatementParser.cs`, incluidos en el «antes»):

| Archivo | Antes | Después |
|---|---:|---:|
| `Lexer.cs` | 560 | 635 |
| `LanguageDetector.cs` | 440 | 443 |
| `LanguageDetection.cs` | 49 | 55 |
| `CodeStructureParser.cs` | 448 | 446 |
| `DeclarationParser.cs` | 343 | 353 |
| `FunctionParser.cs` | 233 | 231 |
| `ControlFlowParser.cs` | 155 | 153 |
| `ExpressionStatementParser.cs` | 144 | 145 |
| `StatementSplitter.cs` | 391 | 391 (sin tocar) |
| `CodeReadingEngine.cs` | 308 | 308 (sin tocar) |
| `GenericCodeAnalyzer.cs` | 27 | 28 |
| `SqlStatementParser.cs` | 57 | 59 |
| `MarkupParser.cs` | 98 | 99 |
| `StyleSheetParser.cs` | 33 | 33 |
| `DecoratorDirectiveParser.cs` | 149 | 149 |
| `ParsedStatement.cs` | 30 | 30 (sin tocar) |
| `TokenSpan.cs` | 141 | 183 |
| `CodeLexerParserRefactorTests.cs` (nuevo) | — | 573 |

El crecimiento neto es la tabla única de reservadas (definida una sola vez
en vez de once) y la cobertura de tests; en los parsers el saldo es plano o
negativo pese a las guardas.

## 8. Riesgos y observaciones para el coordinador

- **Sin cambios solicitados a los narradores.** Ningún contrato cambió;
  `StatementNarrator`/`ExpressionNarrator`/`CodeVocabulary` no se tocaron.
- Observación (lado narradores, no modificada): una expresión con 5000
  paréntesis se narra en 12 caracteres tanto antes como después; si se
  quiere otra conducta es decisión del agente de narración.
- Observación (detector): `AddWords` escanea la muestra en crudo, así que
  palabras dentro de cadenas/comentarios también puntúan. Se preservó
  deliberadamente: pasar a tokens la cambiaría (y exigiría tokenizar la
  muestra). Si el coordinador lo desea, es un cambio de comportamiento a
  decidir aparte, con sus propios tests.
- El alias de idioma ahora se comporta igual en lexer aunque un llamador
  interno pase «C#»/«cs»; por el motor público el idioma ya llegaba
  normalizado, así que la narración vía motor no cambia.
- Las guardas de vacío convierten un `ArgumentOutOfRangeException` interno
  en «no reconocido» solo para llamadores directos con listas vacías; el
  flujo normal ya las filtraba en `Classify`.

## 9. Archivos tocados por esta mitad

`src/Lector.Core/CodeAnalysis/`: `Lexer.cs`, `LanguageDetector.cs`,
`LanguageDetection.cs`, `TokenSpan.cs`, `DeclarationParser.cs`,
`FunctionParser.cs`, `ControlFlowParser.cs`, `SqlStatementParser.cs`,
`ExpressionStatementParser.cs`, `MarkupParser.cs`, `StyleSheetParser.cs`,
`DecoratorDirectiveParser.cs`, `CodeStructureParser.cs`,
`GenericCodeAnalyzer.cs`. Nuevos: `tests/Lector.Core.Tests/CodeLexerParserRefactorTests.cs`
y este informe. Sin tocar ningún archivo de la lista prohibida ni
`docs/informes/refactor-analizador-codigo.md`.
