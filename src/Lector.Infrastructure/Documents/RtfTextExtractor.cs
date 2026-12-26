namespace Lector.Infrastructure.Documents;

/// <summary>
/// Extrae el texto legible de un documento RTF sin modificar el archivo original.
/// Las secuencias <c>\'hh</c> son bytes en la página de códigos declarada por el
/// documento (<c>\ansicpgN</c>, <c>\ansi</c>, <c>\mac</c>, <c>\pc</c>, <c>\pca</c>):
/// nunca se convierten directamente a <see cref="char"/>, porque un byte 0x93 en
/// Windows-1252 es una comilla tipográfica, no el carácter de control U+0093.
/// Los bytes de una misma secuencia se decodifican juntos, de modo que los juegos
/// multibyte (p. ej. <c>\ansicpg932</c>) también funcionan. Una página desconocida
/// o no disponible en la plataforma degrada a ISO-8859-1 sin lanzar: el documento
/// dañado conserva el texto legible siempre que sea posible.
///
/// Fachada de la extracción: conserva el bucle conductor y la política de
/// cancelación por lotes. El estado del recorrido (pila de grupos, banderas de
/// emisión, bytes pendientes) vive en <see cref="RtfScanner"/>, las páginas de
/// códigos en <see cref="RtfCodePages"/> y la normalización final en
/// <see cref="RtfTextNormalizer"/>.
/// </summary>
internal static class RtfTextExtractor
{
    /// <param name="reinterpretHighCharsAsBytes">
    /// Ruta Latin-1 del importador: los caracteres U+0080..U+00FF son bytes crudos
    /// de la página declarada y se decodifican según ella. En la ruta UTF-8 estricta
    /// ya son caracteres Unicode y se emiten tal cual (reinterpretarlos como bytes
    /// de, por ejemplo, cp932 los destruiría).
    /// </param>
    public static string Extract(string rtf, ImportBudget budget, bool reinterpretHighCharsAsBytes = true,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var sb = new BudgetStringBuilder(budget, rtf.Length / 2);
        var scanner = new RtfScanner(rtf, sb, reinterpretHighCharsAsBytes);

        var index = 0;
        var sinceCancelCheck = 0;
        while (index < rtf.Length)
        {
            // Cancelación cooperativa por lotes: comprobar en cada carácter
            // costaría más que el propio escaneo en un RTF grande.
            if (++sinceCancelCheck >= 65536)
            {
                sinceCancelCheck = 0;
                ct.ThrowIfCancellationRequested();
            }

            switch (rtf[index])
            {
                case '{':
                    scanner.BeginGroup();
                    index++;
                    continue;
                case '}':
                    scanner.EndGroup();
                    index++;
                    continue;
                case '\r':
                case '\n':
                    // Salto crudo dentro del archivo RTF: no es contenido y no
                    // debe partir una secuencia de bytes multibyte a medias.
                    index++;
                    continue;
                case '\\':
                    index = scanner.HandleEscape(index);
                    continue;
            }

            scanner.AppendChar(rtf[index]);
            index++;
        }

        scanner.Finish();
        return RtfTextNormalizer.Normalize(sb.ToString());
    }
}
