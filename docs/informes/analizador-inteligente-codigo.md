# Analizador inteligente de código — detección, léxico, estructura y narración (PROMPT 04)

**Fecha:** 2026-11-22
**Alcance:** evolución incremental del analizador existente (`Lector.Core`), sin
reconstruir el proyecto, sin tocar el motor de audio y sin añadir dependencias.
Todo el análisis es local y el código del usuario **nunca se ejecuta**.

---

## 1. Resumen ejecutivo

El analizador anterior funcionaba con expresiones regulares sobre líneas completas.
Eso producía tres defectos de fondo:

1. no distinguía símbolos reales de símbolos dentro de cadenas o comentarios;
2. confundía `if (...) {`, `for (...) {` y `while (...) {` con funciones;
3. unía líneas de forma frágil y dependía de tipos de variable escritos a mano.

Esta intervención sustituye el interior por una cadena propia:

```
detección de lenguaje -> lexer -> parser estructural -> narrador -> motor de lectura
```

Se conserva el punto de extensión `ICodeAnalyzer` y la API pública
(`CodeReadingEngine.Read`, `DetectLanguage`, `ReadingCoordinator`). No se modifica
`SpeechPlaybackEngine` ni se introduce ningún paquete NuGet nuevo.

**Resultado verificable:** `Lector.Core.Tests` pasa de 149 a **191 pruebas**
(42 nuevas) y las 191 pasan. Las pruebas filtradas de código (122 casos, incluidas
las teorías) pasan al 100 %. La compilación de `Lector.Core` queda en 0 errores y
0 advertencias.

---

## 2. Diagnóstico de partida

| ID | Problema | Consecuencia | Estado |
|---|---|---|---|
| A-01 | Sin lexer: `+` dentro de `"a+b"` o de un comentario se narraba como operador. | El texto hablado no correspondía al código. | Corregido |
| A-02 | `if (...) {` y `for (...) {` se clasificaban como funciones por el patrón `nombre(...) {`. | Narración estructural falsa. | Corregido |
| A-03 | Unión de instrucciones multilínea por heurísticas de texto, sin equilibrio de paréntesis. | Argumentos perdidos o instrucciones mezcladas. | Corregido |
| A-04 | Tipos de variable limitados a una lista fija. | Declaraciones reales se narraban como asignaciones. | Corregido |
| A-05 | Sin detección de extensión ni shebang; Bash no existía. | Falsos negativos y lenguaje desconocido. | Corregido |
| A-06 | Sin confianza ni candidato alternativo. | Imposible distinguir una detección sólida de una suposición. | Corregido |
| A-07 | Sin caché: repetir la lectura reanalizaba todo. | Trabajo duplicado en lecturas repetidas. | Corregido (LRU acotada) |
| A-08 | Sin lectura asíncrona: un archivo grande bloqueaba el hilo que llamaba. | Interfaz potencialmente bloqueada. | Corregido (≥ 16 000 caracteres) |
| A-09 | Comentarios al final de línea no se narraban. | Pérdida de contenido. | Corregido |
| A-10 | Prosa con palabras como `select`/`from` podía detectarse como SQL. | Modo automático incorrecto. | Corregido con umbral y patrón estricto |

---

## 3. Arquitectura implementada

### 3.1 Detección (`LanguageDetection`, `LanguageDetector`)

Se acumulan evidencias independientes con pesos:

- **extensión** del archivo (`.py`, `.cs`, `.ts`, `.sql`, `.sh`…);
- **shebang** (`#!/usr/bin/env python3`, `#!/bin/bash`, `node`, `php`);
- **marcadores sintácticos** (`<?php`, `<?xml`, `<!DOCTYPE html>`, declaraciones);
- **palabras reservadas** por lenguaje (con techo por familia);
- **patrones característicos** (`def nombre(`, `#include <...>`, `System.out.println`,
  `@media`, `Console.WriteLine`, `SELECT ... FROM ...`);
- **contexto** (`self.`, `elif`, `print(`, `std::`, `vector<`).

Reglas de decisión:

- `LanguageDetection` devuelve `LanguageId`, `Confidence` (0…1), `RunnerUpLanguageId`,
  `RunnerUpConfidence`, `Source` e `IsAmbiguous`.
