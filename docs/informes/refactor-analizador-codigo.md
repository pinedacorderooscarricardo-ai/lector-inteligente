# Refactorización del analizador inteligente de código — mitad NARRADORES (PROMPT 4)

Fecha: 2026-12-15 · Alcance: solo narración (`StatementNarrator`, `ExpressionNarrator`,
`CodeVocabulary`). El Lexer, el detector y los parsers pertenecen a otro agente en
paralelo y no se han tocado.

## Restricción cumplida: comportamiento y fluidez preservados

La refactorización no cambia intencionalmente ni una palabra de la narración:
sin pausas artificiales nuevas, sin partir palabras, sin fragmentos minúsculos,
sin alterar orden semántico, puntuación narrativa ni segmentación del motor de
audio (no tocada). La prueba es triple:

1. **Caracterización previa**: el archivo nuevo
   `tests/Lector.Core.Tests/CodeNarrationRefactorTests.cs` (19 casos) se escribió
   y se ejecutó contra el código **sin refactorizar** fijando las expectativas
   al comportamiento observado. Resultado antes de tocar los narradores:
   `Superado: 19, Con error: 0`. Una sola expectativa inicial era una predicción
   mía errónea (mayúsculas en `InvalidOperationException`); se corrigió la
   expectativa del test al comportamiento real preexistente
   («Invalid operation exception»), no el código. Esto no es una corrección de
   comportamiento: es la caracterización de lo que ya se decía.
2. **Comparación mecánica de vocabulario** contra `HEAD`: operadores
   interpretados 53/53 idénticos en texto y orden; palabras clave 32/32
   idénticas; los 37 nombres literales compuestos del antiguo `switch` están
   todos en la tabla centralizada (`only_old = []`).
3. **Comparación de literales de plantilla** entre `HEAD` y el resultado
   (Statement+Expression+CodeVocabulary): ningún literal de narración se pierde.
   Las únicas diferencias son fusiones de duplicados introducidas a propósito
   (ver «Duplicaciones eliminadas») y las cadenas de despacho por `Kind`.

## Problemas encontrados (antes)

- `StatementNarrator.Narrate` era un `switch` monolítico de ~459 líneas con
  ~35 construcciones mezcladas: declaraciones, funciones, control de flujo,
  asignaciones, retornos, comentarios y marcado/datos en un solo método.
- `ExpressionNarrator` mezclaba cuatro responsabilidades: búsqueda previa
  (ternarios y genéricos «ángulo»), despacho por política, lectura de
  literales de cadena (interpolación, escapes, regex) y pronunciación de
  identificadores (camelCase/acrónimos).
- **Tres diccionarios locales en `ExpressionNarrator`** (operadores
  interpretados, nombres literales compuestos, palabras clave) y **tres
  mini-tablas locales en `StatementNarrator`** (formas nominales de tipos,
  conjunto «void», atributos HTML `class`/`id`). Nada era contradictorio en
  valores, pero la política de pronunciación vivía repartida: añadir una
  palabra exigía saber en qué narrador mirar.
- Duplicaciones literales: el ternario se resolvía dos veces (rama `Operator`
  y rama `Delimiter`); el sufijo «con …»/«with …» se repetía en
  `new`/`call`/`await`; «con argumentos …» en `decorator`/`attribute`;
  «de tipo …» en `variable`/`field` y `property`; la cola de comentario se
  construía dos veces (natural y explanation) con el mismo texto.

## Responsabilidades separadas (después)

Sin una clase por método y sin archivos nuevos de código: la separación vive
dentro de las dos clases existentes, con un único punto de entrada cada una.

### `StatementNarrator` — `Narrate(...)` despacha a manejadores por grupo

`Narrate` prepara un `NarrationContext` (instrucción, opciones, cultura,
política, nombre/tipo/valor ya narrados) y despacha por `Kind` a cinco
manejadores que devuelven `(natural, explanation)`:

| Manejador | Construcciones |
|---|---|
| `NarrateComment` | `comment` |
| `NarrateDeclaration` | `import`, `class`/`interface`/`struct`/`enum`/`record`, `namespace`, `variable`/`field`, `property`, `type` |
| `NarrateDefinition` | `function`, `decorator`, `attribute` |
| `NarrateControlFlow` | `if`/`elseif`/`else`, `for` (sus tres partes con la misma política), `foreach`, `while`, `do`, `switch`/`case`, `try`/`catch`/`finally`, `with`, `jump`, `end` |
| `NarrateAssignmentCallOrReturn` | `new`, `throw`, `return`, `assignment`, `call`, `await`, `increment` |
| `NarrateMarkupOrData` | `css-declaration`, `preprocessor`, `doctype`, `text`, `html`, `at-rule`, `selector`, `json`, `shebang`, `php`, `sql` |
| `NarrateFallback` | cualquier otro `Kind` (lectura literal de tokens) |

