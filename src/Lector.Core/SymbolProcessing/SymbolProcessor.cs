using System.Text;
using System.Text.RegularExpressions;
using Lector.Core.Abstractions;
using Lector.Core.Configuration;
using Lector.Core.TextProcessing;
using Lector.Shared.Enums;

namespace Lector.Core.SymbolProcessing;

/// <summary>
/// Procesa símbolos preservando URLs, correos, identificadores, números decimales,
/// negativos, versiones y cadenas entre comillas. Nunca une palabras al eliminar un
/// símbolo y evita espacios duplicados.
/// </summary>
public sealed partial class SymbolProcessor : ISymbolProcessor
{
    public string Process(string text, SymbolProcessingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        options ??= new SymbolProcessingOptions();
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        // En Verbatim ningún token se transforma, y sin ningún símbolo del
        // catálogo tampoco puede haber transformación: la salida es exactamente
        // el mismo colapso de espacios que produce el recorrido general, pero
        // sin tokenizar el documento ni enlazar vecinos.
        if (options.Mode == SymbolMode.Verbatim ||
            text.AsSpan().IndexOfAny(SymbolCatalog.SearchableSymbols) < 0)
            return TextNormalization.CollapseWhitespace(text);

        var result = new StringBuilder(text.Length + 64);
        var previousWasSpace = false;

        List<Token> tokens;
        try
        {
            tokens = Tokenize(text);
        }
        catch (RegexMatchTimeoutException ex)
        {
            // Entrada adversaria: se devuelve el texto original sin interpretar.
            RegexSafety.Report(ex, nameof(SymbolProcessor));
            return text;
        }

        foreach (var token in tokens)
        {
            var spoken = Transform(token, options);
            if (string.IsNullOrEmpty(spoken))
            {
                // Al eliminar un símbolo entre dos palabras, se inserta un espacio
                // para evitar que se unan accidentalmente.
                if (NeedsSeparator(result, previousWasSpace))
                {
                    result.Append(' ');
                    previousWasSpace = true;
                }
                continue;
            }

            foreach (var c in spoken)
            {
                if (char.IsWhiteSpace(c))
                {
                    if (!previousWasSpace)
                    {
                        result.Append(' ');
                        previousWasSpace = true;
                    }
                }
                else
                {
                    result.Append(c);
                    previousWasSpace = false;
                }
            }
        }

        return TextNormalization.CollapseWhitespace(result.ToString());
    }

    private static bool NeedsSeparator(StringBuilder builder, bool previousWasSpace)
    {
        if (builder.Length == 0 || previousWasSpace)
            return false;
        return !char.IsWhiteSpace(builder[^1]);
    }

    private static string Transform(Token token, SymbolProcessingOptions options)
    {
        // Algunos símbolos del catálogo son letras Unicode (p. ej. π) y el tokenizer
        // los clasifica como palabra. Se tratan como símbolos cuando son un solo
        // carácter y están definidos en el catálogo.
        if (token.Kind == TokenKind.Word && token.Value.Length == 1 &&
            SymbolCatalog.TryGet(token.Value[0], out _))
        {
            token = new Token(TokenKind.Symbol, token.Value, token.Previous, token.Next);
        }

        // Los fragmentos protegidos y la puntuación de pausa nunca se modifican.
        if (token.Kind is TokenKind.Protected or TokenKind.Word or TokenKind.Number or TokenKind.Pause)
            return token.Value;

        if (token.Kind != TokenKind.Symbol || token.Value.Length != 1)
            return token.Value;

        var symbol = token.Value[0];

        // Excepciones configurables: se pronuncian literalmente.
        if (options.Exceptions.Contains(token.Value))
            return SymbolCatalog.TryGet(symbol, out var exc)
                ? exc.Literal(options.Culture)
                : $" {token.Value} ";

        if (!SymbolCatalog.TryGet(symbol, out var definition))
            return token.Value;

        return options.Mode switch
        {
            // El interruptor de símbolos desactivado usa este modo: el símbolo
            // permanece en el texto y el motor de voz decide cómo leerlo.
            SymbolMode.Verbatim => token.Value,
            SymbolMode.Literal => definition.Literal(options.Culture),
            SymbolMode.Omit => definition.CanOmit || (symbol == '-' && IsBetweenLetters(token))
                ? (symbol == '-' ? " " : string.Empty)
                : ContextualMeaning(symbol, token, definition, options),
            SymbolMode.Interpret => ContextualMeaning(symbol, token, definition, options),
            _ => token.Value
        };
    }

    private static bool IsBetweenLetters(Token token)
    {
        var previous = PreviousSignificant(token);
        var next = NextSignificant(token);
        return previous?.Value is { Length: > 0 } p &&
               next?.Value is { Length: > 0 } n &&
               char.IsLetter(p[^1]) && char.IsLetter(n[0]);
    }