- Sin evidencia suficiente se devuelve `text` (prosa), nunca un lenguaje inventado.
- Si el segundo candidato está a menos de `0.12`, la confianza se limita a `0.78`
  y se marca `IsAmbiguous`.
- Las palabras clave por sí solas solo cuentan si alcanzan `0.30`; así
  “Please select the best option from the list” no se convierte en SQL.
- `Detect(string)` sigue devolviendo un identificador, por compatibilidad.
- `LooksLikeCode` es una heurística conservadora para el modo automático: exige
  varias señales (asignación + operador + punto y coma, bloques, shebang, etc.).

### 3.2 Lexer (`SourceLexer`, `CodeToken`)

Tokenizador manuscrito, sin dependencias:

- identificadores, palabras reservadas, números (incluido exponente `1.2e-3`);
- **cadenas como un único token indivisible**, con prefijos `f""`, `r''`, `@""`,
  `$""`, triples de Python y cadenas sin cerrar;
- **comentarios como un único token**, de línea y de bloque;
- operadores ordenados por longitud (`===`, `!==`, `>>>`, `??=`, `**`, `?.`, `=>`…);
- delimitadores y símbolos desconocidos;
- perfiles por lenguaje: `#` en Python/Bash/PHP, `--` en SQL, `<!-- -->` en
  HTML/XML, `/* */`, comillas invertidas en JS/TS, variables `$nombre` en Bash/PHP.

`SplitStatements` agrupa tokens por líneas y equilibrio de `(`/`[`, y conserva el
texto original de cada instrucción. Los comentarios al final de una instrucción se
separan como `CommentTail`.

### 3.3 Parser estructural (`CodeStructureParser`)

Reconoce, sobre tokens (nunca sobre texto sin lexar):

- clases, interfaces, estructuras, enumeraciones y registros;
- funciones, métodos, constructores y funciones flecha;
- `if` / `else if` / `elif` / `else`, `for`, `foreach`, `while`, `do`, `switch`,
  `case`, `try` / `catch` / `except` / `finally`, `throw` / `raise`, `return` / `yield`;
- importaciones y directivas (`using`, `import`, `from`, `#include`, `require`);
- declaraciones de variable con tipo, modificadores (`const`, `let`, `var`),
  anotaciones (`x: int`) y punteros (`int *p`);
- asignaciones simples y compuestas, llamadas y propiedades;
- SQL (`SELECT`, `INSERT`, `UPDATE`, `DELETE`, `CREATE TABLE`…);
- HTML/XML (apertura, cierre, atributos, contenido en la misma línea, autocierre);
- CSS (`@media`, selectores y declaraciones);
- JSON (pares clave/valor);
- Bash (shebang, comandos sin paréntesis, `fi`/`done`);
- **reserva**: cualquier otra línea se conserva como instrucción técnica, sin
  inventar una explicación.

La profundidad se calcula con llaves en lenguajes C y con indentación en
Python/Bash. En lenguajes con llaves, un `} else {` descarta la llave inicial antes
de clasificar, de modo que `else` no cae en reserva.

### 3.4 Narración (`StatementNarrator`, `ExpressionNarrator`)

Tres modos:

| Modo | Comportamiento |
|---|---|
| `Natural` | Frase breve: “Variable edad de tipo entera, con valor 16.”, “Si edad mayor o igual que 18, entonces.” |
| `Explanation` | Explica la intención estructural sin ejecutar: “Se evalúa la condición… y, si es cierta, se ejecuta el bloque.” |
| `TechnicalFallback` | Conserva tokens y símbolos: “if paréntesis de apertura x >= 1…”. No inventa semántica. |

Detalles relevantes:

- **Identificadores:** `nombreUsuario` → “nombre usuario”; `calcular_total` →
  “calcular total”; `HTTPResponse` → “HTTP Response”. `IdentifierStyle.Verbatim`
  conserva el nombre original.
- **Operadores:** tabla explícita en español/inglés (`===` → “estrictamente igual a”,
  `**` → “elevado a la potencia de”, `??` → “valor por defecto”, `?.` → “acceso
  seguro a”, `=>` → “devuelve”, etc.).
- **Símbolos:** en modo natural se omiten los delimitadores estructurales
  (paréntesis, llaves, comas, puntos y coma) para no generar fragmentos sin valor;
  los operadores sí se pronuncian porque eliminarlos cambia el significado.
