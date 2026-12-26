# ADR-0005: Descomposición interna de extractores de documentos y narrador de sentencias

- **Estado:** Aceptado e implementado
- **Fecha:** 2026-12-25
- **Contexto:** continúa el criterio del ADR-0004; medición por clase (uniendo
  parciales) previa al cambio: `PdfTextExtractor` 1.286 líneas en 7 parciales,
  `RtfTextExtractor` 542 líneas con un método `Extract` de 313, y
  `StatementNarrator` 947 líneas en 6 parciales.

## Contexto

Las tres clases más cargadas que quedaban tras los refactors de Presentation,
audio y analizador mezclaban responsabilidades dentro de una sola clase, aunque
ya estuvieran repartidas en archivos `partial`. En PDF conviven la sintaxis de
objetos, la descompresión, los mapas de fuentes, los tokens y la interpretación
de operadores de contenido; en RTF, el bucle conductor, la pila de grupos, las
páginas de códigos y la normalización final; en el narrador, el despacho por
tipo de sentencia convive con los cinco manejadores y sus ayudantes. Sus
contratos, en cambio, son estables: `PdfTextExtractor.Extract`,
`RtfTextExtractor.Extract` y `StatementNarrator.Narrate` no cambian y ninguna
prueba llega a sus miembros privados (sin reflexión).

## Decisión

Mantener las tres clases como fachadas internas con las mismas firmas y extraer
la implementación a colaboradores con una responsabilidad cada una, siguiendo el
patrón del ADR-0004 (`LocalStore`):

1. **PDF** (`src/Lector.Infrastructure/Documents/Pdf/`): `PdfDictionaryReader`
   (primitivas de sintaxis de objetos), `PdfObjectReader` con `PdfObject`
   (índice de objetos y /ObjStm), `PdfInflater` (descompresión con topes),
   `PdfContentLexer` (tokens de flujos de contenido), `PdfContentInterpreter`
   (operadores de texto y emisión) y `PdfFontCatalog` con `FontMaps` (fuentes
   Type0, CMaps y asociación página→recursos). La fachada conserva
   `Extract`, la enumeración de flujos, la conversión de codificaciones y la
   normalización de líneas.
2. **RTF** (`src/Lector.Infrastructure/Documents/`): `RtfScanner` (estado del
   recorrido: pila de grupos, banderas de emisión, bytes pendientes y saltos de
   reserva), `RtfCodePages` (registro del proveedor y caché de páginas) y
   `RtfTextNormalizer` (recorte de líneas y surrogados sin pareja). La fachada
   conserva el bucle conductor y la política de cancelación por lotes.
3. **Narrador** (`src/Lector.Core/CodeAnalysis/Narration/`):
   `DeclarationNarrator`, `ControlFlowNarrator`, `AssignmentNarrator`,
   `MarkupNarrator` y `NarrationHelpers`, todos `internal static`, más
   `NarrationContext` como tipo propio. La fachada conserva `Narrate` (el
   despacho), el comentario final y el caso sin interpretación.

Regla de dependencias entre colaboradores (sin ciclos y sin llamadas de vuelta a
la fachada): `DictionaryReader` es la base; `ObjectReader`, `ContentLexer` e
`Inflater` dependen de ella; `ContentInterpreter` y `FontCatalog` se apoyan en
las anteriores; las fachadas orquestan.

## Consecuencias

- Positivo: cada archivo cabe en una lectura y cada responsabilidad se prueba o
  revisa sin cargar con el resto del extractor; el despacho del narrador queda
  separado de las plantillas de cada tipo de sentencia.
- Positivo: no cambia ninguna firma observable ni ninguna prueba; los
  colaboradores son `internal` y ningún test accede a ellos por reflexión.
- Negativo: hay más archivos y llamadas internas; se acepta por el mismo motivo
  que en el ADR-0004.
- Neutro: la regla de crecimiento es la del ADR-0004 — cada responsabilidad
  nueva va a su colaborador, no de vuelta a la fachada.
