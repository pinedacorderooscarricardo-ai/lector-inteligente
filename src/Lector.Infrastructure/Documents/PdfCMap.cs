using System.Globalization;
using System.Text;

namespace Lector.Infrastructure.Documents;

/// <summary>
/// Mapa /ToUnicode de una fuente PDF. Interpreta las secciones codespacerange,
/// bfchar y bfrange y convierte códigos de uno o dos bytes en texto Unicode.
/// Los mapas con códigos de más de dos bytes se consideran no utilizables.
/// </summary>
internal sealed class PdfCMap
{
    private const int MaxEntries = 100_000;
    private const int MaxCodeBytes = 2;
    // Los CMaps reales usan uno o dos codespaces; un número mayor solo añade
    // coste de búsqueda por código y no aporta precisión.
    private const int MaxCodeSpaces = 8;

    private readonly Dictionary<int, string> _map = new();
    private readonly List<CodeSpace> _codeSpaces = new();
    private bool _tooManyCodeSpaces;

    public int Count => _map.Count;

    public static PdfCMap? Parse(string content)
    {
        if (string.IsNullOrEmpty(content))
            return null;

        var map = new PdfCMap();
        var tokens = new Tokenizer(content);
        var section = Section.None;
        string? first = null;
        string? second = null;
        var inArray = false;
        var arrayIndex = 0;
        var rangeLow = 0;
        var rangeBytes = 0;

        while (tokens.Next(out var kind, out var value))
        {
            if (kind == TokenKind.Word)
            {
                switch (value)
                {
                    case "begincodespacerange":
                        section = Section.CodeSpace;
                        first = second = null;
                        break;
                    case "beginbfchar":
                        section = Section.BfChar;
                        first = second = null;
                        break;
                    case "beginbfrange":
                        section = Section.BfRange;
                        first = second = null;
                        inArray = false;
                        break;
                    case "endcodespacerange":
                    case "endbfchar":
                    case "endbfrange":
                        section = Section.None;
                        first = second = null;
                        inArray = false;
                        break;
                }
                continue;
            }

            if (section == Section.CodeSpace && kind == TokenKind.Hex)
            {
                if (first is null)
                {
                    first = value;
                }
                else
                {
                    map.AddCodeSpace(first, value);
                    first = null;
                }
            }
            else if (section == Section.BfChar && kind == TokenKind.Hex)
            {
                if (first is null)
                {
                    first = value;
                }
                else
                {
                    map.AddChar(first, value);
                    first = null;
                }
            }
            else if (section == Section.BfRange)
            {
                if (inArray)
                {
                    if (kind == TokenKind.Hex && rangeLow >= 0)
                    {
                        map.AddRangeCode(rangeLow + arrayIndex, rangeBytes, value);
                        arrayIndex++;
                    }
                    else if (kind == TokenKind.ArrayEnd)
                    {
                        inArray = false;
                        first = second = null;
                    }
                }
                else if (kind == TokenKind.Hex)
                {
                    if (first is null)
                    {
                        first = value;
                    }
                    else if (second is null)
                    {
                        second = value;
                    }
                    else
                    {
                        map.AddRange(first, second, value);
                        first = second = null;
                    }
                }
                else if (kind == TokenKind.ArrayStart && first is not null && second is not null)
                {
                    if (TryParseCode(first, out rangeLow, out rangeBytes) &&
                        TryParseCode(second, out var high, out var highBytes) &&
                        highBytes == rangeBytes && high >= rangeLow &&
                        high - rangeLow < MaxEntries)
                    {
                        inArray = true;
                        arrayIndex = 0;
                    }
                    else
                    {
                        // Rango no utilizable: consumir el array sin añadir entradas.
                        inArray = true;
                        rangeLow = -1;
                        arrayIndex = 0;
                    }
                }
            }
        }

        return map._map.Count > 0 && !map._tooManyCodeSpaces ? map : null;
    }

