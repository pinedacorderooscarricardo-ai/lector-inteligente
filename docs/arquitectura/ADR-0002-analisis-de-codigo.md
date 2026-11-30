# ADR-0002: Análisis de código sin dependencias nativas (Tree-sitter)

- **Estado:** Aceptado (con limitación documentada)
- **Fecha:** 2026-11-21

## Contexto

El documento maestro propone Tree-sitter y analizadores específicos para interpretar
código fuente, con una lista de 14 lenguajes. En el entorno inicial no hay SDK,
workloads ni herramientas de compilación nativa, y la regla 8 del documento exige
no introducir dependencias innecesarias.

## Decisión

Implementar `GenericCodeAnalyzer`, un analizador léxico/estructural con un lexer
manual basado en tablas (`Lexer.cs`) y reglas por construcción, sin AST. Las
expresiones regulares generadas se usan solo en la detección heurística de
lenguaje (`LanguageDetector`), no en el análisis del código:

- detección heurística de lenguaje (`LanguageDetector`, `[GeneratedRegex]`);
- interpretación de asignaciones, funciones, clases, condicionales, bucles,
  retornos, importaciones, comentarios, cadenas, operadores, SQL, HTML y CSS;
- degradación controlada a `CodeReadingMode.TechnicalFallback` para estructuras
  no reconocidas, sin inventar explicaciones;
- punto de extensión `CodeReadingEngine.RegisterAnalyzer(ICodeAnalyzer)` para
  incorporar analizadores Tree-sitter cuando el entorno lo permita.

El código del usuario **nunca se ejecuta**: solo se lee como texto.

## Consecuencias

- Positivo: el núcleo se compila y prueba con un SDK estándar, sin binarios nativos
  por lenguaje ni paquetes adicionales.
- Positivo: funciona con código incompleto y con errores sintácticos.
- Negativo: la precisión es inferior a un AST real en construcciones anidadas
  complejas. Esto se documenta como limitación, no se simula como funcionalidad completa.
- Negativo: la detección de lenguaje es heurística; se puede forzar con
  `CodeReadingOptions.Language`.
