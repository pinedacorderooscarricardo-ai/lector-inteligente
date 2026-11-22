# Reparación integral del analizador inteligente de código — PROMPT04.1

**Fecha:** 2026-11-22
**Proyecto:** Lector Inteligente
**Modalidad:** auditoría, diagnóstico, corrección, optimización y pruebas automatizadas
**Entorno verificado:** .NET SDK 10.0.404, `net10.0`, sin cargas MAUI/Android instaladas

---

## 1. Diagnóstico inicial

Se inspeccionaron los módulos indicados (`CodeAnalysis/`, `Configuration/`,
`Abstractions/`, `Reading/`, `Speech/`, `ViewModels/`) y los informes de PROMPT04.
El analizador ya contaba con una cadena léxica propia (lexer → parser → narrador →
motor), caché LRU y lectura asíncrona, por lo que **no se reconstruyó nada**: se
corrigieron defectos concretos y verificables.

Los defectos reales encontrados fueron:

| ID | Defecto | Causa raíz | Consecuencia observable |
|---|---|---|---|
| D-01 | Cadenas triple de Python tratadas como comentarios | `LexerProfile.For("python")` registraba `("\"\"\"","\"\"\"")` y `("'''","'''")` en `BlockComments`; el reconocimiento de comentarios se ejecuta **antes** que el de cadenas | Un docstring se narraba como «Comentario: …» y **desaparecía por completo** con `ReadComments=false` |
| D-02 | Varias instrucciones en una misma línea se agrupaban | `SplitStatements` solo separaba por salto de línea con equilibrio de paréntesis; no existía ninguna gestión de `;` | `let edad = 16; let resultado = edad + 5;` producía una sola instrucción |
| D-03 | Cuerpo de bloques de una sola línea omitido | El encabezado y el cuerpo compartían un único `CodeStatementSpan`; el parser solo clasificaba el encabezado | `if (activo) { ejecutar(); }` narraba la condición pero no la llamada interna |
| D-04 | Bucle `for` incompleto | `StatementNarrator` tomaba solo `parts[0]` y `parts[1]` de los tres disponibles | El incremento (`i++`, `i += 1`) nunca se narraba |
| D-05 | Preferencias ignoradas en bucles `for` | Se llamaba a `ExpressionNarrator.Narrate(p, culture)`, API histórica con `NarrationPolicy` por defecto | `SymbolMode`, `SymbolExceptions`, `ReadStrings` e `IdentifierStyle` no se aplicaban a las tres expresiones |
| D-06 | Métodos C# multilínea no reconocidos | `TryFunction` exigía que el token siguiente a `)` fuera `{`, pero el salto de línea separaba ambos en `spans` distintos | `public void M()\n{ … }` caía en reserva en lugar de «Función M» |
| D-07 | Cuerpos `foreach` de Python sin anidamiento | `BlockKinds` no incluía `foreach`, así que `pendingBlock` nunca se activaba | `for i in range(3):` seguido de código indentado no generaba `CODE_NESTED` |
| D-08 | Suite de una línea de Python perdida | `if activo: ejecutar()` no tenía llaves y el texto posterior a `:` se descartaba al narrar el encabezado | Pérdida silenciosa de la instrucción interior |
| D-09 | Atributos y contenido HTML sin política | `NarrateHtml` usaba la API histórica y el texto en crudo | `ReadStrings`, símbolos y cultura no se aplicaban dentro de etiquetas |
| D-10 | Plantillas multilínea de JS y escapes en cadenas | `ReadString` cortaba cualquier cadena en un salto de línea salvo en triples y verbatim; trataba `\` como escape incluso en cadenas crudas; no reconocía comillas dobladas en `@""` | Cadenas multilínea y literales con rutas/comillas se fragmentaban |

### Decisiones arquitectónicas respetadas

- Interruptores independientes de modo código y de símbolos: intactos.
- Funcionamiento offline y análisis local: no se añadió ninguna dependencia, servicio
  ni llamada de red.
- Motor de reproducción compartido: `ReadingCoordinator` sigue alimentando
  `ISpeechPlaybackEngine` con el mismo texto para prosa y código.
- Windows/Android: no se modificó ningún adaptador de plataforma.
- Interfaces públicas, contratos, inyección de dependencias y caché: sin cambios.
- El código analizado **nunca se ejecuta**.

---

## 2. Errores reproducidos

Se creó `tests/Lector.Core.Tests/CodeAnalysisRepairTests.cs` con 23 pruebas que
codifican el comportamiento exigido. Para reproducir los defectos sobre el código
original se restauraron temporalmente las cuatro versiones `HEAD` de los archivos
modificados, se ejecutó la suite y se restauraron las versiones corregidas.

*Resultado de la ejecución sobre `HEAD`:* **15 fallos / 23 pruebas**
(8 pasaban porque verificaban comportamientos ya correctos). Los 15 fallos
corresponden a D-01…D-09; tras restaurar las versiones corregidas la misma suite
da **23/23**. El comando de reproducción restauró automáticamente los archivos
corregidos al terminar (`try/finally`), por lo que el árbol de trabajo quedó
intacto.

Pruebas que fallaron sobre `HEAD` (15):
`PythonTripleQuotedDocString_IsAStringNotAComment`,
`PythonTripleQuotedString_WithEscapedQuotesAndSymbols_KeepsContent`,
`PythonSingleQuotedTripleString_IsNotAComment`,
`MultipleStatementsOnOneLine_AreSeparated`,
`SingleLineBlock_NarratesConditionAndInnerStatement`,
`SingleLineBlock_DoesNotSilentlyLoseInnerCall`,
`JavaScriptArrowFunctionWithInlineBlock_NarratesBody`,
`ForLoop_NarratesAllThreeExpressions`,
`ForLoop_RespectsSymbolModeAndIdentifierStyle`,
`ForLoop_RespectsSymbolExceptionsAndReadStrings`,
`Preferences_AreAppliedInsideNestedStructures`,
`MultiLineMethod_IsRecognizedAsFunction`,
`PythonForEachBody_IsNested`,
`PythonSingleLineSuite_PreservesInnerStatement`,
`NestedBraces_PreserveEveryInnerInstruction`.

Ejemplos de fallos reproducidos:

- `PythonTripleQuotedDocString_IsAStringNotAComment`: la narración contenía
  «Comentario: Calcula el resultado…» y, con `ReadComments=false`, el texto del
  docstring desaparecía.
- `MultipleStatementsOnOneLine_AreSeparated`: `result.Statements` contenía un solo
  elemento de tipo `variable` en lugar de dos.
- `SingleLineBlock_NarratesConditionAndInnerStatement`: no existía ninguna
  instrucción de tipo `call` anidada.
- `ForLoop_NarratesAllThreeExpressions`: la narración terminaba en la condición,
  sin «incrementado en uno».
- `ForLoop_RespectsSymbolModeAndIdentifierStyle`: con `SymbolMode.Verbatim`
  aparecía «menor que» en lugar de `<`.

**Nota metodológica:** la primera ejecución de la suite nueva se vio bloqueada por
dos errores de compilación en los *stubs* de las pruebas (se corrigieron los tipos
`ProcessedText`/`ReadingRequest`), y una aserción propia era inválida porque el
texto sustituto «cadena de texto» contiene la subcadena «texto». Ninguno de esos
tres problemas era un defecto del producto; se corrigió la prueba, no el código.

---

## 3. Errores que ya estaban corregidos

Se comprobó el estado real antes de tocar nada; **no se volvió a modificar**:

- Detección de lenguaje con confianza, ambigüedad y extensión (`LanguageDetector`).
- Cadenas y comentarios como tokens indivisibles fuera del caso Python triple.
- Operadores ordenados por longitud y protección de símbolos dentro de cadenas.
- Reserva (`fallback`) para sintaxis desconocida y código incompleto.
- Modos Natural / Explicación / Técnico y avisos `CODE_*`.
- Caché LRU de 8 entradas con clave SHA-256 de todas las opciones; `CacheKey`
  ya incluía `Mode`, `Culture`, `Language`, `FileName`, `ReadComments`,
  `ReadStrings`, `IdentifierStyle`, `SymbolMode` y `SymbolExceptions`.
- `ReadAsync` / `PrepareAsync` para fuentes ≥ 16 000 caracteres.
- Propagación de `Culture`, `SymbolMode` y `SymbolExceptions` desde
  `TextProcessingOptions` en `ReadingCoordinator`.
- Comentarios al final de línea (`CommentTail`) y directivas `#include`/`#`.