    /// <summary>Convierte una secuencia de códigos de fuente en texto Unicode.</summary>
    public string Decode(byte[] bytes)
    {
        if (bytes.Length == 0 || _map.Count == 0)
            return string.Empty;

        var sb = new StringBuilder(bytes.Length);
        var index = 0;
        while (index < bytes.Length)
        {
            if (TryDecodeAt(bytes, index, out var consumed, out var text))
            {
                sb.Append(text);
                index += consumed;
            }
            else
            {
                index++;
            }
        }
        return sb.ToString();
    }

    private bool TryDecodeAt(byte[] bytes, int index, out int consumed, out string text)
    {
        consumed = 0;
        text = string.Empty;

        // Los codespaces indican la longitud de cada código. Se prueban de mayor
        // a menor para no partir un código de dos bytes en dos de uno.
        for (var length = MaxCodeBytes; length >= 1; length--)
        {
            if (index + length > bytes.Length)
                continue;

            var code = length == 1
                ? bytes[index]
                : (bytes[index] << 8) | bytes[index + 1];
            if (!IsInCodeSpace(length, code))
                continue;

            consumed = length;
            if (_map.TryGetValue(Key(length, code), out var mapped))
                text = mapped;
            return true;
        }

        // Mapas sin codespace (incompletos): se usa la longitud de las entradas.
        for (var length = MaxCodeBytes; length >= 1; length--)
        {
            if (index + length > bytes.Length)
                continue;

            var code = length == 1
                ? bytes[index]
                : (bytes[index] << 8) | bytes[index + 1];
            if (_map.TryGetValue(Key(length, code), out var mapped))
            {
                consumed = length;
                text = mapped;
                return true;
            }
        }

        return false;
    }

    private bool IsInCodeSpace(int bytes, int code)
    {
        foreach (var space in _codeSpaces)
        {
            if (space.Bytes == bytes && code >= space.Low && code <= space.High)
                return true;
        }
        return false;
    }

    private void AddCodeSpace(string lowHex, string highHex)
    {
        if (!TryParseCode(lowHex, out var low, out var bytes) ||
            !TryParseCode(highHex, out var high, out var highBytes) ||
            bytes != highBytes || high < low)
            return;

        if (_codeSpaces.Count >= MaxCodeSpaces)
        {
            _tooManyCodeSpaces = true;
            return;
        }

        _codeSpaces.Add(new CodeSpace(bytes, low, high));
    }

    private void AddChar(string codeHex, string destinationHex)
    {
        if (!TryParseCode(codeHex, out var code, out var bytes) ||
            !TryParseDestination(destinationHex, out var text))
            return;

        Add(bytes, code, text);
    }

    private void AddRange(string lowHex, string highHex, string destinationHex)
    {
        if (!TryParseCode(lowHex, out var low, out var bytes) ||
            !TryParseCode(highHex, out var high, out var highBytes) ||
            bytes != highBytes || high < low)
            return;

        if ((long)high - low + 1 > MaxEntries)
            return;
        if (!TryParseDestination(destinationHex, out var destination))
            return;

        for (var code = low; code <= high && _map.Count < MaxEntries; code++)
        {
            var offset = code - low;
            var text = offset == 0 ? destination : IncrementLast(destination, offset);
            if (text is null)
                break;
            Add(bytes, code, text);
        }
    }

    private void AddRangeCode(int code, int bytes, string destinationHex)
    {
        if (code < 0 || code > 0xFFFF)
            return;
        if (!TryParseDestination(destinationHex, out var text))
            return;
        Add(bytes, code, text);
    }

    private void Add(int bytes, int code, string text)
    {
        if (_map.Count >= MaxEntries)
            return;
        _map[Key(bytes, code)] = text;
    }

    private static int Key(int bytes, int code) => (bytes << 16) | code;

    private static string? IncrementLast(string text, int offset)
    {
        var chars = text.ToCharArray();
        var last = chars[^1] + offset;
        if (last > char.MaxValue)
            return null;
        chars[^1] = (char)last;
        return new string(chars);
    }