Los cuerpos de cada `case` se movieron **verbatim**; solo cambian los
puntos indicados en «Duplicaciones eliminadas» (ayudantes `WithValue`,
`WithArguments`, `TypeSuffix`). Los ayudantes compartidos
(`FormatParameters`, `TypeName`, `AccessorText`, `NarrateHtml*`,
`NarrateCssDeclarations`, `NarrateJson`, `SqlText`, `SymbolWord`, `Pronounce`)
permanecen en la clase, usados por el grupo que los necesita.

### `ExpressionNarrator` — fachada pública intacta, grupos internos

- `NarrateTokens` (entrada) se adelgaza extrayendo la búsqueda previa:
  `FindTernaryPairs` (operador `?:` por nivel de anidación) y
  `FindGenericAngleSpans` (genéricos seguidos de `(`/`{` que no deben leerse
  como «menor que»).
- Operadores/delimitadores: `NarrateOperator` y `NarrateDelimiter` aplicando
  la `NarrationPolicy` (Interpret/Omit/Literal/Verbatim + excepciones del
  usuario); el ternario se resuelve ahora en **un solo sitio**
  (`TernaryColonWord`/`TernaryQuestionWord`) para tokens `Operator` y
  `Delimiter`, con idéntico texto («si es cierto,»/«si no,» o «dos puntos»
  en modo literal).
- **`StringNarration`** (clase privada anidada): prefijos de cadena, comillas
  triples/raw, verbatim SQL/C#, escapes (`\n`, `\u{…}`, `\x…`… con protección
  de surrogados), interpolación/plantillas con tope de profundidad 32 y
  regex JS. Misma lógica, verbatim.
- **`IdentifierSpeaker`** (clase privada anidada): separación por
  separadores y camelCase con acrónimos («myHTTPResponse» → «my HTTP
  Response»). La fachada `PronounceIdentifier(id, culture)` se conserva; el
  parámetro `culture` ya no se usaba en el cuerpo original y sigue sin usarse.
- Superficie pública/interna **sin cambios de firma**: `Narrate`,
  `OperatorWord`, `LiteralOperatorWord`, `NarrateTokens`, `NarratePart`,
  `PronounceIdentifier`, `NarrationPolicy`. El motor y los parsers (otro
  agente) no necesitan ningún cambio.

### `CodeVocabulary` — política única de pronunciación

Nueva sección de vocabulario de narración, única fuente para ambos
narradores (ninguno declara ya diccionarios propios):

- `OperatorWords`: lectura interpretada (aritméticos, lógicos, relacionales,
  asignación compuesta, desplazamiento, unarios, `?.`, `::`, rangos…). 53
  entradas, texto y orden originales.
- `LiteralOperatorWords`: nombre hablado de los compuestos en modo literal
  («signo de más doble», «doble dos puntos»…). Los de un carácter siguen
  saliendo de `SymbolCatalog` (fuera de mi propiedad, sin tocar) y los
  repetidos («>>») se componen desde el símbolo base, como antes.
- `KeywordWords`: traducción de palabras clave en expresiones (32 entradas;
  se mantiene la ausencia deliberada de `from` por SQL).
- `SpanishTypeWords`: formas nominales españolas de tipos básicos
  («entero», «texto», «booleano», «decimal», «vacío»…).
- `VoidTypeWords`: tipos sin retorno (`void`, `vacío`, `vacía`, `ninguno`,
  `none`) para `HasReturnType`.
- `SpanishHtmlAttributeWords`: `class`→«clase», `id`→«identificador».

`CommentTextNormalizer.cs` y `TypeSyntax.cs` no se han tocado: ya eran
responsabilidades únicas y pequeñas, y `TypeSyntax` es compartido con los
parsers del otro agente.

## Duplicaciones eliminadas