La línea base era **191/191** pruebas de núcleo en verde; esa cifra se conserva.

---

## 4. Archivos modificados

| Archivo | Motivo |
|---|---|
| `src/Lector.Core/CodeAnalysis/Lexer.cs` | D-01, D-02, D-03, D-10 |
| `src/Lector.Core/CodeAnalysis/CodeStructureParser.cs` | D-03, D-04, D-06, D-07, D-08 |
| `src/Lector.Core/CodeAnalysis/ExpressionNarrator.cs` | D-05, D-09 (helper `NarratePart`) |
| `src/Lector.Core/CodeAnalysis/StatementNarrator.cs` | D-04, D-05, D-09 |
| `tests/Lector.Core.Tests/CodeAnalysisRepairTests.cs` | Nuevo: 23 pruebas de regresión |

No se modificaron `CodeReadingEngine.cs`, `ReadingCoordinator.cs`,
`ProcessingOptions.cs`, `CodeInterfaces.cs`, `LanguageDetector.cs` ni ningún
archivo de audio o de la interfaz. Los cambios preexistentes del usuario en
`src/Lector.App/**` y el directorio sin seguimiento `src/Lector.Cli/` se
respetaron y no se tocaron.

---

## 5. Métodos modificados

| Archivo | Métodos / miembros |
|---|---|
| `Lexer.cs` | `LexerProfile.MultiLineQuotes` (nuevo); `LexerProfile.For`; `SourceLexer.SplitStatements` (reimplementado); `SourceLexer.ReadString`; `SourceLexer.IsBlockHeader`, `HasMeaningful`, `FirstMeaningful` (nuevos); `BlockHeaderWords` (nuevo) |
| `CodeStructureParser.cs` | `ParsedStatement.PartTokens` (nuevo); `CodeStructureParser.Parse`; `Classify` (rama `for`); `TryInlineSuite` y `NextSpanOpensBlock` (nuevos); `BlockKinds` ampliado |
| `ExpressionNarrator.cs` | `NarratePart` (nuevo) |
| `StatementNarrator.cs` | `Narrate` (casos `for` y `html`); `NarrateHtml` |

