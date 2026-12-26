using System.Runtime.InteropServices;
using System.Text;

namespace Lector.Infrastructure.Documents;

/// <summary>
/// Estado del recorrido de un documento RTF: la pila de grupos con su estado
/// (emisión, reserva <c>\ucN</c> y página de códigos), los bytes pendientes de
/// decodificar en la página vigente y las banderas de destino ignorado. El bucle
/// conductor vive en <see cref="RtfTextExtractor"/>; esta clase posee el estado
/// que antes eran variables locales y closures de ese bucle.
/// </summary>
internal sealed class RtfScanner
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

    private readonly string _rtf;
    private readonly BudgetStringBuilder _sb;
    private readonly bool _reinterpretHighCharsAsBytes;
    private readonly Stack<(bool Emit, int Uc, Encoding Encoding)> _stack = new();
    // Los grupos por encima del tope también guardan su estado (de forma
    // acotada): si no, un destino ignorado abierto en desbordamiento dejaba
    // emit=false y se perdía el texto posterior al cerrarlo.
    private readonly Stack<(bool Emit, int Uc, Encoding Encoding)> _overflowStack = new();
    private readonly List<byte> _pending = new();

    private bool _emit = true;
    private int _unicodeSkip = 1;
    private Encoding _encoding = RtfCodePages.GetCodePageEncoding(1252);

    public RtfScanner(string rtf, BudgetStringBuilder sb, bool reinterpretHighCharsAsBytes)
    {
        _rtf = rtf;
        _sb = sb;
        _reinterpretHighCharsAsBytes = reinterpretHighCharsAsBytes;
    }

    public void BeginGroup()
    {
        FlushPending();
        // Tope de profundidad: un archivo manipulado lleno de '{'
        // no debe agotar la memoria apilando tuplas sin cargo.
        if (_stack.Count < MaxGroupDepth)
            _stack.Push((_emit, _unicodeSkip, _encoding));
        else if (_overflowStack.Count < MaxOverflowGroupDepth)
            _overflowStack.Push((_emit, _unicodeSkip, _encoding));
        else
            throw new InvalidDataException("El documento RTF tiene una anidación excesiva.");
    }

    public void EndGroup()
    {
        // Llave sin abrir (documento dañado): se tolera y se sigue.
        FlushPending();
        if (_overflowStack.Count > 0)
            (_emit, _unicodeSkip, _encoding) = _overflowStack.Pop();
        else if (_stack.Count > 0)
            (_emit, _unicodeSkip, _encoding) = _stack.Pop();
    }

    /// <summary>Carácter literal fuera de escape: byte crudo en la página vigente o texto directo.</summary>
    public void AppendChar(char current)
    {
        if (_emit)
        {
            if (_reinterpretHighCharsAsBytes && current is >= '\u0080' and <= '\u00FF')
            {
                // Byte crudo conservado en U+0080..U+00FF (ruta Latin-1 del
                // importador) o carácter latin-1 de un texto ya decodificado:
                // en ambos casos pertenece a la página declarada.
                _pending.Add((byte)current);
                return;
            }

            // Lo pendiente (bytes \'hh) precede a este carácter literal.
            FlushPending();
            _sb.Append(current);
        }
    }

    public void Finish() => FlushPending();

    private void FlushPending()
    {
        if (_pending.Count == 0)
            return;
        // Solo se acumulan bytes con emit activo; al cambiar de estado o de
        // página siempre se vacía antes (ver HandleEscape y las llaves).
        _sb.Append(_encoding.GetString(CollectionsMarshal.AsSpan(_pending)));
        _pending.Clear();
    }

    public int HandleEscape(int index)
    {
        index++; // consume '\'
        if (index >= _rtf.Length)
            return index;

        var next = _rtf[index];

        if (next == '*')
        {
            // Destino que debe ignorarse: \*\fonttbl, \*\pict, etc.
            FlushPending();
            _emit = false;
            return index + 1;
        }

        if (next == '\'')
        {
            if (index + 2 < _rtf.Length &&
                Uri.IsHexDigit(_rtf[index + 1]) && Uri.IsHexDigit(_rtf[index + 2]) &&
                byte.TryParse(_rtf.AsSpan(index + 1, 2), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out var byteValue))
            {
                // No se decodifica aún: bytes consecutivos forman la unidad
                // que la página de códigos espera (multibyte) o caracteres
                // individuales cuyos bytes hay que traducir según la página.
                if (_emit)
                    _pending.Add(byteValue);
                return index + 3;
            }

            // Escape hexadecimal dañado: se descarta \' y el texto siguiente
            // se procesa como literal en lugar de inventar un carácter.
            return index + 1;
        }

        if (!char.IsLetter(next))
        {
            FlushPending();
            if (_emit)
            {
                switch (next)
                {
                    case '~': // espacio inseparable
                        _sb.Append(' ');
                        break;
                    case '-': // guión opcional: solo visible si la línea se parte
                        break;
                    case '_': // guión inseparable
                        _sb.Append('-');
                        break;
                    case '\r':
                    case '\n':
                        // \<CRLF> equivale a \par según la especificación.
                        _sb.Append('\n');
                        break;
                    default: // \{ \} \\ y cualquier otro símbolo: carácter literal
                        _sb.Append(next);
                        break;
                }
            }
            return index + 1;
        }

        var start = index;
        while (index < _rtf.Length && char.IsLetter(_rtf[index]))
            index++;
        var word = _rtf[start..index];

        var negative = index < _rtf.Length && _rtf[index] == '-';
        if (negative) index++;
        var digitsStart = index;
        while (index < _rtf.Length && char.IsDigit(_rtf[index]))
            index++;
        // Solo hay valor si los dígitos forman un entero válido: un número
        // desbordado es un documento dañado, no un cero utilizable. Que haya
        // dígitos sí importa para \uN (su reserva debe saltarse igualmente).
        var digitsPresent = index > digitsStart;
        var parsed = 0;
        var hasValue = digitsPresent &&
            int.TryParse(_rtf[digitsStart..index], out parsed);
        var value = hasValue ? (negative ? -parsed : parsed) : 0;

        // Un espacio tras el control word es solo delimitador, no contenido.
        int ConsumeDelimiter() => index < _rtf.Length && _rtf[index] == ' ' ? index + 1 : index;

        // '\ucN' define cuántos caracteres de reserva siguen a cada '\uN'.
        if (word.Equals("uc", StringComparison.OrdinalIgnoreCase) && hasValue)
        {
            _unicodeSkip = Math.Max(0, value);
            return ConsumeDelimiter();
        }

        // '\uN?' → unidad UTF-16 con carácter de sustitución opcional. Se añade
        // como char para que los pares sustitutos (emoji) se recompongan solos.
        if (word.Equals("u", StringComparison.OrdinalIgnoreCase) && digitsPresent)
        {
            FlushPending();
            if (_emit && hasValue)
            {
                var code = value < 0 ? value + 65536 : value;
                if (code is >= 0 and <= 0xFFFF)
                    _sb.Append((char)code);
            }

            index = ConsumeDelimiter();
            return SkipFallback(_rtf, index, _unicodeSkip);
        }

        // '\binN': N bytes binarios siguen al delimitador. Se saltan sin
        // interpretar (un '{' binario dentro de un \pict no debe tocar la
        // pila ni filtrar basura). En la ruta de bytes 1 char = 1 byte.
        // La resta evita el desbordamiento de index + N con valores enormes.
        if (word.Equals("bin", StringComparison.OrdinalIgnoreCase) && hasValue && value >= 0)
        {
            index = ConsumeDelimiter();
            return value > _rtf.Length - index ? _rtf.Length : index + value;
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
            _encoding = RtfCodePages.GetCodePageEncoding(codePage);
            return ConsumeDelimiter();
        }

        // Destinos cuyo contenido SÍ es texto legible aunque lleguen con \*:
        // el texto de formas (shptext) y la versión Unicode de \upr (\ud).
        // En \upr se suprime el grupo ANSI hasta que aparece \*\ud.
        if (word.Equals("shptext", StringComparison.OrdinalIgnoreCase) ||
            word.Equals("ud", StringComparison.OrdinalIgnoreCase))
        {
            _emit = true;
            return ConsumeDelimiter();
        }
        if (word.Equals("upr", StringComparison.OrdinalIgnoreCase))
        {
            _emit = false;
            return ConsumeDelimiter();
        }

        if (IgnoredDestinations.Contains(word))
        {
            FlushPending();
            _emit = false;
            return index;
        }

        if (_emit)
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
                _sb.Append('\n');
            }
            else if (word.Equals("cell", StringComparison.OrdinalIgnoreCase) ||
                     word.Equals("nestcell", StringComparison.OrdinalIgnoreCase) ||
                     word.Equals("tab", StringComparison.OrdinalIgnoreCase))
            {
                FlushPending();
                _sb.Append('\t');
            }
            else if (word.Equals("emdash", StringComparison.OrdinalIgnoreCase))
            {
                FlushPending();
                _sb.Append('—');
            }
            else if (word.Equals("endash", StringComparison.OrdinalIgnoreCase))
            {
                FlushPending();
                _sb.Append('–');
            }
            else if (word.Equals("bullet", StringComparison.OrdinalIgnoreCase))
            {
                FlushPending();
                _sb.Append('•');
            }
            else if (word.Equals("lquote", StringComparison.OrdinalIgnoreCase))
            {
                FlushPending();
                _sb.Append('‘');
            }
            else if (word.Equals("rquote", StringComparison.OrdinalIgnoreCase))
            {
                FlushPending();
                _sb.Append('’');
            }
            else if (word.Equals("ldblquote", StringComparison.OrdinalIgnoreCase))
            {
                FlushPending();
                _sb.Append('“');
            }
            else if (word.Equals("rdblquote", StringComparison.OrdinalIgnoreCase))
            {
                FlushPending();
                _sb.Append('”');
            }
        }

        return ConsumeDelimiter();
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
}
