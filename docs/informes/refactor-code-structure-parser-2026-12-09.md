# Refactorización de CodeStructureParser (PROMPT 05)

**Fecha:** 2026-12-09
**Alcance:** módulos grandes del análisis de código, priorizando
`src/Lector.Core/CodeAnalysis/CodeStructureParser.cs`.
**Validación:** 4 suites en verde (657/657) y build de Core con 0 advertencias.

## 1. Diagnóstico inicial

Un único `static class` de **1995 líneas** con `ParsedStatement` de 26 parámetros y
métodos muy largos (`Classify` 285 líneas, `Parse` 200, `TryFunction` 166,
`TryProperty` 100, `TryHtml` 71). Mezclaba coordinación, reconocimiento léxico de
tipos, funciones, declaraciones, control de flujo, HTML/CSS/SQL/JSON, expresiones,
decoradores, comentarios y utilidades de tokens. `TrimQuotes` era código muerto.

## 2. Arquitectura resultante

14 módulos en `src/Lector.Core/CodeAnalysis/`:

| Módulo | Responsabilidad | Líneas |
|---|---|---:|
| `CodeStructureParser.cs` | Coordinador: `Parse`, profundidad, inline suites, despacho | 448 |
| `TokenSpan.cs` | Utilidades puras de tokens | 141 |
| `TypeSyntax.cs` | Reconocimiento de tipos, nombres y firmas | 139 |
| `FunctionParser.cs` | Funciones, métodos, lambdas y parámetros | 233 |
| `DeclarationParser.cs` | Clases y miembros, variables, asignaciones | 343 |
| `ControlFlowParser.cs` | Condicionales, bucles, excepciones, retorno, switch | 155 |
| `MarkupParser.cs` | HTML/XML y doctype | 98 |
| `StyleSheetParser.cs` | CSS | 33 |
| `SqlStatementParser.cs` | SQL y evidencia | 57 |
| `ExpressionStatementParser.cs` | Expresiones, llamadas y literales | 144 |
| `DecoratorDirectiveParser.cs` | Decoradores, atributos, directivas, imports | 149 |
| `CommentTextNormalizer.cs` | Limpieza de comentarios | 46 |
| `CodeVocabulary.cs` | Conjuntos de palabras y prefijo de cadenas | 52 |
| `ParsedStatement.cs` | Modelo de salida (sin cambios de forma) | 30 |

**CodeStructureParser: 1995 → 448 líneas (−77,5 %). Classify: 285 → 123.**
Total del área: 2068 líneas (cabeceras de clase nuevas; −14 de código muerto).

## 3. Contrato preservado

Misma firma de `Parse`, mismos campos y orden de `ParsedStatement`, mismo
vocabulario de `Kind`, mismo orden de emisión y `Depth`, misma visibilidad
`internal` + `InternalsVisibleTo`.

## 4. Duplicaciones eliminadas

- Prefijo de cadenas `"rRbBuUfF$@"` centralizado en `CodeVocabulary` y usado por
  Lexer, ExpressionNarrator y el parser.
- `TrimQuotes` sin uso, eliminado.
- No se unificaron equilibrios de delimitadores ni lectura de cadenas con semánticas
  distintas: hacerlo cambiaría comportamiento.

## 5. Pruebas y compilación

| Comprobación | Resultado |
|---|---|
| `Lector.Core.Tests` | 426/426 |
| `Lector.Infrastructure.Tests` | 139/139 |
| `Lector.Cli.Tests` | 23/23 |
| `Lector.App.Tests` | 69/69 |
| **Total** | **657/657** |
| Build Core | 0 advertencias, 0 errores |

Migración en 3 pasos, cada uno con suite de Core en verde antes de continuar.

## 6. Pendientes

- `Parse` sigue con 200 líneas (bucle coordinador con estado mutable; partirlo
  arriesga el orden de emisión y `Depth`).
- `TryFunction` (166) y `TryProperty` (100) siguen siendo grandes aunque cohesivos.
- Los módulos nuevos no tienen pruebas unitarias directas: los cubren las 426 de Core.
- No se compiló MAUI (no era necesario para un refactor de Core) ni se hizo
  comparación diferencial old-vs-new sobre un corpus.
