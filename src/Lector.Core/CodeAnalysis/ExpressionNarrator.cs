using System.Text;
using Lector.Core.Configuration;
using Lector.Core.SymbolProcessing;
using Lector.Core.TextProcessing;
using Lector.Shared.Enums;

namespace Lector.Core.CodeAnalysis;

/// <summary>
/// Convierte operadores, símbolos e identificadores en palabras habladas. Trabaja sobre
/// tokens, de modo que un operador dentro de una cadena o comentario nunca se pronuncia
/// como operador. Nunca ejecuta código.
///
/// Responsabilidades (todas detrás de este único punto de entrada):
/// búsqueda previa de ternarios y genéricos, narración de operadores y
/// delimitadores según la política, lectura de literales de cadena
/// (<see cref="StringNarration"/>) y pronunciación de identificadores
/// (<see cref="IdentifierSpeaker"/>). El vocabulario —operadores
/// interpretados y literales, palabras clave— vive solo en
/// <see cref="CodeVocabulary"/>: este narrador no declara diccionarios propios.
/// </summary>
public static partial class ExpressionNarrator
{

    /// <summary>Narra una expresión en texto plano (API histórica, ahora basada en tokens).</summary>
    public static string Narrate(string expression, ProcessingCulture culture)
    {
        if (string.IsNullOrWhiteSpace(expression)) return string.Empty;
        var tokens = SourceLexer.Tokenize(expression, "generic");
        return TextNormalization.CollapseWhitespace(NarrateTokens(tokens, culture, NarrationPolicy.Default));
    }

    /// <summary>Palabra hablada de un operador, o el símbolo original si no se conoce.</summary>
    public static string OperatorWord(string op, ProcessingCulture culture)
    {
        foreach (var (pattern, spanish, english) in CodeVocabulary.OperatorWords)
        {
            if (string.Equals(pattern, op, StringComparison.Ordinal))
                return culture == ProcessingCulture.Spanish ? spanish.Trim() : english.Trim();
        }
        return op;
    }

    /// <summary>
    /// Nombre hablado del símbolo («signo de más»). El catálogo literal solo
    /// cubre símbolos de un carácter; los operadores compuestos habituales
    /// tienen nombre propio en <see cref="CodeVocabulary.LiteralOperatorWords"/>
    /// y el resto cae a su palabra interpretada.
    /// </summary>
    internal static string LiteralOperatorWord(string op, ProcessingCulture culture)
    {
        if (CodeVocabulary.LiteralOperatorWords.TryGetValue(op, out var multi))
            return culture == ProcessingCulture.Spanish ? multi.Spanish : multi.English;

        if (op.Length == 1 && SymbolCatalog.TryGet(op[0], out var definition))
            return definition.Literal(culture).Trim();

        // Repetición del mismo símbolo ('>>'): nombre del símbolo base.
        if (op.Length > 1 && op.All(c => c == op[0]) &&
            SymbolCatalog.TryGet(op[0], out var repeated))
            return repeated.Literal(culture).Trim();

        return OperatorWord(op, culture);
    }

    /// <summary>
    /// Narra una parte ya separada por el parser (por ejemplo, las tres expresiones de un
    /// bucle) reutilizando exactamente la política del llamador. Si no hay tokens se
    /// tokeniza el texto con el perfil del lenguaje para no perder cadenas ni operadores.
    /// </summary>
    internal static string NarratePart(IReadOnlyList<CodeToken>? tokens, string? text, string? language,
        ProcessingCulture culture, NarrationPolicy policy)
    {
        var source = tokens ?? (string.IsNullOrWhiteSpace(text)
            ? Array.Empty<CodeToken>()
            : SourceLexer.Tokenize(text, language));
        return NarrateTokens(source, culture, policy);
    }

    /// <summary>
    /// Pronuncia un identificador respetando mayúsculas, acrónimos y números, sin
    /// cambiar su significado. Los nombres muy largos se conservan para no generar
    /// una lectura interminable.
    /// </summary>
    internal static string PronounceIdentifier(string identifier, ProcessingCulture culture) =>
        IdentifierSpeaker.Pronounce(identifier);

    // ------------------------------------------------------------------
    // Narración de una secuencia de tokens
    // ------------------------------------------------------------------