| Duplicación | Antes | Después |
|---|---|---|
| Ternario `?:` | Resuelto en rama `Operator` y repetido en `Delimiter` | `TernaryColonWord`/`TernaryQuestionWord` únicos |
| «con …»/«with …» | Repetido en `new`, `call`, `await` | `WithValue(value, es)` |
| «con argumentos …» | En `decorator` y `attribute` | `WithArguments(value, es)` |
| «de tipo …» | En `variable`/`field` y `property` | `TypeSuffix(type, es)` |
| Cola de comentario | Construida dos veces (natural/explanation) | Una sola plantilla, concatenada a ambas |
| Comentario propio | `natural` y `explanation` con la misma cadena escrita dos veces | Una variable, devuelta en ambas posiciones |
| Vocabulario de pronunciación | 3 tablas en Expression + 3 mini-tablas en Statement | Una tabla por concepto en `CodeVocabulary` |

Quedan a propósito, documentado: las frases de `AccessorText`
(«lectura y escritura», «suscripción») no son vocabulario de palabras sueltas
sino reglas combinatorias get/set/init/add/remove; viven en un único sitio
(`StatementNarrator`) y no se duplican en ningún otro archivo. Los nombres
de plantilla de declaración («Clase», «Interfaz»…) son texto de plantilla del
manejador de declaraciones, no diccionario de pronunciación.

## Cambios en la narración

**Ninguno.** Ni correcciones ni «mejoras» de fluidez: el encargo era preservar
exactamente el comportamiento salvo corrección demostrada con prueba, y no
apareció ninguna discrepancia nueva (el único hallazgo durante la
caracterización fue mi expectativa de test, corregida sobre el comportamiento
real previo, sin tocar código de producción por ese motivo).

## Rendimiento

No medido, y no se dan cifras inventadas. Es una refactorización estructural
sin cambio algorítmico salvo un detalle menor: `LiteralOperatorWord` pasa de
un `switch` de ~37 brazos a una búsqueda en diccionario; `OperatorWord`
sigue siendo un barrido lineal sobre la tabla (ahora centralizada), igual
que antes. Si el integrador quiere medirlo, la entrada natural es
`ExpressionNarrator.Narrate`/`NarrateTokens` con expresiones reales del
corpus de tests, en la misma máquina y proceso, antes/después — no se hizo
aquí para no publicar números sin condiciones controladas frente a la
compilación concurrente de otros agentes.

## Líneas antes/después (medidas con `Get-Content | Measure-Object`/conteo)

| Archivo | Antes | Después | Δ |
|---|---|---|---|
| `StatementNarrator.cs` | 797 | 920 | +123 |
| `ExpressionNarrator.cs` | 693 | 642 | −51 |
| `CodeVocabulary.cs` | 52 | 234 | +182 |
| `CommentTextNormalizer.cs` | 46 | 46 | 0 (sin tocar) |
| `TypeSyntax.cs` | 139 | 139 | 0 (sin tocar) |
| **Total narradores + vocabulario** | **1542** | **1796** | **+254** |
| `CodeNarrationCoverageTests.cs` | 788 | 788 | 0 (sin tocar) |
| `CodeNarrationRefactorTests.cs` (nuevo) | — | 221 | 19 tests |

El total sube, y se dice sin maquillar: +182 son el vocabulario **trasladado**
(no duplicado; sale de `ExpressionNarrator`/`StatementNarrator`), y el resto
es andamiaje de la separación (contexto, despacho, firmas de manejadores,
clases anidadas de cadena/identificador y comentarios de sección). Lo que sí
baja es la complejidad por método (líneas hasta la siguiente firma, medido
por script):

| Método | Antes | Después |
|---|---|---|
| `StatementNarrator.Narrate` | 459 | 54 |
| Manejador mayor (`NarrateControlFlow`) | — | 145 |
| `ExpressionNarrator.NarrateTokens` | 160 | 90 |
| `LiteralOperatorWord` | 56 | 21 |

Ningún método de narración supera ya ~145 líneas y el antiguo método de 459
con ~35 construcciones queda en un despacho de 54.

## Tests (resultados reales, en orden)

Comando base (en esta máquina `dotnet` no está en `PATH`; se usó
`%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe`, SDK 10.0.404):

```
dotnet test tests/Lector.Core.Tests/Lector.Core.Tests.csproj --filter "FullyQualifiedName~CodeNarration|FullyQualifiedName~InterpolationDepth|FullyQualifiedName~UnicodeEscape"
```

| Momento | Resultado literal |
|---|---|
| Baseline (sin tocar nada), filtro `~CodeNarration` | `Superado: 54, Con error: 0` |
| Baseline, filtro combinado (los 3 de arriba) | `Superado: 60, Con error: 0` |
| Caracterización nueva **antes** de refactorizar (`~CodeNarrationRefactorTests`) | `Superado: 19, Con error: 0` (tras corregir 1 expectativa mía al comportamiento real previo) |
| Tras Expression+CodeVocabulary | `Superado: 79, Con error: 0` (= 60 + 19) |
| Tras StatementNarrator | `Superado: 79, Con error: 0` |
| Filtro amplio `~Code`, tras ambos narradores | `Superado: 192, Con error: 0` |
| Tras el recorte final de alias (deconstrucción del contexto), combinado | `Superado: 79, Con error: 0` |
| Tras el recorte final, filtro `~Code` | `Superado: 192, Con error: 0` |