    /// <summary>
    /// Vecino anterior que no es un espacio en blanco: «foo - bar» o «1 / 2»
    /// deben conservar el mismo contexto que «foo-bar» o «1/2».
    /// </summary>
    private static Token? PreviousSignificant(Token token)
    {
        for (var previous = token.Previous; previous is not null; previous = previous.Previous)
        {
            if (!string.IsNullOrWhiteSpace(previous.Value))
                return previous;
        }
        return null;
    }

    private static Token? NextSignificant(Token token)
    {
        for (var next = token.Next; next is not null; next = next.Next)
        {
            if (!string.IsNullOrWhiteSpace(next.Value))
                return next;
        }
        return null;
    }

    /// <summary>Resuelve símbolos con significado según el contexto.</summary>
    private static string ContextualMeaning(char symbol, Token token, SymbolDefinition definition,
        SymbolProcessingOptions options)
    {
        var previous = PreviousSignificant(token);
        var next = NextSignificant(token);

        // El guion entre dígitos es signo menos; entre letras es un guion de palabra.
        if (symbol == '-' && previous is not null && next is not null)
        {
            var prev = previous.Value;
            var nextValue = next.Value;
            if (prev.Length > 0 && nextValue.Length > 0)
            {
                if (char.IsDigit(prev[^1]) && char.IsDigit(nextValue[0]))
                    return definition.Interpret(options.Culture);
                if (char.IsLetter(prev[^1]) && char.IsLetter(nextValue[0]))
                    return options.Culture == ProcessingCulture.Spanish ? " guion " : " hyphen ";
            }
        }

        // '#' delante de un número suele significar "número".
        if (symbol == '#' && next is { Kind: TokenKind.Number })
            return options.Culture == ProcessingCulture.Spanish ? " número " : " number ";

        // '/' entre números se lee como "entre" (fechas y fracciones).
        if (symbol == '/' && previous is { Kind: TokenKind.Number } &&
            next is { Kind: TokenKind.Number })
            return options.Culture == ProcessingCulture.Spanish ? " entre " : " over ";

        return definition.Interpret(options.Culture);
    }

    private enum TokenKind { Protected, Word, Number, Pause, Symbol, Other }

    private sealed record Token(TokenKind Kind, string Value, Token? Previous = null, Token? Next = null);

    private static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        foreach (Match match in TokenPattern().Matches(text))
        {
            var kind = TokenKind.Other;
            if (match.Groups["url"].Success || match.Groups["email"].Success ||
                match.Groups["str"].Success || match.Groups["ver"].Success)
                kind = TokenKind.Protected;
            else if (match.Groups["ws"].Success)
                kind = TokenKind.Other;
            else if (match.Groups["num"].Success)
                kind = TokenKind.Number;
            else if (match.Groups["word"].Success)
                kind = TokenKind.Word;
            else if (match.Groups["pause"].Success)
                kind = TokenKind.Pause;
            else if (match.Groups["sym"].Success)
                kind = TokenKind.Symbol;

            tokens.Add(new Token(kind, match.Value));
        }

        // Dos pasadas: enlazando ambos lados a la vez, el Next de cada token
        // apuntaba al objeto aún sin enlazar y cualquier recorrido hacia delante
        // se cortaba en el primer salto. La cadena Previous se construye de
        // izquierda a derecha y la Next de derecha a izquierda, de modo que cada
        // salto encuentra siempre el token ya definitivo.
        for (var i = 0; i < tokens.Count; i++)
            tokens[i] = tokens[i] with { Previous = i > 0 ? tokens[i - 1] : null };
        for (var i = tokens.Count - 1; i >= 0; i--)
            tokens[i] = tokens[i] with { Next = i < tokens.Count - 1 ? tokens[i + 1] : null };

        return tokens;
    }

    [GeneratedRegex(
        @"(?<ws>\s+)" +
        @"|(?<url>https?://\S+|www\.\S+)" +
        @"|(?<email>[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,})" +
        @"|(?<ver>\d+(?:[.,]\d+)+)" +
        @"|(?<num>\-?\d+(?:[.,]\d+)?%?)" +
        @"|(?<str>""(?:[^""\\]|\\.)*""|'(?:[^'\\]|\\.)*')" +
        @"|(?<word>[\p{L}\p{N}_]+)" +
        @"|(?<pause>[.,;:!?])" +
        @"|(?<sym>.)",
        RegexOptions.Compiled | RegexOptions.Singleline, RegexSafety.TimeoutMilliseconds)]
    private static partial Regex TokenPattern();
}