    /// <summary>Narra una secuencia de tokens ya lexada.</summary>
    /// <param name="nestingDepth">
    /// Profundidad de anidación de interpolaciones. Acota la recursión
    /// ExpandHoles → NarrateTokens → ReadString → ExpandHoles que, sin límite,
    /// desborda la pila con una entrada adversarial.
    /// </param>
    internal static string NarrateTokens(IReadOnlyList<CodeToken> tokens, ProcessingCulture culture,
        NarrationPolicy policy, int nestingDepth = 0)
    {
        var sb = new StringBuilder(tokens.Count * 8);

        // Operador ternario ?: cada '?' con un ':' al mismo nivel de anidación
        // se narra como condición («si es cierto,» / «si no,») en vez de leer
        // «o alternativamente» y tragar el ':' (que perdía la alternativa).
        var (ternaryQuestions, ternaryColons) = FindTernaryPairs(tokens);

        // Genéricos en expresiones («new List<int> {…}», «Obtener<int>(5)»): el
        // segmento <…> se omite en modo interpretado para no oír «menor que».
        var genericAngles = FindGenericAngleSpans(tokens);

        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (genericAngles.Contains(index) &&
                policy.SymbolMode is SymbolMode.Interpret or SymbolMode.Omit)
                continue;
            switch (token.Kind)
            {
                case CodeTokenKind.NewLine:
                    Append(sb, " ");
                    break;

                case CodeTokenKind.Comment:
                    // Los comentarios se narran como instrucciones independientes.
                    break;

                case CodeTokenKind.String:
                    Append(sb, policy.ReadStrings
                        ? (policy.SymbolMode is SymbolMode.Verbatim or SymbolMode.Literal
                            ? token.Text
                            : StringNarration.IsRegexLiteral(token.Text)
                                ? StringNarration.RegexNarration(token.Text, culture)
                                : StringNarration.Read(token.Text, policy, culture, nestingDepth))
                        : (culture == ProcessingCulture.Spanish ? "cadena de texto" : "text string"));
                    break;

                case CodeTokenKind.Identifier:
                    Append(sb, policy.IdentifierStyle == IdentifierPronunciation.Natural
                        ? PronounceIdentifier(token.Text, culture)
                        : token.Text);
                    break;

                case CodeTokenKind.Keyword:
                    // En Verbatim (modo técnico) la palabra clave se lee tal
                    // cual: traducirla mezclaría la lectura técnica.
                    Append(sb, policy.SymbolMode == SymbolMode.Verbatim
                        ? token.Text
                        : CodeVocabulary.KeywordWords.TryGetValue(token.Text, out var pair)
                            ? (culture == ProcessingCulture.Spanish ? pair.Spanish : pair.English)
                            : token.Text);
                    break;

                case CodeTokenKind.Number:
                case CodeTokenKind.Other:
                    Append(sb, token.Text);
                    break;

                case CodeTokenKind.Operator:
                    Append(sb, TernaryColonWord(index, ternaryColons, culture, policy)
                        ?? TernaryQuestionWord(index, ternaryQuestions, culture, policy)
                        ?? NarrateOperator(token.Text, culture, policy));
                    break;

                case CodeTokenKind.Delimiter:
                    var colonWord = TernaryColonWord(index, ternaryColons, culture, policy);
                    if (colonWord is not null)
                    {
                        Append(sb, colonWord);
                        break;
                    }
                    var delimiterText = NarrateDelimiter(token.Text, culture, policy);
                    // La coma se pega a la palabra anterior («a, b», no «a , b»);
                    // el siguiente token ya añade su espacio.
                    if (delimiterText == ",") sb.Append(',');
                    else Append(sb, delimiterText);
                    break;
            }
        }

