namespace Lector.Core.CodeAnalysis;

/// <summary>Reconocimiento de funciones y de sus parámetros.</summary>
internal static class FunctionParser
{
    internal static bool TryFunction(IReadOnlyList<CodeToken> tokens, string? language, bool inTypeBody,
        out string name, out IReadOnlyList<string> parameters, out string? returnType,
        out IReadOnlyList<CodeToken> bodyTokens)
    {
        name = string.Empty;
        parameters = Array.Empty<string>();
        returnType = null;
        bodyTokens = Array.Empty<CodeToken>();

        // def nombre(...) / function nombre(...)
        var defIndex = TokenSpan.FindIndex(tokens, t => t.IsWord("def") || t.IsWord("function"));
        if (defIndex >= 0)
        {
            var nameIndex = defIndex + 1;
            if (nameIndex < tokens.Count && tokens[nameIndex].Is("*")) nameIndex++;
            if (nameIndex < tokens.Count && tokens[nameIndex].Kind == CodeTokenKind.Identifier &&
                nameIndex + 1 < tokens.Count && tokens[nameIndex + 1].Is("("))
            {
                var close = TokenSpan.Matching(tokens, nameIndex + 1, "(", ")");
                if (close > nameIndex + 1)
                {
                    name = tokens[nameIndex].Text;
                    parameters = ParameterNames(TokenSpan.Slice(tokens, nameIndex + 2, close));
                    returnType = TypeSyntax.FunctionReturnTypeAfter(tokens, close + 1, language);
                    if (close + 1 < tokens.Count && tokens[close + 1].Is("=>"))
                        bodyTokens = TypeSyntax.BodyAfter(tokens, close + 2);
                    return true;
                }
            }

            // function anónima: function (...)
            if (nameIndex < tokens.Count && tokens[nameIndex].Is("("))
            {
                var close = TokenSpan.Matching(tokens, nameIndex, "(", ")");
                if (close > nameIndex)
                {
                    name = "anónima";
                    parameters = ParameterNames(TokenSpan.Slice(tokens, nameIndex + 1, close));
                    returnType = TypeSyntax.FunctionReturnTypeAfter(tokens, close + 1, language);
                    return true;
                }
            }
        }

        // Funciones flecha: 'const f = (x) => expr', '(x) => expr', 'const f = x => expr'.
        var arrow = TokenSpan.FindIndex(tokens, t => t.Is("=>"));
        if (arrow > 0)
        {
            var open = TokenSpan.FindLastIndex(tokens, arrow, t => t.Is("("));
            if (open >= 0)
            {
                var close = TokenSpan.Matching(tokens, open, "(", ")");
                var assignBefore = TokenSpan.FindLastIndex(tokens, open,
                    t => t.Kind == CodeTokenKind.Operator && CodeVocabulary.AssignmentOperators.Contains(t.Text));
                if (close > open && close < arrow && (open == 0 || assignBefore >= 0))
                {
                    var declared = assignBefore > 0
                        ? TokenSpan.LastIdentifier(TokenSpan.Slice(tokens, 0, assignBefore))
                        : null;
                    name = declared ?? "anónima";
                    parameters = ParameterNames(TokenSpan.Slice(tokens, open + 1, close));
                    bodyTokens = TypeSyntax.BodyAfter(tokens, arrow + 1);
                    return true;
                }
            }
            else if (TokenSpan.DepthAt(tokens, arrow) == 0 && tokens[arrow - 1].Kind == CodeTokenKind.Identifier)
            {
                var assign = TokenSpan.FindLastIndex(tokens, arrow,
                    t => t.Kind == CodeTokenKind.Operator && CodeVocabulary.AssignmentOperators.Contains(t.Text));
                var declared = assign > 0 ? TokenSpan.LastIdentifier(TokenSpan.Slice(tokens, 0, assign)) : null;
                name = declared ?? "anónima";
                parameters = [tokens[arrow - 1].Text];
                bodyTokens = TypeSyntax.BodyAfter(tokens, arrow + 1);
                return true;
            }
        }

        // Lenguajes C: [atributos] [modificadores] [tipo] nombre[(<T>)](params) [calificadores]
        var firstParen = TypeSyntax.FirstParameterParen(tokens);
        if (firstParen <= 0) return false;

        var functionNameIndex = TypeSyntax.NameBeforeParen(tokens, firstParen);
        if (functionNameIndex < 0 || functionNameIndex >= firstParen) return false;
        if (tokens[functionNameIndex].Kind != CodeTokenKind.Identifier) return false;
        if (CodeVocabulary.ControlWords.Contains(tokens[functionNameIndex].Text)) return false;
        if (tokens.Take(functionNameIndex).Any(t => CodeVocabulary.NonFunctionPrefixWords.Contains(t.Text)))
            return false;
        if (functionNameIndex > 0 &&
            (tokens[functionNameIndex - 1].Is(".") || tokens[functionNameIndex - 1].Is("->")))
            return false;

        var assignBeforeParen = TokenSpan.FindIndex(tokens,
            t => t.Kind == CodeTokenKind.Operator && CodeVocabulary.AssignmentOperators.Contains(t.Text));
        if (assignBeforeParen >= 0 && assignBeforeParen < firstParen) return false;

        var typeStart = TypeSyntax.SkipPrefix(tokens, 0);
        if (typeStart < functionNameIndex && tokens[typeStart].Is("~")) typeStart++;

        var typeTokens = TokenSpan.Slice(tokens, typeStart, functionNameIndex);
        if (typeTokens.Count > 0 && !TypeSyntax.TypeLike(typeTokens)) return false;

        var closeParams = TokenSpan.Matching(tokens, firstParen, "(", ")");
        if (closeParams < 0) return false;

        var after = closeParams + 1;
        while (after < tokens.Count &&
               !tokens[after].Is("{") && !tokens[after].Is("=>") &&
               !tokens[after].Is(";") && !tokens[after].Is(":"))
        {
            if (tokens[after].Is("(") || tokens[after].Is("=")) return false;
            after++;
        }
        if (after >= tokens.Count) return false;

        // Método de TypeScript/C# con tipo de retorno después de los parámetros.
        if (tokens[after].Is(":"))
        {
            var typeEnd = TokenSpan.FindIndex(tokens, after + 1,
                t => t.Is("{") || t.Is(";") || t.Is("=>"));
            if (typeEnd < 0) return false;
            var candidate = TokenSpan.Slice(tokens, after + 1, typeEnd);
            // 'where T : new()' es una restricción genérica, no un tipo de
            // retorno: 'new' es palabra reservada, no identificador.
            var isInitializer = candidate.Count >= 2 &&
                                candidate[0].Kind is CodeTokenKind.Identifier or CodeTokenKind.Keyword &&
                                candidate[1].Is("(");
            if (!isInitializer)
            {
                if (!TypeSyntax.TypeLike(candidate)) return false;
                returnType = TypeSyntax.TypeText(candidate);
            }
            after = typeEnd;
            if (after >= tokens.Count) return false;
        }

        var terminator = tokens[after];
        if (terminator.Is(";"))
        {
            // Una firma sin cuerpo solo es declaración dentro de un tipo. Una llamada
            // como 'printf("hola");' no tiene tipo y debe seguir siendo una llamada.
            if (typeTokens.Count == 0 && string.IsNullOrEmpty(returnType) && !inTypeBody)
                return false;
        }
        else if (!terminator.Is("{") && !terminator.Is("=>"))
        {
            return false;
        }

        name = tokens[functionNameIndex].Text;
        parameters = ParameterNames(TokenSpan.Slice(tokens, firstParen + 1, closeParams));
        if (typeTokens.Count > 0)
            returnType = TypeSyntax.TypeText(typeTokens);

        // Retorno final de C++: 'auto f() -> int'. El tipo real va tras '->',
        // no en los tokens iniciales ('auto' no es el tipo de retorno).
        var arrowIndex = TokenSpan.FindIndex(tokens, closeParams + 1, t => t.Is("->"));
        if (arrowIndex > closeParams && arrowIndex < after)
        {
            var trailing = TokenSpan.Slice(tokens, arrowIndex + 1, after);
            if (TypeSyntax.TypeLike(trailing))
                returnType = TypeSyntax.TypeText(trailing);
        }
        if (terminator.Is("=>"))
            bodyTokens = TypeSyntax.BodyAfter(tokens, after + 1);
        return true;
    }

