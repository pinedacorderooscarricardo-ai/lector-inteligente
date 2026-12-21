using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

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
/// </summary>
internal static class RtfTextExtractor
{
    private static readonly HashSet<string> IgnoredDestinations = new(StringComparer.OrdinalIgnoreCase)
    {
        "fonttbl", "colortbl", "stylesheet", "info", "pict", "object", "objdata", "datastore",
        "header", "footer", "headerl", "headerr", "footerl", "footerr", "headerf", "footerf",
        "listtable", "listoverridetable", "liststyles", "generator", "rsidtbl", "themedata",
        "xmlnstbl", "fldinst", "filetbl", "revtbl"
    };

    /// <summary>Tope de grupos anidados conservados en la pila (los demás se atraviesan sin estado).</summary>
    private const int MaxGroupDepth = 512;

    // Tope duro de los grupos en desbordamiento con estado guardado (~24 bytes
    // cada uno): más allá se rechaza el documento en vez de arriesgar memoria.
    private const int MaxOverflowGroupDepth = 8192;

    // Caché acotada: la página la declara el documento, así que sin tope crecería
    // durante toda la vida del proceso con cada \ansicpg distinto.
    private const int MaxCachedEncodings = 64;
    private static readonly ConcurrentDictionary<int, Encoding> EncodingsByCodePage = new();
    private static readonly Lazy<bool> ProviderRegistered = new(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return true;
    });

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
        var stack = new Stack<(bool Emit, int Uc, Encoding Encoding)>();
        // Los grupos por encima del tope también guardan su estado (de forma
        // acotada): si no, un destino ignorado abierto en desbordamiento dejaba
        // emit=false y se perdía el texto posterior al cerrarlo.
        var overflowStack = new Stack<(bool Emit, int Uc, Encoding Encoding)>();
        var emit = true;
        var unicodeSkip = 1;
        var encoding = GetCodePageEncoding(1252);
        var pending = new List<byte>();

        void FlushPending()
        {
            if (pending.Count == 0)
                return;
            // Solo se acumulan bytes con emit activo; al cambiar de estado o de
            // página siempre se vacía antes (ver HandleEscape y las llaves).
            sb.Append(encoding.GetString(CollectionsMarshal.AsSpan(pending)));
            pending.Clear();
        }

        int HandleEscape(int index)
        {
            index++; // consume '\'
            if (index >= rtf.Length)
                return index;

            var next = rtf[index];

            if (next == '*')
            {
                // Destino que debe ignorarse: \*\fonttbl, \*\pict, etc.
                FlushPending();
                emit = false;
                return index + 1;
            }

            if (next == '\'')
            {
                if (index + 2 < rtf.Length &&
                    Uri.IsHexDigit(rtf[index + 1]) && Uri.IsHexDigit(rtf[index + 2]) &&
                    byte.TryParse(rtf.AsSpan(index + 1, 2), System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture, out var byteValue))
                {
                    // No se decodifica aún: bytes consecutivos forman la unidad
                    // que la página de códigos espera (multibyte) o caracteres
                    // individuales cuyos bytes hay que traducir según la página.
                    if (emit)
                        pending.Add(byteValue);
                    return index + 3;
                }

                // Escape hexadecimal dañado: se descarta \' y el texto siguiente
                // se procesa como literal en lugar de inventar un carácter.
                return index + 1;
            }

            if (!char.IsLetter(next))
            {
                FlushPending();
                if (emit)
                {
                    switch (next)
                    {
                        case '~': // espacio inseparable
                            sb.Append(' ');
                            break;
                        case '-': // guión opcional: solo visible si la línea se parte
                            break;
                        case '_': // guión inseparable
                            sb.Append('-');
                            break;
                        case '\r':
                        case '\n':
                            // \<CRLF> equivale a \par según la especificación.
                            sb.Append('\n');
                            break;
                        default: // \{ \} \\ y cualquier otro símbolo: carácter literal
                            sb.Append(next);
                            break;
                    }
                }
                return index + 1;
            }

            var start = index;
            while (index < rtf.Length && char.IsLetter(rtf[index]))
                index++;
            var word = rtf[start..index];

            var negative = index < rtf.Length && rtf[index] == '-';
            if (negative) index++;
            var digitsStart = index;
            while (index < rtf.Length && char.IsDigit(rtf[index]))
                index++;
            // Solo hay valor si los dígitos forman un entero válido: un número
            // desbordado es un documento dañado, no un cero utilizable. Que haya
            // dígitos sí importa para \uN (su reserva debe saltarse igualmente).
            var digitsPresent = index > digitsStart;
            var parsed = 0;
            var hasValue = digitsPresent &&
                int.TryParse(rtf[digitsStart..index], out parsed);
            var value = hasValue ? (negative ? -parsed : parsed) : 0;

            // Un espacio tras el control word es solo delimitador, no contenido.
            int ConsumeDelimiter() => index < rtf.Length && rtf[index] == ' ' ? index + 1 : index;

            // '\ucN' define cuántos caracteres de reserva siguen a cada '\uN'.
            if (word.Equals("uc", StringComparison.OrdinalIgnoreCase) && hasValue)
            {
                unicodeSkip = Math.Max(0, value);
                return ConsumeDelimiter();
            }

            // '\uN?' → unidad UTF-16 con carácter de sustitución opcional. Se añade
            // como char para que los pares sustitutos (emoji) se recompongan solos.
            if (word.Equals("u", StringComparison.OrdinalIgnoreCase) && digitsPresent)
            {
                FlushPending();
                if (emit && hasValue)
                {
                    var code = value < 0 ? value + 65536 : value;
                    if (code is >= 0 and <= 0xFFFF)
                        sb.Append((char)code);
                }

                index = ConsumeDelimiter();
                return SkipFallback(rtf, index, unicodeSkip);
            }

            // '\binN': N bytes binarios siguen al delimitador. Se saltan sin
            // interpretar (un '{' binario dentro de un \pict no debe tocar la
            // pila ni filtrar basura). En la ruta de bytes 1 char = 1 byte.
            // La resta evita el desbordamiento de index + N con valores enormes.
            if (word.Equals("bin", StringComparison.OrdinalIgnoreCase) && hasValue && value >= 0)
            {
                index = ConsumeDelimiter();
                return value > rtf.Length - index ? rtf.Length : index + value;
            }

            // Declaraciones de codificación: cambian la interpretación de los
            // \'hh siguientes. Se vacía lo pendiente con la página anterior.
            // (\ansicpg0 significa «página ANSI por defecto del sistema»: 1252.)
            int? declaredCodePage = null;
            if (word.Equals("ansicpg", StringComparison.OrdinalIgnoreCase) && hasValue)
                declaredCodePage = value == 0 ? 1252 : value;
            else if (word.Equals("ansi", StringComparison.OrdinalIgnoreCase))
                declaredCodePage = 1252;
            else if (word.Equals("mac", StringComparison.OrdinalIgnoreCase))
                declaredCodePage = 10000;
            else if (word.Equals("pc", StringComparison.OrdinalIgnoreCase))
                declaredCodePage = 437;
            else if (word.Equals("pca", StringComparison.OrdinalIgnoreCase))
                declaredCodePage = 850;
            if (declaredCodePage is int codePage)
            {
                FlushPending();
                encoding = GetCodePageEncoding(codePage);
                return ConsumeDelimiter();
            }

            // Destinos cuyo contenido SÍ es texto legible aunque lleguen con \*:
            // el texto de formas (shptext) y la versión Unicode de \upr (\ud).
            // En \upr se suprime el grupo ANSI hasta que aparece \*\ud.
            if (word.Equals("shptext", StringComparison.OrdinalIgnoreCase) ||
                word.Equals("ud", StringComparison.OrdinalIgnoreCase))
            {
                emit = true;
                return ConsumeDelimiter();
            }
            if (word.Equals("upr", StringComparison.OrdinalIgnoreCase))
            {
                emit = false;
                return ConsumeDelimiter();
            }

            if (IgnoredDestinations.Contains(word))
            {
                FlushPending();
                emit = false;
                return index;
            }

            if (emit)
            {
                if (word.Equals("par", StringComparison.OrdinalIgnoreCase) ||
                    word.Equals("line", StringComparison.OrdinalIgnoreCase) ||
                    word.Equals("row", StringComparison.OrdinalIgnoreCase) ||
                    word.Equals("nestrow", StringComparison.OrdinalIgnoreCase) ||
                    word.Equals("sect", StringComparison.OrdinalIgnoreCase) ||
                    word.Equals("column", StringComparison.OrdinalIgnoreCase) ||
                    word.Equals("page", StringComparison.OrdinalIgnoreCase))
                {
                    FlushPending();
                    sb.Append('\n');
                }
                else if (word.Equals("cell", StringComparison.OrdinalIgnoreCase) ||
                         word.Equals("nestcell", StringComparison.OrdinalIgnoreCase) ||
                         word.Equals("tab", StringComparison.OrdinalIgnoreCase))
                {
                    FlushPending();
                    sb.Append('\t');
                }
                else if (word.Equals("emdash", StringComparison.OrdinalIgnoreCase))
                {
                    FlushPending();
                    sb.Append('—');
                }
                else if (word.Equals("endash", StringComparison.OrdinalIgnoreCase))
                {
                    FlushPending();
                    sb.Append('–');
                }
                else if (word.Equals("bullet", StringComparison.OrdinalIgnoreCase))
                {
                    FlushPending();
                    sb.Append('•');
                }
                else if (word.Equals("lquote", StringComparison.OrdinalIgnoreCase))
                {
                    FlushPending();
                    sb.Append('‘');
                }
                else if (word.Equals("rquote", StringComparison.OrdinalIgnoreCase))
                {
                    FlushPending();
                    sb.Append('’');
                }
                else if (word.Equals("ldblquote", StringComparison.OrdinalIgnoreCase))
                {
                    FlushPending();
                    sb.Append('“');
                }
                else if (word.Equals("rdblquote", StringComparison.OrdinalIgnoreCase))
                {
                    FlushPending();
                    sb.Append('”');
                }
            }

            return ConsumeDelimiter();
        }

        var index2 = 0;
        var sinceCancelCheck = 0;
        while (index2 < rtf.Length)
        {
            // Cancelación cooperativa por lotes: comprobar en cada carácter
            // costaría más que el propio escaneo en un RTF grande.
            if (++sinceCancelCheck >= 65536)
            {
                sinceCancelCheck = 0;
                ct.ThrowIfCancellationRequested();
            }

            var current = rtf[index2];
            switch (current)
            {
                case '{':
                    FlushPending();
                    // Tope de profundidad: un archivo manipulado lleno de '{'
                    // no debe agotar la memoria apilando tuplas sin cargo.
                    if (stack.Count < MaxGroupDepth)
                        stack.Push((emit, unicodeSkip, encoding));
                    else if (overflowStack.Count < MaxOverflowGroupDepth)
                        overflowStack.Push((emit, unicodeSkip, encoding));
                    else
                        throw new InvalidDataException("El documento RTF tiene una anidación excesiva.");
                    index2++;
                    continue;
                case '}':
                    // Llave sin abrir (documento dañado): se tolera y se sigue.
                    FlushPending();
                    if (overflowStack.Count > 0)
                        (emit, unicodeSkip, encoding) = overflowStack.Pop();
                    else if (stack.Count > 0)
                        (emit, unicodeSkip, encoding) = stack.Pop();
                    index2++;
                    continue;
                case '\r':
                case '\n':
                    // Salto crudo dentro del archivo RTF: no es contenido y no
                    // debe partir una secuencia de bytes multibyte a medias.
                    index2++;
                    continue;
                case '\\':
                    index2 = HandleEscape(index2);
                    continue;
            }

            if (emit)
            {
                if (reinterpretHighCharsAsBytes && current is >= '\u0080' and <= '\u00FF')
                {
                    // Byte crudo conservado en U+0080..U+00FF (ruta Latin-1 del
                    // importador) o carácter latin-1 de un texto ya decodificado:
                    // en ambos casos pertenece a la página declarada.
                    pending.Add((byte)current);
                }
                else
                {
                    // Lo pendiente (bytes \'hh) precede a este carácter literal.
                    FlushPending();
                    sb.Append(current);
                }
            }
            index2++;
        }

        FlushPending();
        return Normalize(sb.ToString());
    }

    /// <summary>
    /// Salta los caracteres de reserva que siguen a un <c>\uN</c>, con la
    /// semántica de la especificación: un <c>\'hh</c>, un símbolo de control o un
    /// control word (con su parámetro y delimitador) cuentan como un carácter;
    /// <c>\binN</c> cuenta como uno incluyendo sus datos. Los CR/LF crudos no
    /// cuentan y un <c>{</c>/<c>}</c> termina el salto sin consumirse (la reserva
    /// ya terminó: tragar la llave rompería la pila de grupos).
    /// </summary>
    private static int SkipFallback(string rtf, int index, int count)
    {
        var skipped = 0;
        while (skipped < count && index < rtf.Length)
        {
            var current = rtf[index];
            if (current is '{' or '}')
                break;
            if (current is '\r' or '\n')
            {
                index++;
                continue;
            }

            if (current != '\\')
            {
                index++;
                skipped++;
                continue;
            }

            if (index + 1 >= rtf.Length)
            {
                index++;
                skipped++;
                break;
            }

            var next = rtf[index + 1];
            if (next == '\'')
            {
                // Escape hexadecimal: un carácter aunque ocupe cuatro posiciones.
                index = index + 3 < rtf.Length &&
                        Uri.IsHexDigit(rtf[index + 2]) && Uri.IsHexDigit(rtf[index + 3])
                    ? index + 4
                    : index + 2;
                skipped++;
                continue;
            }

            if (!char.IsLetter(next))
            {
                // Símbolo de control (\~, \{, \\…): un carácter.
                index += 2;
                skipped++;
                continue;
            }

            // Control word: palabra, signo y dígitos opcionales, un espacio
            // delimitador y, en \binN, sus N bytes de datos.
            var wordStart = index + 1;
            index = wordStart;
            while (index < rtf.Length && char.IsLetter(rtf[index]))
                index++;
            var word = rtf[wordStart..index];
            if (index < rtf.Length && rtf[index] == '-')
                index++;
            var digitsStart = index;
            while (index < rtf.Length && char.IsDigit(rtf[index]))
                index++;
            var binCount = word.Equals("bin", StringComparison.OrdinalIgnoreCase) &&
                           index > digitsStart &&
                           int.TryParse(rtf[digitsStart..index], out var parsed) && parsed >= 0
                ? parsed
                : 0;
            if (index < rtf.Length && rtf[index] == ' ')
                index++;
            if (binCount > 0)
                index = binCount > rtf.Length - index ? rtf.Length : index + binCount;
            skipped++;
        }
        return index;
    }

    /// <summary>
    /// Codificación de una página declarada, cacheada. Registrar el proveedor de
    /// páginas es un proceso global de una sola vez; si la plataforma no conoce
    /// la página se degrada a ISO-8859-1 (nunca lanza sobre un documento dañado).
    /// </summary>
    private static Encoding GetCodePageEncoding(int codePage)
    {
        if (EncodingsByCodePage.TryGetValue(codePage, out var cached))
            return cached;

        // Registro único del proveedor de páginas (Lazy es seguro entre hilos).
        _ = ProviderRegistered.Value;

        Encoding encoding;
        try
        {
            encoding = Encoding.GetEncoding(codePage);
        }
        catch (ArgumentException)
        {
            return Encoding.Latin1;
        }
        catch (NotSupportedException)
        {
            return Encoding.Latin1;
        }

        // Una página inválida no se cachea, y la caché no crece sin límite.
        if (EncodingsByCodePage.Count < MaxCachedEncodings)
            EncodingsByCodePage.TryAdd(codePage, encoding);
        return encoding;
    }

    /// <summary>
    /// Recorta las líneas vacías iniciales/finales y el espacio al final de cada
    /// línea en un solo recorrido (sin copiar arrays por línea: un documento con
    /// miles de <c>\par</c> iniciales no debe degradar en cuadrático). Los
    /// surrogados sin pareja que pueda dejar un <c>\uN</c> dañado se sustituyen
    /// por U+FFFD para no entregar un string inválido al motor de voz.
    /// </summary>
    private static string Normalize(string text)
    {
        var start = 0;
        var end = text.Length;
        while (start < end && text[start] == '\n')
            start++;
        while (end > start && text[end - 1] == '\n')
            end--;
        if (start >= end)
            return string.Empty;

        var sb = new StringBuilder(end - start);
        var lineStart = start;
        for (var i = start; i <= end; i++)
        {
            if (i != end && text[i] != '\n')
                continue;
            var lineEnd = i;
            while (lineEnd > lineStart && text[lineEnd - 1] is ' ' or '\t' or '\r')
                lineEnd--;
            sb.Append(text, lineStart, lineEnd - lineStart);
            if (i < end)
                sb.Append('\n');
            lineStart = i + 1;
        }

        return ReplaceLoneSurrogates(sb.ToString());
    }

    private static string ReplaceLoneSurrogates(string text)
    {
        var hasSurrogate = false;
        foreach (var c in text)
        {
            if (char.IsSurrogate(c))
            {
                hasSurrogate = true;
                break;
            }
        }
        if (!hasSurrogate)
            return text;

        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    sb.Append(c);
                    sb.Append(text[++i]);
                }
                else
                {
                    sb.Append('\uFFFD');
                }
            }
            else if (char.IsLowSurrogate(c))
            {
                sb.Append('\uFFFD');
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }
}