Sin build de solución completa (integración del coordinador), como se pidió.
`dotnet build src/Lector.Core/Lector.Core.csproj` sin avisos que mencionen
los archivos de esta mitad.

### Incidencias de concurrencia (agentes en paralelo, reintentadas)

- Primer intento: error de restore «No se puede crear un archivo que ya
  existe» (`NuGet.targets`); reintento tras unos segundos → correcto.
- Un intento falló al compilar por el WIP ajeno
  `tests/Lector.Core.Tests/AudioRefactorConcurrencyTests.cs` (CS1503, línea
  147, archivo no rastreado de otro agente); reintento → `Superado: 79`.
- Otro intento falló por el WIP ajeno en `DeclarationParser.cs` (CS1061);
  el servidor se reinició durante la espera y, al reanudar, la compilación
  ya era correcta y los filtros pasaron (79 y 192, arriba).

Ninguno de estos fallos está en archivos de esta mitad.

## Cobertura nueva (`CodeNarrationRefactorTests.cs`, 19 casos)

Narración esperada explícita y fluidez: variable con tipo entero, tipos
nominales (texto/booleano/decimal), función con parámetro por defecto y
retorno, operadores aritméticos/relacionales/lógicos en orden semántico,
asignación compuesta y desplazamiento-asignado según el vocabulario único,
incremento natural vs literal, expresión anidada (llamada + índice + acceso
a miembros con su coma), ternario sin perder ramas, unarios, comentarios
propios y en cola **con orden comprobado**, interpolación y decimal,
`for` con sus tres partes, genérico en constructor no leído como comparación,
modos de símbolos Literal y Verbatim, retorno sin valor (natural y
explanation exactos), `throw`, variable en inglés y vocabulario directo de
operadores (interpretado y literal) vía API pública.

No se modificó ninguna expectativa de `CodeNarrationCoverageTests.cs`
(788 líneas, intacto): todas las existentes siguen pasando sin cambios.

## Riesgos residuales y notas para el integrador

1. **Doble mantenimiento de `Kind`**: las cadenas de construcción aparecen en
   el despacho de `Narrate` y en el `switch` de cada manejador. Si se añade
   un `Kind` nuevo hay que tocar ambos sitios (un `Kind` olvidado en el
   despacho cae a `NarrateFallback`, que narra literalmente: degradación
   segura, no error). Es el precio de no introducir una clase por construcción.
2. `NarrateHtml`, `NarrateCssDeclarations`, `NarrateJson` y `SqlText` siguen
   reconstruyendo `NarrationPolicy.FromOptions(...)` internamente en vez de
   recibir la del contexto. Los valores son idénticos; se dejó así para no
   cambiar firmas por cosmética. Candidato menor si se quiere tocar luego.
3. `PronounceIdentifier` conserva su parámetro `culture` aunque el cuerpo
   nunca lo usó (era así antes). Se mantiene la firma por compatibilidad con
   llamadores fuera de mi propiedad.
4. Al inicio del trabajo, el árbol ya traía un cambio ajeno de una línea en
   `ExpressionNarrator.cs` (`IndexOf(...)` → `StringPrefixCharacters.Contains(char)`
   en `ReadString`). Se preservó tal cual; la caracterización lo incluye.
5. **Cambios solicitados en archivos ajenos: ninguno.** Las firmas públicas e
   internas de los narradores no cambian; parsers, lexer, detector y
   `CodeReadingEngine` no necesitan adaptación. Si el integrador prefiere
   mover los manejadores a archivos separados en el futuro, el contexto
   `NarrationContext` y los ayudantes compartidos son el único punto de
   acoplamiento a tener en cuenta.

## Archivos tocados por esta mitad

- `src/Lector.Core/CodeAnalysis/StatementNarrator.cs` (reescrito por grupos)
- `src/Lector.Core/CodeAnalysis/ExpressionNarrator.cs` (reescrito por grupos)
- `src/Lector.Core/CodeAnalysis/CodeVocabulary.cs` (+vocabulario de narración)
- `tests/Lector.Core.Tests/CodeNarrationRefactorTests.cs` (nuevo, 19 tests)
- `docs/informes/refactor-analizador-codigo.md` (este informe)