- **`ReadComments`**: si está desactivado, el comentario no produce narración.
- **`ReadStrings`**: si está desactivado, se dice “cadena de texto”.
- **`SymbolMode.Verbatim`**: conserva símbolos y comillas; es el modo de “símbolos
  desactivados” de la interfaz.
- **`SymbolExceptions`**: un símbolo configurado se pronuncia con su nombre literal
  (`+` → “signo de más”).
- SQL protege `*` para que no se confunda con una multiplicación.

### 3.5 Motor de lectura (`CodeReadingEngine`)

- Mantiene la API `Read`, `DetectLanguage` y añade `DetectLanguageDetailed`.
- **Caché LRU acotada a 8 resultados**, con clave SHA-256 de:
  fuente + modo + cultura + lenguaje + nombre de archivo + `ReadComments` +
  `ReadStrings` + estilo de identificadores + modo de símbolos + excepciones.
- `RegisterAnalyzer` invalida la caché porque cambia el resultado.
- `ReadAsync` delega en `Task.Run` solo para fuentes ≥ 16 000 caracteres; las
  lecturas cortas no pagan una transición de tarea.
- `CacheStatistics` expone aciertos, fallos y entradas para medir utilidad real.
- Los avisos (`ProcessingNote`) distinguen `CODE_FALLBACK`, `CODE_NESTED`,
  `CODE_UNKNOWN` y `CODE_AMBIGUOUS`.

### 3.6 Integración (`ReadingCoordinator`)

- En modo `Auto` solo se analiza como código si la detección supera el umbral o si
  `LooksLikeCode` encuentra estructura suficiente; la prosa no cambia de modalidad.
- Las opciones se clonan antes de mutarlas; no se alteran las del llamador.
- `SymbolMode`, `SymbolExceptions` y cultura se propagan desde el procesador de texto.
- `PrepareAsync` y `PlayAsync(ReadingRequest)` evitan bloquear el hilo de interfaz
  en documentos extensos.

### 3.7 Importación

`DocumentImporter` acepta `.sh`, `.bash` y `.zsh` como texto/código, además de las
extensiones ya soportadas.

---

## 4. Matriz de soporte por lenguaje (honesta)

La columna “Nivel” describe lo que el analizador **realmente** hace hoy. No es un
parser completo ni un compilador: es un analizador léxico/estructural heurístico.
Por eso ningún lenguaje se marca como “soporte completo”.