    private static bool TryParseCode(string hex, out int code, out int bytes)
    {
        code = 0;
        bytes = 0;
        if (hex.Length > 1024)
            return false;
        var digits = RemoveWhitespace(hex);
        if (digits.Length is 0 or > 4 || (digits.Length & 1) != 0)
            return false;
        if (!int.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
            return false;
        bytes = digits.Length / 2;
        return true;
    }

    private static bool TryParseDestination(string hex, out string text)
    {
        text = string.Empty;
        if (hex.Length > 1024)
            return false;
        var digits = RemoveWhitespace(hex);
        if (digits.Length == 0 || digits.Length > 128)
            return false;
        if ((digits.Length & 1) != 0)
            digits += "0";
        if (digits.Length % 4 != 0)
            digits = digits.PadLeft(digits.Length + (4 - digits.Length % 4), '0');

        var bytes = new byte[digits.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
        {
            if (!byte.TryParse(digits.AsSpan(i * 2, 2), NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture, out bytes[i]))
                return false;
        }

        text = Encoding.BigEndianUnicode.GetString(bytes);
        return text.Length > 0;
    }

    private static string RemoveWhitespace(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (!char.IsWhiteSpace(c))
                sb.Append(c);
        }
        return sb.ToString();
    }

    private readonly record struct CodeSpace(int Bytes, int Low, int High);

    private enum Section
    {
        None,
        CodeSpace,
        BfChar,
        BfRange
    }

    private enum TokenKind
    {
        End,
        Hex,
        Word,
        ArrayStart,
        ArrayEnd
    }

    /// <summary>
    /// Tokenizador lineal de CMaps: cadenas hexadecimales, palabras y corchetes.
    /// Ignora nombres, comentarios, cadenas literales y diccionarios anidados.
    /// </summary>
    private ref struct Tokenizer
    {
        private readonly string _text;
        private int _position;

        public Tokenizer(string text)
        {
            _text = text;
            _position = 0;
        }

        public bool Next(out TokenKind kind, out string value)
        {
            while (_position < _text.Length)
            {
                var c = _text[_position];
                if (char.IsWhiteSpace(c))
                {
                    _position++;
                    continue;
                }

                if (c == '%')
                {
                    while (_position < _text.Length &&
                           _text[_position] is not '\r' and not '\n')
                        _position++;
                    continue;
                }

                if (c == '<')
                {
                    if (_position + 1 < _text.Length && _text[_position + 1] == '<')
                    {
                        _position += 2;
                        continue;
                    }

                    var start = ++_position;
                    while (_position < _text.Length && _text[_position] != '>')
                        _position++;
                    value = _text[start.._position];
                    if (_position < _text.Length)
                        _position++;
                    kind = TokenKind.Hex;
                    return true;
                }

                if (c == '>')
                {
                    _position++;
                    if (_position < _text.Length && _text[_position] == '>')
                        _position++;
                    continue;
                }

                if (c == '[')
                {
                    _position++;
                    kind = TokenKind.ArrayStart;
                    value = string.Empty;
                    return true;
                }

                if (c == ']')
                {
                    _position++;
                    kind = TokenKind.ArrayEnd;
                    value = string.Empty;
                    return true;
                }

                if (c == '/')
                {
                    _position++;
                    while (_position < _text.Length && !IsDelimiter(_text[_position]))
                        _position++;
                    continue;
                }

                if (c == '(')
                {
                    SkipLiteralString();
                    continue;
                }

                var wordStart = _position;
                while (_position < _text.Length &&
                       !char.IsWhiteSpace(_text[_position]) &&
                       !IsDelimiter(_text[_position]))
                    _position++;

                if (_position == wordStart)
                {
                    _position++;
                    continue;
                }

                value = _text[wordStart.._position];
                kind = TokenKind.Word;
                return true;
            }

            kind = TokenKind.End;
            value = string.Empty;
            return false;
        }

        private void SkipLiteralString()
        {
            var depth = 1;
            _position++;
            while (_position < _text.Length && depth > 0)
            {
                var c = _text[_position++];
                if (c == '\\' && _position < _text.Length)
                {
                    _position++;
                    continue;
                }
                if (c == '(') depth++;
                else if (c == ')') depth--;
            }
        }

        private static bool IsDelimiter(char c) =>
            char.IsWhiteSpace(c) || c is '(' or ')' or '<' or '>' or '[' or ']' or
                '{' or '}' or '/' or '%';
    }
}