---

## 6. Solución implementada por problema

**D-01 — Cadenas triples.** Se eliminaron las entradas triples de `BlockComments`
del perfil de Python y se mantuvo `TripleQuotes = true` para que `ReadString` las
reconozca como `CodeTokenKind.String`. El contenido se conserva íntegro y deja de
depender de `ReadComments`.

**D-02 — Separación contextual.** `SplitStatements` ahora separa por `;` cuando no
hay paréntesis/corchetes abiertos ni llaves de literal. Los `;` del encabezado de
un `for` quedan protegidos por `parenDepth`. Las cadenas y comentarios ya son tokens
indivisibles, por lo que un `;`, `#` o `//` en su interior no separa nada.

**D-03 — Bloques de una línea.** Se distingue si una `{` abre una estructura o un
literal (`IsBlockHeader`). Si abre estructura, se cierra el encabezado en la `{`, el
cuerpo se separa en sus propias instrucciones y la `}` se emite aparte. Así el
parser calcula la profundidad real y el narrador conserva la instrucción interior.
Los literales (`{ a: 1 }`, inicializadores) permanecen en una sola instrucción.

**D-04 y D-05 — Bucle `for`.** El parser guarda los tres grupos de tokens en
`PartTokens` (además de `Parts`, por compatibilidad) y el narrador usa
`ExpressionNarrator.NarratePart` con la política derivada de las opciones del
usuario. Se narran inicialización, condición e incremento.

**D-06 — Métodos multilínea.** Cuando un encabezado termina en `)` y la siguiente
instrucción comienza con `{`, se añade una llave **sintética solo para clasificar**.
La profundidad se sigue calculando con los tokens reales.

**D-07 — `foreach`.** Se añadió `foreach` (y `do`, `finally`) a `BlockKinds`, de modo
que los cuerpos `for … in …` de Python/Bash se apilan correctamente y se emite
`CODE_NESTED`.

**D-08 — Suite de una línea.** `TryInlineSuite` detecta el `:` de nivel superior y
emite el texto posterior como estructura anidada (`Depth + 1`), sin inventar
significado: si no se reconoce, se aplica la reserva habitual.

**D-09 — Preferencias.** `NarrateHtml` recibe `CodeReadingOptions` y construye la
misma `NarrationPolicy` que el resto; atributos y contenido se narran mediante
`NarratePart`. Ya no queda ninguna llamada a la API histórica
`ExpressionNarrator.Narrate(string, culture)` desde los narradores internos.

**D-10 — Cadenas.** `ReadString` distingue prefijos crudos (`r`, `R`, `@`), no aplica
escapes en ellos, acepta comillas dobladas en cadenas verbatim de C# y permite
saltos de línea en plantillas de JS/TS (`MultiLineQuotes`).

---

## 7. Pruebas nuevas

`CodeAnalysisRepairTests.cs` (23 pruebas) cubre:

- **Python:** docstrings triples, triples con comillas escapadas y símbolos, triples
  con comilla simple, `#` dentro de cadena, clase/función/condición/bucle, cuerpo
  `foreach` anidado y suite de una línea.
- **JavaScript:** instrucciones múltiples en una línea, función flecha con bloque,
  cadena con marcadores de comentario.
- **C#:** bucle con tres expresiones, método multilínea, llaves anidadas, llamada
  frente a declaración, bloques de una línea (dos llamadas).
- **Preferencias:** `SymbolMode.Verbatim`, `SymbolExceptions`, `IdentifierStyle`,
  `ReadStrings`, culturas español/inglés, opciones dentro de estructuras anidadas,
  modo código activado y desactivado vía `ReadingCoordinator`.
- **Integridad:** código incompleto, sintaxis desconocida y conservación del texto
  original de las instrucciones interiores.

No se eliminó ni debilitó ninguna prueba existente.

---

## 8. Resultados de pruebas anteriores

| Suite | Antes de PROMPT04.1 | Después | Estado |
|---|---|---|---|
| `Lector.Core.Tests` | 191/191 | **214/214** | ✅ +23, sin regresiones |
| `Lector.Infrastructure.Tests` | 38/38 | **38/38** | ✅ |
| Filtro `CodeAnalysisRepairTests` | no existía | **23/23** | ✅ |
| Pruebas de audio en dispositivo | pendientes | pendientes | ⚠️ sin dispositivo |

---

## 9. Resultados de compilación

```
dotnet build src/Lector.Core/Lector.Core.csproj --nologo -v m
Compilación correcta. 0 Advertencia(s). 0 Error(es).
```

`dotnet test` de ambos proyectos compila también los proyectos dependientes
(`Lector.Shared`, `Lector.Core`, `Lector.Infrastructure`) sin errores.

**Advertencia transitoria documentada:** durante una ejecución paralela de las dos
suites apareció `MSB3026` (copia de `Lector.Core.dll` bloqueada por otro proceso).
Se repitió la compilación en secuencia y desapareció: 0 advertencias. No es un
defecto del código.

No se compilaron los proyectos de plataforma: no hay cargas `maui`/`android` ni
JDK instalados (limitación preexistente documentada en `estado-de-etapas.md`).

---

## 10. Advertencias pendientes

- Sin cargas MAUI/Android ni JDK: no es posible compilar `Lector.App` para Windows
  o Android en este entorno. No se ha tocado código de plataforma.
- Sin dispositivo: no se pueden ejecutar pruebas acústicas reales.
- El analizador sigue siendo léxico/estructural heurístico, no un AST completo.

---

## 11. Problemas que no pudieron solucionarse

- Modelar semánticamente construcciones avanzadas (decoradores, genéricos,
  comprensiones, JSX, subconsultas SQL complejas) sin introducir dependencias.
  Se conservan como contenido de reserva, sin pérdida silenciosa.
- Verificar la fluidez real de voz en dispositivo.

Ninguno de estos puntos impide los criterios de aceptación de PROMPT04.1.

---

## 12. Mejoras de rendimiento y estabilidad

- `SplitStatements` mantiene un contador O(1) de llaves literales en lugar de
  recorrer la pila en cada `;`; la separación sigue siendo una sola pasada sobre
  los tokens y no añade expresiones regulares.
- `ParsedStatement.PartTokens` evita re-tokenizar las tres expresiones del bucle en
  el narrador.
- No se amplió la caché ni se cambió el umbral de `ReadAsync`: las mediciones
  existentes no justificaban ajustes (evitando optimizaciones prematuras).
- No se modifica el hilo de interfaz, la cola de reproducción ni el motor de audio.

---

## 13. Riesgos restantes

- Un bloque de una sola línea con literales de objeto anidados puede narrarse en
  más fragmentos que antes; el contenido se conserva íntegramente.
- Las plantillas multilínea de JS se leen como un único token de cadena; su
  contenido interno (por ejemplo `${expresión}`) no se analiza como expresión,
  aunque se pronuncia literalmente.
- El cambio de `BlockKinds` aumenta la profundidad informada en bucles `foreach`
  de Python; es el comportamiento correcto, pero modifica `CODE_NESTED` en
  documentos que ya usaban esa construcción.

---

## 14. Estado de los criterios de aceptación