| Lenguaje | Nivel | Qué se reconoce | Limitaciones conocidas |
|---|---|---|---|
| **Python** | Alto (heurístico) | `class`, `def`, `if/elif/else`, `for`, `while`, `import/from`, `return`, `raise`, `try/except/finally`, comentarios, cadenas (incluidas triples), profundidad por indentación | Decoradores, `async def`, `match/case`, comprensiones, f-strings anidadas y continuaciones con `\` no se interpretan como estructura |
| **C#** | Alto (heurístico) | `using`, `class/interface/struct/enum/record`, métodos, `if/else`, `for/foreach`, `while`, `switch/case`, `try/catch/finally`, `throw`, `return`, declaraciones con tipo, llamadas, cadenas y comentarios | Atributos, propiedades con `{ get; set; }`, genéricos avanzados, lambdas complejas, `async/await` semántico, preprocesador y bloques en una sola línea no se validan |
| **JavaScript** | Alto-Medio | `const/let/var`, `function`, funciones flecha, `if/else`, `for/while`, `switch`, `try/catch`, llamadas, cadenas (incluidas plantillas) y comentarios | JSX, expresiones regulares literales, destructuring, clases con campos y módulos ESM complejos solo se leen como tokens |
| **TypeScript** | Medio | Lo anterior más `interface`, `type`, `enum`, anotaciones y modificadores | Genéricos, tipos condicionales, decoradores y `as const` no se modelan |
| **Java** | Alto-Medio | `package`, `import`, `class/interface`, métodos, `if/else`, `for/foreach`, `while`, `switch`, `try/catch/finally`, `throw`, `return`, `System.out.println` | Anotaciones, genéricos, lambdas, `record` y clases internas solo parcialmente |
| **C++** | Medio | `#include`, funciones, clases, control de flujo, `std::`, `cout/cin`, `vector`, punteros y referencias | Plantillas, namespaces anidados, sobrecarga de operadores, macros y `constexpr` no se interpretan |
| **C** | Medio | `#include`, funciones, control de flujo, `printf/scanf`, estructuras, punteros | Macros, preprocesador condicional, `typedef` complejos y inicializadores designados solo como tokens |
| **HTML** | Medio | Etiquetas de apertura/cierre, atributos, contenido en la misma línea, autocierre | No valida anidamiento; `<script>`/`<style>` no se analizan por dentro; entidades y plantillas se conservan como texto |
| **CSS** | Medio | `@media` y otras at-rules, selectores, declaraciones `propiedad: valor` | Selectores complejos, pseudoclases, anidamiento moderno y `@supports` solo se leen linealmente |
| **SQL** | Medio | `SELECT/INSERT/UPDATE/DELETE/CREATE TABLE`, columnas, `FROM`, `WHERE`, `JOIN`, `GROUP/ORDER` como tokens; `*` protegido | No hay gramática SQL: subconsultas, CTE, funciones de ventana y dialectos se narran en orden, sin validación |
| **PHP** | Medio-Bajo | `<?php`, `echo`, funciones, clases, variables `$`, cadenas y comentarios | HTML mezclado con PHP solo parcialmente; `include/require`, arrays y closures se leen como tokens |
| **JSON** | Medio | Pares clave/valor de nivel superior, objetos y arreglos anidados como valores | No valida el documento; objetos anidados se aplanan en la narración; números y `null` se conservan |
| **XML** | Medio-Bajo | Etiquetas, atributos, contenido y cierre (mismo tratamiento que HTML) | Declaración `<?xml ...?>`, namespaces, CDATA y DTD se conservan como reserva o tokens |
| **Bash** | Medio | Shebang, comandos (`echo`, `set`, `cd`, `grep`…), variables `$`, comentarios, `if/for/fi/done` | Tuberías, redirecciones, `case`, `while` y quoting complejo no se interpretan semánticamente |
| **Texto / desconocido** | Completo como texto | Se conserva el contenido y se lee como prosa; nunca se inventa un lenguaje | No se aplica análisis de código |

---

## 5. Pruebas

### 5.1 Comandos ejecutados

```powershell
dotnet build src/Lector.Core/Lector.Core.csproj
dotnet test  tests/Lector.Core.Tests/Lector.Core.Tests.csproj
dotnet test  tests/Lector.Infrastructure.Tests/Lector.Infrastructure.Tests.csproj
```

### 5.2 Resultados

| Suite | Antes | Ahora | Estado |
|---|---|---|---|
| `Lector.Core.Tests` | 149 | **191** | ✅ 191/191 |
| `Lector.Infrastructure.Tests` | 37 | **38** | ✅ 38/38 |
| Filtro código (`CodeReadingEngineTests` + `RequirementsCoverageTests`) | — | **122** | ✅ 122/122 |
| `Lector.Core` build | 0 errores | **0 errores, 0 advertencias** | ✅ |

### 5.3 Cobertura añadida

- Detección de los 14 lenguajes por contenido y por extensión.
- Confianza, ambigüedad y caída a `text` sin evidencia.
- Prosa con palabras de programación que **no** debe detectarse como SQL.
- `LooksLikeCode` para fragmentos cortos con estructura.
- Pronunciación natural y verbatim de identificadores.
- Símbolos dentro de cadenas y comentarios que no se convierten en operadores.
- `ReadComments` y `ReadStrings` desactivados.
- Modo técnico con símbolos y comillas originales.
- `SymbolExceptions` y `SymbolMode.Verbatim`.
- Expresiones anidadas y precedencia narrada.
- Clases, funciones, condicionales y bucles.
- Comentarios como texto normal.
- Bash, HTML, CSS, JSON y SQL.
- Código incompleto y sintaxis desconocida sin excepciones.
- Fuente larga mediante `ReadAsync`.
- Caché: reutilización, límite, clave por opciones e invalidación al registrar un analizador.

---

## 6. Limitaciones y decisiones

1. **No hay AST real.** El parser es léxico/estructural. Reconoce construcciones
   frecuentes, pero no valida sintaxis ni resuelve tipos. Por eso la matriz habla de
   “nivel heurístico”, no de soporte completo.