        return TextNormalization.CollapseWhitespace(sb.ToString());
    }

    // ------------------------------------------------------------------
    // Búsqueda previa: ternarios y genéricos
    // ------------------------------------------------------------------

    private static (HashSet<int> Questions, HashSet<int> Colons) FindTernaryPairs(
        IReadOnlyList<CodeToken> tokens)
    {
        var questions = new HashSet<int>();
        var colons = new HashSet<int>();
        var count = tokens.Count;
        if (count == 0)
            return (questions, colons);

        // Una sola pasada: scanResult[j] es el ':' de nivel 0 que encontraría
        // un escaneo que empezara en j (-1 si no hay). Un abridor salta a la
        // posición siguiente a su cierre emparejado. Cada '?' se resuelve en
        // O(1) en vez de recorrer el resto de la expresión (coste cuadrático
        // con una línea larga de '?' o '<' sin emparejar).
        var closingFor = new int[count];
        Array.Fill(closingFor, -1);
        var openers = new Stack<int>();
        for (var i = 0; i < count; i++)
        {
            var text = tokens[i].Text;
            if (text is "(" or "[" or "{")
                openers.Push(i);
            else if (text is (")" or "]" or "}") && openers.Count > 0)
                closingFor[openers.Pop()] = i;
        }

        var scanResult = new int[count + 1];
        scanResult[count] = -1;
        for (var i = count - 1; i >= 0; i--)
        {
            var text = tokens[i].Text;
            if (text == ":")
                scanResult[i] = i;
            else if (text is ";" or ")" or "]" or "}")
                scanResult[i] = -1;
            else if (text is "(" or "[" or "{")
            {
                var closing = closingFor[i];
                scanResult[i] = closing >= 0 ? scanResult[closing + 1] : -1;
            }
            else
                scanResult[i] = scanResult[i + 1];
        }

        for (var t = 0; t + 1 < count; t++)
        {
            if (tokens[t].Text != "?")
                continue;
            var colon = scanResult[t + 1];
            if (colon < 0)
                continue;
            questions.Add(t);
            colons.Add(colon);
        }
        return (questions, colons);
    }

    private static HashSet<int> FindGenericAngleSpans(IReadOnlyList<CodeToken> tokens)
    {
        // La marca exige un '>' emparejado seguido de '(' o '{' (llamada o
        // constructor), que es donde el ángulo no puede ser una comparación.
        var genericAngles = new HashSet<int>();
        var count = tokens.Count;
        if (count < 2)
            return genericAngles;

        // Empareja cada '<' con su '>' de cierre en una sola pasada con pila:
        // es el mismo '>' que encontraba el escaneo hacia delante, pero sin
        // repetir el recorrido por cada '<' candidato.
        var closingFor = new int[count];
        Array.Fill(closingFor, -1);
        var opens = new Stack<int>();
        for (var i = 0; i < count; i++)
        {
            var text = tokens[i].Text;
            if (text == "<")
                opens.Push(i);
            else if (text == ">" && opens.Count > 0)
                closingFor[opens.Pop()] = i;
        }

        // Marcado por rangos con diferencia: varios genéricos solapados no
        // repiten el recorrido del tramo marcado.
        var coverage = new int[count + 1];
        var any = false;
        for (var t = 1; t < count; t++)
        {
            if (tokens[t].Text != "<" ||
                tokens[t - 1].Kind is not (CodeTokenKind.Identifier or CodeTokenKind.Keyword))
                continue;
            var closing = closingFor[t];
            if (closing < 0 || closing + 1 >= count ||
                tokens[closing + 1].Text is not ("(" or "{"))
                continue;
            coverage[t]++;
            coverage[closing + 1]--;
            any = true;
        }
        if (!any)
            return genericAngles;

        var depth = 0;
        for (var i = 0; i < count; i++)
        {
            depth += coverage[i];
            if (depth > 0)
                genericAngles.Add(i);
        }
        return genericAngles;
    }

    // ------------------------------------------------------------------
    // Operadores y delimitadores según la política
    // ------------------------------------------------------------------

    private static string? TernaryColonWord(int index, HashSet<int> ternaryColons,
        ProcessingCulture culture, NarrationPolicy policy)
    {
        if (policy.SymbolMode == SymbolMode.Verbatim || !ternaryColons.Contains(index))
            return null;
        return policy.SymbolMode == SymbolMode.Literal
            ? (culture == ProcessingCulture.Spanish ? "dos puntos" : "colon")
            : (culture == ProcessingCulture.Spanish ? "si no," : "otherwise,");
    }

    private static string? TernaryQuestionWord(int index, HashSet<int> ternaryQuestions,
        ProcessingCulture culture, NarrationPolicy policy)
    {
        if (policy.SymbolMode == SymbolMode.Verbatim || !ternaryQuestions.Contains(index))
            return null;
        return policy.SymbolMode == SymbolMode.Literal
            ? LiteralOperatorWord("?", culture)
            : (culture == ProcessingCulture.Spanish ? "si es cierto," : "if so,");
    }

    private static string NarrateOperator(string op, ProcessingCulture culture, NarrationPolicy policy)
    {
        if (policy.SymbolExceptions?.Contains(op) == true)
            return LiteralOperatorWord(op, culture);

        if (policy.SymbolMode == SymbolMode.Verbatim)
            return op;

        if (policy.SymbolMode == SymbolMode.Literal)
            return LiteralOperatorWord(op, culture);

        // En modo Omit los operadores se pronuncian: eliminarlos cambiaría el significado.
        return OperatorWord(op, culture);
    }

    private static string NarrateDelimiter(string symbol, ProcessingCulture culture, NarrationPolicy policy)
    {
        if (policy.SymbolMode is SymbolMode.Verbatim or SymbolMode.Literal ||
            policy.SymbolExceptions?.Contains(symbol) == true)
            return SymbolCatalog.TryGet(symbol[0], out var definition)
                ? definition.Literal(culture)
                : symbol;

        // La coma separa elementos (argumentos, columnas, elementos de una
        // lista): se conserva el carácter para que el TTS haga la pausa en el
        // límite correcto en vez de leer «a b» como una sola cosa.
        if (symbol == ",")
            return ",";

        // Paréntesis, llaves, corchetes y punto y coma estructurales no se leen.
        return string.Empty;
    }

    private static void Append(StringBuilder sb, string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (sb.Length > 0 && !char.IsWhiteSpace(sb[^1]) && !char.IsWhiteSpace(text[0]))
            sb.Append(' ');
        sb.Append(text);
    }

    // ------------------------------------------------------------------
    // Literales de cadena: contenido, escapes, interpolación y regex
    // ------------------------------------------------------------------
}