No tocados, verificado con `git status`: `CommentTextNormalizer.cs`,
`TypeSyntax.cs`, `CodeNarrationCoverageTests.cs` y todo el resto del repo
(lexer/detector/parsers/motor incluidos).

---

## Mitad LEXER / DETECTOR / PARSERS (agente A5, integrada)

El detalle completo, con evidencia previa al cambio, equivalencias verificadas
ejecutando y resultados literales, está en
`docs/informes/refactor-analizador-lexer-parsers.md`. Resumen de lo integrado:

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
| `GenericCodeAnalyzer.cs` | 27 | 28 |
| `SqlStatementParser.cs` | 57 | 59 |
| `MarkupParser.cs` | 98 | 99 |
| `StyleSheetParser.cs` | 33 | 33 |
| `DecoratorDirectiveParser.cs` | 149 | 149 |
| `TokenSpan.cs` | 141 | 183 |
| `CodeLexerParserRefactorTests.cs` (nuevo) | — | 573 |

Cambios principales:

- **Tabla única `KeywordTable` compartida entre lexer y detector** (sin
  diccionarios duplicados): equivalencia exacta verificada contra el conjunto
  anterior de 95 reservadas y contra los diez conjuntos de evidencia del
  detector. Regla de palabra única en `SourceLexer.IsIdentifierStart/Part`.
- **Corrección demostrada 1 — alias de idioma roto en el lexer:**
  `Tokenize("@miVariable", "C#")` producía `Other('@') + Identifier`. Ahora
  `Tokenize` normaliza el idioma una vez al entrar y todos los alias (`C#`,
  `cs`, `CSharp`) producen un único `Identifier:@miVariable`.
- **Corrección demostrada 2 — `TryAssignment` cuadrático:** con asignaciones
  solo anidadas tardaba 7.800 ms (n=2000) y 140.759 ms (n=16000) aislado;
  rehecho en una sola pasada queda en 1 ms y 12 ms respectivamente.
- Decisión SQL `WITH` en una sola fuente (`SqlStatementParser`, delegando
  desde `ControlFlowParser`); `TokenSpan.TakeUntil/FirstTopLevelIndex/
  IsAssignmentOperator`; guardas de vacío en los parsers que antes lanzaban
  `ArgumentOutOfRangeException` con tokens vacíos.
- Sin cambios: `StatementSplitter.cs`, `CodeReadingEngine.cs`,
  `ParsedStatement.cs` (contrato intacto); pesos/umbrales del detector,
  límites, lenguajes, pronunciación y narración intactos. No se tocaron
  narradores ni `CodeVocabulary`.

Tests (literales de A5): baseline 108/108 antes y 108/108 tras el cambio de
fuente; archivo nuevo con 66 tests (2 expectativas propias corregidas con los
valores reales de la ejecución); corrida conjunta dirigidos+nuevos **174/174**
en copia aislada en Temp (el repo original tenía `SynthesisRetryTests.cs`
corrupto con NULs, ajeno a esta mitad; restaurado por el integrador desde
`HEAD` y recreadas sus 3 pruebas del PROMPT 3). La verificación integrada final
consta en la sección de cierre de este informe tras `scripts/verificar.ps1`.

---

## Verificación integrada final (2026-12-15, integrador)

`scripts/verificar.ps1`, primera corrida: restore `--locked-mode` ×9 ✅;
builds `-warnaserror` 0/0 en Shared, Core, Infrastructure, Presentation,
CLI, **App Windows** y **App Android** ✅. La suite del núcleo dio 565/566
con un único fallo ajeno al analizador (la prueba nueva de generación de
sesión del motor directo, corregida después y reprobada 1/1 en solitario;
ver `refactor-motor-audio.md` §11). Tras la corrección —solo código de
prueba— se ejecutaron las cuatro suites completas:

| Suite | Resultado |
|---|---|
| `Lector.Core.Tests` | `Con error: 0, Superado: 566, Total: 566` |
| `Lector.Infrastructure.Tests` | `Con error: 0, Superado: 166, Total: 166` |
| `Lector.Cli.Tests` | `Con error: 0, Superado: 28, Total: 28` |
| `Lector.App.Tests` | `Con error: 0, Superado: 134, Total: 134` |

`comprobar-capas.ps1`: límites de capas, pureza de Presentation, composition
root de la CLI y grafo de referencias — correctos. Total: **894/894** (base
previa a los tres prompts: 755; sin eliminar ninguna prueba).
