namespace Lector.Core.CodeAnalysis;

/// <summary>
/// Agrupa tokens en instrucciones lógicas (SQL, CSS y genérico/markup).
/// Extraído de <see cref="SourceLexer"/>: reconocer tokens y cortarlos en
/// instrucciones son dos etapas del mismo análisis, pero con responsabilidades
/// y criterios de corte propios que deben poder leerse y probarse por separado.
/// </summary>
internal static class StatementSplitter
{
    private static readonly HashSet<string> ContinuationOperators = new(StringComparer.Ordinal)
    {
        "+", "-", "*", "/", "=", "&&", "||", "?", "=>", ",", ".", "\\", "??", "**",
        "+=", "-=", "*=", "/=", "%=", ":=", "|", "&",
        "==", "!=", "<>", ">=", "<=", "===", "!==", "%", "^", ">>", "<<"
    };

    /// <summary>
    /// Palabras que abren un bloque. Se usan para decidir si una llave pertenece a una
    /// estructura (y por tanto separa el encabezado del cuerpo) o a un literal (objeto,
    /// inicializador), que debe permanecer en una sola instrucción.
    /// </summary>
    private static readonly HashSet<string> BlockHeaderWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "if", "else", "elif", "for", "foreach", "while", "do", "switch", "case", "default",
        "try", "catch", "except", "finally", "with", "class", "interface", "struct", "enum",
        "record", "def", "function", "fn", "namespace"
    };

    /// <summary>
    /// Agrupa tokens en instrucciones lógicas sin perder el texto original. La separación
    /// es contextual: respeta paréntesis, corchetes, llaves, cadenas y comentarios (estos
    /// últimos ya son tokens indivisibles) y distingue el encabezado de un bloque de su
    /// cuerpo, incluso cuando ambos están en la misma línea.
    /// </summary>
    public static List<CodeStatementSpan> SplitStatements(string source, IReadOnlyList<CodeToken> tokens,
        string? language = null)
    {
        // SQL y CSS necesitan un criterio propio: en SQL el salto de línea no separa
        // sentencias y en CSS el selector debe conservar sus declaraciones.
        if (language == "sql")
            return SplitSqlStatements(source, tokens);
        if (language == "css")
            return SplitCssStatements(source, tokens);
        return SplitGenericStatements(source, tokens, markup: language is "html" or "xml");
    }

    /// <summary>
    /// SQL: los saltos de línea no separan sentencias; solo el punto y coma en
    /// el nivel superior. Los cuerpos <c>BEGIN … END</c> de procedimientos se
    /// conservan como una sola sentencia (sus ';' internos no cortan; los
    /// <c>CASE … END</c> anidados se cuentan aparte) y una línea <c>GO</c>
    /// separa lotes aunque no haya ';'.
    /// </summary>
    private static List<CodeStatementSpan> SplitSqlStatements(string source,
        IReadOnlyList<CodeToken> tokens)
    {
        var statements = new List<CodeStatementSpan>();
        var current = new List<CodeToken>();
        var parenDepth = 0;
        var beginDepth = 0;
        var caseDepth = 0;
        var atLineStart = true;

        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token.Kind == CodeTokenKind.NewLine)
            {
                atLineStart = true;
                continue;
            }

            // Separador de lote 'GO' en su propia línea (T-SQL).
            if (token.IsWord("go") && atLineStart)
            {
                Flush(source, current, statements);
                atLineStart = false;
                continue;
            }
            atLineStart = false;

            if (token.Is("(") || token.Is("["))
                parenDepth++;
            else if (token.Is(")") || token.Is("]"))
                parenDepth = Math.Max(0, parenDepth - 1);

            if (token.IsWord("case"))
                caseDepth++;
            else if (token.IsWord("begin") && caseDepth == 0 &&
                     !NextMeaningfulIs(tokens, index + 1, ";"))
                // 'BEGIN;' (transacción) no abre cuerpo; 'BEGIN ... END' sí.
                beginDepth++;
            else if (token.IsWord("end"))
            {
                if (caseDepth > 0) caseDepth--;
                else if (beginDepth > 0) beginDepth--;
            }

            current.Add(token);
            if (token.Is(";") && parenDepth == 0 && beginDepth == 0 && caseDepth == 0)
                Flush(source, current, statements);
        }

        Flush(source, current, statements);
        return statements;
    }

    private static bool NextMeaningfulIs(IReadOnlyList<CodeToken> tokens, int start, string text)
    {
        for (var i = start; i < tokens.Count; i++)
        {
            if (tokens[i].Kind is CodeTokenKind.Comment or CodeTokenKind.NewLine) continue;
            return tokens[i].Is(text);
        }
        return false;
    }

    /// <summary>
    /// CSS: un selector y sus declaraciones forman una sola instrucción. Las reglas
    /// <c>@media</c> se separan en cabecera y bloques internos para no narrar su
    /// contenido como un único texto técnico.
    /// </summary>
    private static List<CodeStatementSpan> SplitCssStatements(string source,
        IReadOnlyList<CodeToken> tokens)
    {
        var statements = new List<CodeStatementSpan>();
        var current = new List<CodeToken>();
        var depth = 0;
        var frameDepth = 0;
        var blockOpen = false;

        foreach (var token in tokens)
        {
            if (token.Kind == CodeTokenKind.NewLine)
                continue;

            if (token.Is("{"))
            {
                depth++;
                current.Add(token);
                blockOpen = true;
                // La cabecera de una at-rule termina en '{'; su contenido se narra
                // aparte (selectores o declaraciones). Vale también anidada
                // (@media dentro de @supports), no solo en el nivel superior.
                if (FirstMeaningful(current)?.Is("@") == true)
                {
                    Flush(source, current, statements);
                    blockOpen = false;
                    frameDepth = depth;
                }
                continue;
            }

            if (token.Is("}"))
            {
                current.Add(token);
                depth = Math.Max(0, depth - 1);
                if (blockOpen)
                {
                    Flush(source, current, statements);
                    blockOpen = false;
                    frameDepth = depth;
                }
                else if (depth < frameDepth)
                {
                    frameDepth = depth;
                    Flush(source, current, statements);
                }
                continue;
            }

            if (token.Is(";"))
            {
                current.Add(token);
                if (!blockOpen && depth == frameDepth)
                    Flush(source, current, statements);
                continue;
            }

            current.Add(token);
        }

        Flush(source, current, statements);
        return statements;
    }

    private static List<CodeStatementSpan> SplitGenericStatements(string source,
        IReadOnlyList<CodeToken> tokens, bool markup)
    {
        var statements = new List<CodeStatementSpan>();
        var current = new List<CodeToken>();
        var parenDepth = 0;
        // Por cada '{' se guarda si abre un bloque de control/función o un literal.
        var braces = new List<bool>();
        var literalBraces = 0;
        // En HTML/XML un atributo puede ocupar varias líneas: no se corta la
        // etiqueta hasta encontrar su '>'.
        var insideTag = false;

        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token.Kind == CodeTokenKind.NewLine)
            {
                var meaningful = LastMeaningful(current);
                // Dentro de un literal '{' (objeto, diccionario, inicializador)
                // el salto de línea no separa: los miembros van en líneas propias.
                if (parenDepth == 0 && literalBraces == 0 && !insideTag &&
                    (meaningful is null || !Continues(meaningful)))
                    Flush(source, current, statements);
                continue;
            }

            if (markup && token.Is("<") && StartsMarkupTag(tokens, index) && !insideTag)
            {
                insideTag = true;
                // Texto suelto antes de una etiqueta: instrucción propia. Si el
                // span ya empieza con '<' es una apertura con contenido inline
                // ('<p>Hola</p>'): se conserva junto a su cierre.
                if (HasMeaningful(current) && FirstMeaningful(current) is { } fm && !fm.Is("<"))
                    Flush(source, current, statements);
            }
            else if (markup && token.Is(">") && insideTag)
            {
                insideTag = false;
                current.Add(token);
                // Etiqueta completa seguida de otra etiqueta: se cierra el span
                // para no perder las etiquetas interiores anidadas en la línea.
                var nextIndex = index + 1;
                while (nextIndex < tokens.Count && tokens[nextIndex].Kind == CodeTokenKind.Comment)
                    nextIndex++;
                if (nextIndex < tokens.Count && tokens[nextIndex].Is("<") &&
                    StartsMarkupTag(tokens, nextIndex))
                    Flush(source, current, statements);
                continue;
            }

            if (token.Is("(") || token.Is("["))
                parenDepth++;
            else if (token.Is(")") || token.Is("]"))
                parenDepth = Math.Max(0, parenDepth - 1);

            // La etiqueta de un 'case'/'default' termina en ':' y su cuerpo se narra
            // como instrucciones independientes, aunque esté en la misma línea.
            if (token.Is(":") && parenDepth == 0 && IsCaseHeader(current))
            {
                current.Add(token);
                Flush(source, current, statements);
                continue;
            }

            if (token.Is("{"))
            {
                // Dentro de un literal ya abierto, toda llave anidada es literal.
                // Una llave SIN tokens antes ('{\n' estilo Allman tras el
                // encabezado ya separado) abre un bloque: tratarla como literal
                // suprimiría el corte por línea y agruparía todo el cuerpo.
                var isBlock = literalBraces == 0 &&
                              (IsBlockHeader(current) || !HasMeaningful(current));
                braces.Add(isBlock);
                if (!isBlock) literalBraces++;
                current.Add(token);
                if (isBlock)
                    Flush(source, current, statements); // el encabezado termina en '{'
                continue;
            }

            if (token.Is("}"))
            {
                var wasBlock = braces.Count > 0 && braces[^1];
                if (braces.Count > 0) braces.RemoveAt(braces.Count - 1);
                if (!wasBlock && literalBraces > 0) literalBraces--;
                // El cuerpo de un bloque de una sola línea se cierra antes de la llave:
                // 'if (a) { uno(); }' -> encabezado, 'uno();' y '}'.
                if (wasBlock && HasMeaningful(current))
                    Flush(source, current, statements);
                current.Add(token);
                if (wasBlock)
                    Flush(source, current, statements);
                continue;
            }

            // ';' separa instrucciones salvo dentro de paréntesis (for) o de literales.
            if (token.Is(";") && parenDepth == 0 && literalBraces == 0)
            {
                current.Add(token);
                Flush(source, current, statements);
                continue;
            }

            current.Add(token);
        }

        Flush(source, current, statements);
        return statements;
    }

    /// <summary>Solo '<' seguido inmediatamente de nombre, '/', '!' o '?' abre etiqueta.</summary>
    private static bool StartsMarkupTag(IReadOnlyList<CodeToken> tokens, int index)
    {
        if (index + 1 >= tokens.Count) return false;
        var next = tokens[index + 1];
        if (next.Start != tokens[index].End) return false;
        return next.Kind == CodeTokenKind.Identifier || next.Is("/") || next.Is("!") || next.Is("?");
    }

    private static bool IsBlockHeader(List<CodeToken> current)
    {
        var first = FirstMeaningful(current);
        if (first is null) return false;
        if (BlockHeaderWords.Contains(first.Text)) return true;
        // Con modificadores por delante ('public class Demo {', 'export
        // default class X {'): la palabra de bloque no es la primera. Sin
        // esto la llave se trataba como literal y agrupaba todo el cuerpo.
        if (current.Any(t => t.Kind == CodeTokenKind.Keyword && BlockHeaderWords.Contains(t.Text)))
            return true;
        var last = LastMeaningful(current);
        if (last is null) return false;
        // 'const x: { ... }' (TS) y 'x = { ... }': la llave tras ':' abre un
        // literal de tipo/objeto, no un bloque. Los bloques con ':' legítimos
        // (case, etiquetas) ya quedaron cubiertos por BlockHeaderWords.
        if (last.Is(":") &&
            (first.IsWord("const") || first.IsWord("let") || first.IsWord("var") ||
             current.Any(t => t.Is("="))))
            return false;
        // Funciones, métodos, switch y flechas: '... ) {' / '... => {' / '... : {'.
        return last.Is(")") || last.Is(":") || last.Is("=>");
    }

    /// <summary>La instrucción actual es la etiqueta 'case ...' o 'default'.</summary>
    private static bool IsCaseHeader(List<CodeToken> current)
    {
        var first = FirstMeaningful(current);
        return first is not null && (first.IsWord("case") || first.IsWord("default"));
    }

    private static bool HasMeaningful(List<CodeToken> tokens)
    {
        foreach (var token in tokens)
            if (token.Kind != CodeTokenKind.Comment) return true;
        return false;
    }

    private static CodeToken? FirstMeaningful(List<CodeToken> tokens)
    {
        foreach (var token in tokens)
            if (token.Kind != CodeTokenKind.Comment) return token;
        return null;
    }

    private static void Flush(string source, List<CodeToken> current, List<CodeStatementSpan> statements)
    {
        if (current.Count == 0) return;

        string? commentTail = null;
        var meaningful = current.Where(t => t.Kind != CodeTokenKind.Comment).ToList();
        var comments = current.Where(t => t.Kind == CodeTokenKind.Comment).ToList();
        if (comments.Count > 0 && meaningful.Count > 0)
        {
            // Comentario al final de una instrucción con código: se narra por separado.
            commentTail = string.Join(" ", comments.Select(t => t.Text));
        }

        // La instrucción conserva sus propios tokens: 'current' se reutiliza y se vacía
        // para la siguiente instrucción, por lo que nunca debe compartir la lista.
        var tokens = meaningful.Count > 0 ? meaningful : current.ToList();
        var first = tokens[0];
        var last = tokens[^1];
        var text = last.End <= source.Length && first.Start <= last.End
            ? source[first.Start..last.End]
            : string.Join(" ", tokens.Select(t => t.Text));

        statements.Add(new CodeStatementSpan(first.Line, text, tokens, commentTail));
        current.Clear();
    }

    private static CodeToken? LastMeaningful(List<CodeToken> tokens)
    {
        for (var i = tokens.Count - 1; i >= 0; i--)
            if (tokens[i].Kind != CodeTokenKind.Comment)
                return tokens[i];
        return null;
    }

    private static bool Continues(CodeToken token) =>
        ContinuationOperators.Contains(token.Text) ||
        // Operadores con palabra clave (Python): 'x = a and\ny', 'for i in\nxs'.
        (token.Kind == CodeTokenKind.Keyword &&
         (token.IsWord("and") || token.IsWord("or") || token.IsWord("in") || token.IsWord("is")));
}