    private static IReadOnlyList<string> ParameterNames(IReadOnlyList<CodeToken> inside)
    {
        // angleAware: 'M(Dictionary<string, int> mapa)' tiene dos parámetros,
        // no tres; la coma del genérico no separa.
        var parts = TokenSpan.SplitParts(inside, ",", angleAware: true);
        var names = new List<string>();
        foreach (var part in parts)
        {
            if (names.Count >= 8)
            {
                // Marcador pronunciable: «…» se perdía al separar identificadores.
                names.Add("etc");
                break;
            }

            // En tipos anotados ('x: number') o valores por defecto ('x = 1') el
            // nombre es el identificador anterior al separador; en C ('int x') es el
            // último. 'self' es palabra reservada y no se lista como parámetro.
            // '(void)' en C/C++/Java significa sin parámetros, no un parámetro
            // llamado void (ahora que los nombres aceptan palabras clave).
            if (part.Count == 1 && part[0].IsWord("void")) continue;

            // Desestructuración ('{nombre, edad}' o '[a, b]'): cada identificador
            // interior es un parámetro a efectos de lectura.
            if (part.Count > 2 && (part[0].Is("{") || part[0].Is("[")))
            {
                foreach (var inner in part.Where(t => t.Kind == CodeTokenKind.Identifier))
                {
                    if (names.Count >= 8)
                        break;
                    names.Add(inner.Text);
                }
                continue;
            }

            var separator = TokenSpan.FindIndex(part, t => t.Is(":") || t.Is("="));
            var identifier = separator > 0
                ? part.Take(separator).LastOrDefault(t => t.Kind is CodeTokenKind.Identifier or CodeTokenKind.Keyword)?.Text
                : TokenSpan.LastIdentifier(part);
            if (identifier is null) continue;

            // Valor por defecto ('host = "localhost"'): no se pierde en silencio;
            // viaja codificado como «nombre=valor» y FormatParameters lo dice.
            var equals = TokenSpan.FindIndex(part, t => t.Is("="));
            if (equals > 0 && equals + 1 < part.Count)
            {
                var valueTokens = TokenSpan.Slice(part, equals + 1, part.Count);
                var defaultText = valueTokens.Count == 1 && valueTokens[0].Kind == CodeTokenKind.String
                    ? valueTokens[0].Text.Trim('"', '\'')
                    : string.Join(" ", valueTokens.Select(t => t.Text));
                if (defaultText.Length > 0)
                {
                    names.Add($"{identifier}={defaultText}");
                    continue;
                }
            }
            names.Add(identifier);
        }
        return names;
    }
}
