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
  `CodeReadingOptions.Language` (con normalización de alias, p. ej. `"C#"`).

## Reevaluación de Roslyn (2026-12-08)

Se reevaluó adoptar `Microsoft.CodeAnalysis.CSharp` (Roslyn) como analizador
de C# registrado vía `RegisterAnalyzer(ICodeAnalyzer)`. Decisión: **no
adoptarlo por ahora**; se conserva el lexer/parser propio, reforzado en la
auditoría del motor de lectura. Motivos, en orden de peso:

1. **Cobertura parcial del objetivo.** Roslyn solo cubre C#. El objetivo es
   multilingüe (Python, Java, JS/TS, C, C++, HTML, CSS, SQL…): harían falta
   adaptadores por lenguaje igualmente, con lo que el lexer/parser genérico
   seguiría siendo necesario como base y como degradación.
2. **Recuperación ante código incompleto.** El uso real es leer fragmentos
   pegados, a menudo incompletos o con errores. El análisis actual degrada a
   lectura literal controlada por construcción. Un AST de Roslyn exigiría
   además mapear su árbol con tolerancia a errores a narración, trabajo
   equivalente al parser actual sin ganancia clara en ese escenario.
3. **Peso en el núcleo.** `Lector.Core` es `net10.0` puro y se consume desde
   MAUI (Android/Windows). Roslyn añade varios MB y riesgo de advertencias de
   trimming/recorte en Android; el beneficio no compensaba en esta iteración.
4. **Sin red en el entorno.** El paquete no estaba en la caché local de NuGet;
   añadir la dependencia sin poder restaurarla/compilarla en el entorno de
   verificación habría dejado el proyecto sin evidencia.

La puerta queda abierta y ahora es más usable: el motor consulta
`CanAnalyze`, normaliza ids (`LanguageDetector.NormalizeLanguageId`,
admite constructor con `IEnumerable<ICodeAnalyzer>`) y degrada al genérico
si un especialista falla. Si en el futuro la narración de C# complejo
(patrones, consultas, `record` posicional) resulta insuficiente, Roslyn
puede registrarse como especialista sin tocar el resto del sistema.