| # | Criterio | Estado | Evidencia |
|---|---|---|---|
| 1 | Cadenas triples de Python reconocidas | ✅ | `PythonTripleQuotedDocString_IsAStringNotAComment` |
| 2 | Cadenas no confundidas con comentarios | ✅ | 4 pruebas de Python/JS |
| 3 | Bucles conservan tres expresiones | ✅ | `ForLoop_NarratesAllThreeExpressions` |
| 4 | Instrucciones de una línea procesadas | ✅ | `MultipleStatementsOnOneLine_AreSeparated`, `SingleLineBlock_*` |
| 5 | Estructuras anidadas conservan instrucciones | ✅ | `NestedBraces_*`, `PythonForEachBody_IsNested` |
| 6 | Narrador no omite información | ✅ | `SingleLineBlock_DoesNotSilentlyLoseInnerCall` |
| 7 | Preferencias propagadas | ✅ | 4 pruebas de preferencias |
| 8 | Interruptores consistentes | ✅ | modos código/símbolos probados |
| 9 | Contenido desconocido con respaldo | ✅ | `UnknownAndIncompleteCode_UsesFallback...` |
| 10 | Sin pérdidas silenciosas | ✅ | pruebas de integridad y conservación de `Original` |
| 11 | Sin conexión a Internet | ✅ | sin dependencias ni llamadas remotas nuevas |
| 12 | Pruebas anteriores funcionan | ✅ | 191/191 → 214/214 |
| 13 | Nuevas pruebas pasan | ✅ | 23/23 |
| 14 | Motor de reproducción compatible | ✅ | `ReadingCoordinator` + `ISpeechPlaybackEngine` (stub) |
| 15 | Arquitectura multiplataforma intacta | ✅ | sin cambios de plataforma |

---

## 15. Tabla resumen

| Problema | Causa | Solución | Prueba | Estado |
|---|---|---|---|---|
| Docstrings como comentarios | Triples en `BlockComments`; comentarios se reconocen antes | Perfil Python sin triples en `BlockComments`, `ReadString` con `TripleQuotes` | `PythonTripleQuotedDocString_IsAStringNotAComment` | ✅ |
| Cadenas con `#`/`//` mal leídas | Reconocimiento contextual insuficiente | Tokens indivisibles + orden cadena antes que comentario | `PythonStringContainingHash_IsNotAComment`, `JavaScriptStringWithCommentLikeSymbols_IsNotAComment` | ✅ |
| Instrucciones `;` agrupadas | `SplitStatements` solo usaba saltos de línea | Separación por `;` con equilibrio y pila de llaves | `MultipleStatementsOnOneLine_AreSeparated` | ✅ |
| Cuerpo de bloque de una línea perdido | Encabezado y cuerpo en el mismo span | `{`/`}` contextuales separan encabezado, cuerpo y cierre | `SingleLineBlock_NarratesConditionAndInnerStatement` | ✅ |
| Bucle `for` sin incremento | Narrador usaba solo `parts[0..1]` | `PartTokens` con tres expresiones y narración de todas | `ForLoop_NarratesAllThreeExpressions` | ✅ |
| Preferencias ignoradas en `for` | API histórica con política por defecto | `NarratePart` con la política del llamador | `ForLoop_RespectsSymbolModeAndIdentifierStyle`, `ForLoop_RespectsSymbolExceptionsAndReadStrings` | ✅ |
| Método multilínea en reserva | `TryFunction` exigía `{` en el mismo span | Llave sintética solo para clasificar | `MultiLineMethod_IsRecognizedAsFunction` | ✅ |
| `foreach` de Python sin anidamiento | `BlockKinds` sin `foreach` | Añadido `foreach`, `do`, `finally` | `PythonForEachBody_IsNested` | ✅ |
| Suite `if x: y()` perdida | Sin manejo de `:` de nivel superior | `TryInlineSuite` emite instrucción anidada | `PythonSingleLineSuite_PreservesInnerStatement` | ✅ |
| HTML sin preferencias | API histórica y texto en crudo | `NarrateHtml` usa `NarrationPolicy` | `Preferences_AreAppliedInsideNestedStructures` | ✅ |
| Plantillas/escapes de cadenas | `ReadString` cortaba en newline y escapaba texto crudo | `MultiLineQuotes`, prefijos crudos y comillas dobladas | `PythonTripleQuotedString_WithEscapedQuotesAndSymbols_KeepsContent` | ✅ |
| Sin respaldo ante código roto | — (ya existía) | Se conserva y se comprueba | `UnknownAndIncompleteCode_UsesFallbackWithoutLosingContent` | ✅ |

---

**Conclusión:** PROMPT04.1 se declara terminado. No queda ningún error crítico
reproducible ni prueba obligatoria pendiente de documentar en el ámbito verificable
(`net10.0`). Las limitaciones de plataforma y audio real siguen registradas con
honestidad y son ajenas a este módulo.