2. **No se ejecuta código.** Ni `eval`, ni reflexión, ni compilación. `throw`,
   `rm` o `Console.WriteLine` solo se leen.
3. **Detección heurística.** La extensión y el shebang son evidencias fuertes; el
   contenido se pondera. Un fragmento muy corto sin palabras clave puede quedar como
   `text` en modo automático; en modo código explícito se analiza igualmente.
4. **Ambigüedad deliberada.** `C` y `C++` comparten directivas; `Java` y `C#`
   comparten palabras. Cuando el segundo candidato está cerca, se marca
   `IsAmbiguous` en lugar de afirmar certeza.
5. **CSS/HTML/JSON no son parsers completos.** Se conserva el contenido, pero no se
   valida la estructura ni se ejecutan reglas de estilo.
6. **SQL se narra, no se interpreta.** No hay motor de base de datos ni validación
   de dialectos.
7. **Sin Tree-sitter/Roslyn.** Se mantiene la decisión de ADR-0002: el entorno no
   tiene workloads nativos y la regla del proyecto prohíbe dependencias innecesarias.
   `RegisterAnalyzer` queda como punto de extensión para incorporarlos en el futuro.
8. **Plataformas.** Esta fase solo se verifica en `net10.0` (núcleo e infraestructura).
   No se compiló MAUI/Android ni se probó audio real; esa limitación sigue abierta.

---

## 7. Archivos principales

| Archivo | Cambio |
|---|---|
| `src/Lector.Core/CodeAnalysis/LanguageDetection.cs` | Nuevo: resultado detallado con confianza y ambigüedad |
| `src/Lector.Core/CodeAnalysis/LanguageDetector.cs` | Reescribo: evidencias ponderadas, 14 lenguajes, shebang/extensión, `LooksLikeCode` |
| `src/Lector.Core/CodeAnalysis/Lexer.cs` | Nuevo: tokens, perfiles, cadenas/comentarios indivisibles, agrupación de instrucciones |
| `src/Lector.Core/CodeAnalysis/CodeStructureParser.cs` | Nuevo: parser estructural sobre tokens |
| `src/Lector.Core/CodeAnalysis/StatementNarrator.cs` | Nuevo: narración por construcción |
| `src/Lector.Core/CodeAnalysis/ExpressionNarrator.cs` | Reescribo: narración por tokens, identificadores y operadores |
| `src/Lector.Core/CodeAnalysis/GenericCodeAnalyzer.cs` | Orquesta lexer, parser y narrador |
| `src/Lector.Core/CodeAnalysis/CodeReadingEngine.cs` | Detección detallada, caché LRU, `ReadAsync`, avisos |
| `src/Lector.Core/Abstractions/CodeInterfaces.cs` | `Detection`, `ReadAsync`, `DetectLanguageDetailed` |
| `src/Lector.Core/Configuration/ProcessingOptions.cs` | `FileName`, `IdentifierStyle`, `SymbolMode`, `SymbolExceptions`, `Clone` |
| `src/Lector.Core/Reading/ReadingCoordinator.cs` | Modo automático con umbral y `LooksLikeCode`, opciones clonadas, async |
| `src/Lector.Shared/Enums/Enumerations.cs` | `IdentifierPronunciation` |
| `src/Lector.Infrastructure/Documents/DocumentImporter.cs` | Extensiones `.sh`, `.bash`, `.zsh` |
| `tests/Lector.Core.Tests/CodeReadingEngineTests.cs` | Ampliado a 30+ casos, incluidas teorías |
| `tests/Lector.Core.Tests/RequirementsCoverageTests.cs` | Ajuste de la aserción multilínea al formato actual y casos de declaraciones con modificadores, tipo genérico y arreglo |
| `tests/Lector.Infrastructure.Tests/InfrastructureTests.cs` | Nueva prueba de importación de scripts Bash (`.sh`) |

---

## 8. Conclusión

El analizador ha pasado de “regex sobre líneas” a una cadena léxica y estructural
propia, con detección de lenguaje medible, respeto por cadenas/comentarios, modos de
narración coherentes, caché acotada y lectura asíncrona. La mejora es real y está
probada, pero **no se declara soporte completo de ningún lenguaje**: se trata de un
analizador heurístico, offline y sin ejecución, con las limitaciones enumeradas en la
sección 6.
