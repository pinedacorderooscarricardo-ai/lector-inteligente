namespace Lector.Core.CodeAnalysis;

/// <summary>Declaraciones de tipos, propiedades, variables y asignaciones.</summary>
internal static class DeclarationParser
{
    /// <summary>
    /// Propiedades y miembros tipados: 'public string Nombre { get; set; }',
    /// 'public int Edad => _edad;', 'nombre: string;' y 'edad?: number'.
    /// </summary>
    internal static ParsedStatement? TryProperty(CodeStatementSpan span,
        IReadOnlyList<CodeToken> tokens, string? language, bool inTypeBody)
    {
        if (tokens.Count == 0) return null;
        // Miembros tipados de una interfaz o clase TypeScript/Python.
        if (inTypeBody && language is "typescript" or "javascript" or "python")
        {
            var start = TypeSyntax.SkipPrefix(tokens, 0);
            var colon = TokenSpan.FindIndex(tokens, start, t => t.Is(":"));
            if (colon > start &&
                TokenSpan.FindIndex(tokens, start, t => CodeVocabulary.AssignmentOperators.Contains(t.Text)) < 0 &&
                TokenSpan.FindIndex(tokens, start, t => t.Is("(")) < 0)
            {
                var nameIndex = colon - 1;
                var optional = nameIndex >= start && tokens[nameIndex].Is("?");
                if (optional) nameIndex--;
                if (nameIndex >= start && tokens[nameIndex].Kind == CodeTokenKind.Identifier)
                {
                    var typeTokens = TokenSpan.TakeUntil(
                        TokenSpan.Slice(tokens, colon + 1, tokens.Count), ";", ",");
                    if (typeTokens.Count > 0 && TypeSyntax.TypeLike(typeTokens))
                    {
                        return new ParsedStatement(span.Line, span.Text, "property", tokens,
                            Name: tokens[nameIndex].Text, TypeName: TypeSyntax.TypeText(typeTokens),
                            IsOptional: optional);
                    }
                }
            }
        }

        // Propiedad con llaves de acceso: '{ get; set; }'.
        if (language is "csharp" or "typescript")
        {
            var openBrace = TokenSpan.FindIndex(tokens, t => t.Is("{"));
            if (openBrace > 0)
            {
                var closeBrace = TokenSpan.FindLastIndex(tokens, tokens.Count, t => t.Is("}"));
                if (closeBrace > openBrace)
                {
                    var accessors = new List<string>();
                    for (var i = openBrace + 1; i < closeBrace; i++)
                    {
                        if (!tokens[i].IsWord("get") && !tokens[i].IsWord("set") &&
                            !tokens[i].IsWord("init") && !tokens[i].IsWord("add") &&
                            !tokens[i].IsWord("remove")) continue;
                        var accessor = tokens[i].Text.ToLowerInvariant();
                        if (!accessors.Contains(accessor)) accessors.Add(accessor);
                    }

                    var assign = TokenSpan.FindIndex(tokens, TokenSpan.IsAssignmentOperator);
                    if (accessors.Count > 0 && (assign < 0 || assign > closeBrace))
                    {
                        var nameIndex = TokenSpan.FindLastIndex(tokens, openBrace,
                            t => t.Kind == CodeTokenKind.Identifier);
                        if (nameIndex > 0)
                        {
                            var typeStart = TypeSyntax.SkipPrefix(tokens, 0);
                            var typeTokens = TokenSpan.Slice(tokens, typeStart, nameIndex);
                            if (TypeSyntax.TypeLike(typeTokens))
                            {
                                return new ParsedStatement(span.Line, span.Text, "property", tokens,
                                    Name: tokens[nameIndex].Text, TypeName: TypeSyntax.TypeText(typeTokens),
                                    Accessors: string.Join(",", accessors),
                                    ValueTokens: assign > closeBrace
                                        ? TokenSpan.TakeUntil(
                                            TokenSpan.Slice(tokens, assign + 1, tokens.Count), ";")
                                        : null);
                            }
                        }
                    }
                }
            }
        }

        // Propiedad con cuerpo de expresión: 'int Edad => _edad;'. No debe confundirse
        // con un método ('int F(int x) => ...') ni con una flecha asignada ('= x => ...').
        var arrow = TokenSpan.FindIndex(tokens, t => t.Is("=>"));
        // Un '(' en el cuerpo ('int Total => Sumar(a, b)') no invalida la
        // propiedad; solo uno antes de la flecha indicaría parámetros de método.
        if (arrow > 1 && TokenSpan.FindIndex(tokens.Take(arrow).ToArray(), t => t.Is("(")) < 0 &&
            TokenSpan.FindIndex(tokens, t => t.Is("=")) < 0)
        {
            var nameIndex = arrow - 1;
            if (tokens[nameIndex].Kind == CodeTokenKind.Identifier)
            {
                var typeStart = TypeSyntax.SkipPrefix(tokens, 0);
                var typeTokens = TokenSpan.Slice(tokens, typeStart, nameIndex);
                if (TypeSyntax.TypeLike(typeTokens))
                {
                    return new ParsedStatement(span.Line, span.Text, "property", tokens,
                        Name: tokens[nameIndex].Text, TypeName: TypeSyntax.TypeText(typeTokens),
                        Accessors: "get",
                        ValueTokens: TokenSpan.TakeUntil(
                            TokenSpan.Slice(tokens, arrow + 1, tokens.Count), ";"));
                }
            }
        }

        return null;
    }

    internal static bool TryClass(IReadOnlyList<CodeToken> tokens, out string kind, out string name,
        out string? bases)
    {
        kind = string.Empty;
        name = string.Empty;
        bases = null;
        if (tokens.Count == 0) return false;
        var index = TokenSpan.FindIndex(tokens, t => t.IsWord("class") || t.IsWord("interface") ||
            t.IsWord("struct") || t.IsWord("enum") || t.IsWord("record"));
        if (index < 0 || index + 1 >= tokens.Count) return false;
        if (tokens[index + 1].Kind != CodeTokenKind.Identifier) return false;
        kind = tokens[index].Text.ToLowerInvariant() switch
        {
            "interface" => "interface",
            "struct" => "struct",
            "enum" => "enum",
            "record" => "record",
            _ => "class"
        };
        name = tokens[index + 1].Text;

        // Bases tras el nombre hasta '{', ':' de Python o ';': en C# la lista
        // se introduce con ':' ('class Foo : Bar, IBaz'); en Python va entre
        // paréntesis ('class Foo(Base):'). Se conservan los nombres, sin
        // inventar relaciones más allá de la herencia declarada.
        var end = tokens.Count;
        var paren = 0;
        for (var i = index + 2; i < tokens.Count; i++)
        {
            if (tokens[i].Is("(") || tokens[i].Is("<")) paren++;
            else if (tokens[i].Is(")") || tokens[i].Is(">")) paren = Math.Max(0, paren - 1);
            else if (paren == 0 && (tokens[i].Is("{") || tokens[i].Is(";") ||
                     (tokens[i].Is(":") && bases is null && i > index + 2 && tokens[i - 1].Is(")")) ||
                     tokens[i].IsWord("where")))
            {
                end = i;
                break;
            }
        }
        var baseTokens = TokenSpan.Slice(tokens, index + 2, end)
            .Where(t => !t.Is(":") && !t.Is("(") && !t.Is(")"))
            .ToArray();
        if (baseTokens.Length > 0)
        {
            var text = TokenSpan.JoinSpaced(baseTokens)
                .Replace(" <", "<").Replace("> ", ">").Replace(" ,", ",").Trim();
            if (text.Length > 0) bases = text;
        }
        return true;
    }

    internal static ParsedStatement? TryAssignment(CodeStatementSpan span,
        IReadOnlyList<CodeToken> tokens, bool inTypeBody)
    {
        if (tokens.Count == 0) return null;
        // Solo una asignación de nivel superior: 'foo(x = 5)' no asigna 'foo(x'.
        // Una sola pasada llevando la profundidad (antes: DepthAt(i) por cada
        // candidato, O(n²) con muchas asignaciones anidadas: 'f(x=1, x=1, …)').
        // `depth` al entrar en i equivale exactamente a DepthAt(tokens, i).
        var assignIndex = -1;
        var depth = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            if (depth == 0 && TokenSpan.IsAssignmentOperator(tokens[i]))
            {
                assignIndex = i;
                break;
            }
            if (tokens[i].Is("(") || tokens[i].Is("[") || tokens[i].Is("{")) depth++;
            else if (tokens[i].Is(")") || tokens[i].Is("]") || tokens[i].Is("}"))
                depth = Math.Max(0, depth - 1);
        }
        if (assignIndex <= 0)
            return null;

        var left = TokenSpan.Slice(tokens, 0, assignIndex);
        var right = TokenSpan.Slice(tokens, assignIndex + 1, tokens.Count);
        var op = tokens[assignIndex].Text;

        // Asignación múltiple ('a, b = 1, 2') o declaradores ('int a, b = 2'):
        // narrarlos como variable única inventaría un tipo. Reserva literal.
        if (TokenSpan.HasTopLevelComma(left))
            return new ParsedStatement(span.Line, span.Text, "fallback", tokens, WasFallback: true);

        if (TryVariable(left, out var name, out var typeName, out var valueStart))
            return new ParsedStatement(span.Line, span.Text, inTypeBody ? "field" : "variable", tokens,
                Name: name, TypeName: typeName, ValueTokens: TokenSpan.Slice(right, valueStart, right.Count));

        return new ParsedStatement(span.Line, span.Text, "assignment", tokens,
            Target: TokenSpan.Join(left), Operator: op, ValueTokens: right);
    }

    /// <summary>Incrementos y decrementos aislados: 'i++;', '--contador;'.</summary>
    internal static ParsedStatement? TryIncrement(CodeStatementSpan span,
        IReadOnlyList<CodeToken> tokens)
    {
        if (tokens.Count == 0) return null;
        var index = TokenSpan.FindIndex(tokens, t => t.Is("++") || t.Is("--"));
        if (index < 0) return null;

        var nameIndex = index == 0 ? index + 1 : index - 1;
        if (nameIndex < 0 || nameIndex >= tokens.Count ||
            tokens[nameIndex].Kind != CodeTokenKind.Identifier)
            return null;

        foreach (var token in tokens)
        {
            if (token.Is("++") || token.Is("--") || token.Is(";") ||
                token.Kind == CodeTokenKind.Identifier)
                continue;
            return null;
        }

        return new ParsedStatement(span.Line, span.Text, "increment", tokens,
            Name: tokens[nameIndex].Text, Operator: tokens[index].Text);
    }

    /// <summary>Declaraciones sin valor inicial ('int x;', 'let y;', 'x: int').</summary>
    internal static ParsedStatement? TryDeclaration(CodeStatementSpan span,
        IReadOnlyList<CodeToken> tokens, string? language, bool inTypeBody)
    {
        if (tokens.Count == 0) return null;
        var end = tokens.Count;
        while (end > 0 && tokens[end - 1].Is(";")) end--;
        var slice = TokenSpan.Slice(tokens, 0, end);
        if (slice.Count == 0) return null;

        // Declaradores múltiples ('int a, b;'): quedarse con el último nombre
        // y tratar el resto como tipo sería inventar. Reserva literal.
        if (TokenSpan.HasTopLevelComma(slice))
            return new ParsedStatement(span.Line, span.Text, "fallback", tokens, WasFallback: true);

        var start = 0;
        var declarationMarker = false;
        while (start < slice.Count && slice[start].Kind == CodeTokenKind.Keyword &&
               CodeVocabulary.ModifierWords.Contains(slice[start].Text))
        {
            if (slice[start].IsWord("const") || slice[start].IsWord("let") ||
                slice[start].IsWord("var"))
                declarationMarker = true;
            start++;
        }
        if (start >= slice.Count) return null;

        var kind = inTypeBody ? "field" : "variable";

        // Anotación sin valor: 'x: int' (Python/TypeScript).
        if (language is "python" or "typescript" && start + 2 < slice.Count &&
            slice[start].Kind == CodeTokenKind.Identifier && slice[start + 1].Is(":"))
        {
            var typeTokens = TokenSpan.Slice(slice, start + 2, slice.Count);
            if (TypeSyntax.TypeLike(typeTokens))
                return new ParsedStatement(span.Line, span.Text, kind, tokens,
                    Name: slice[start].Text, TypeName: TypeSyntax.TypeText(typeTokens));
        }

        // Solo queda el nombre: 'let y;' o 'const y;' sin tipo.
        if (start == slice.Count - 1 && slice[start].Kind == CodeTokenKind.Identifier)
        {
            if (!declarationMarker && !inTypeBody) return null;
            return new ParsedStatement(span.Line, span.Text, kind, tokens,
                Name: slice[start].Text);
        }

        // Tipo y nombre: 'int x;', 'private readonly List<int> _datos;'.
        if (slice.Count - start >= 2 && slice[^1].Kind == CodeTokenKind.Identifier)
        {
            var typeTokens = TokenSpan.Slice(slice, start, slice.Count - 1);
            if (TypeSyntax.TypeLike(typeTokens))
                return new ParsedStatement(span.Line, span.Text, kind, tokens,
                    Name: slice[^1].Text, TypeName: TypeSyntax.TypeText(typeTokens));
        }

        return null;
    }

    private static bool TryVariable(IReadOnlyList<CodeToken> left, out string name,
        out string? typeName, out int valueStart)
    {
        name = string.Empty;
        typeName = null;
        valueStart = 0;
        if (left.Count == 0) return false;

        // JS/TS: const | let | var nombre
        if (left.Count >= 2 && (left[0].IsWord("const") || left[0].IsWord("let") ||
                                left[0].IsWord("var")))
        {
            if (left[1].Kind == CodeTokenKind.Identifier)
            {
                name = left[1].Text;
                return true;
            }
        }

        // Se ignoran modificadores de acceso/estado: 'public int edad' es una
        // declaración con tipo, no una asignación con destino 'publicint edad'.
        var start = 0;
        while (start < left.Count && left[start].Kind == CodeTokenKind.Keyword &&
               CodeVocabulary.ModifierWords.Contains(left[start].Text))
            start++;
        var typed = TokenSpan.Slice(left, start, left.Count);

        // Python/TS anotado: nombre : Tipo
        if (typed.Count >= 3 && typed[0].Kind == CodeTokenKind.Identifier && typed[1].Is(":"))
        {
            name = typed[0].Text;
            typeName = typed[2].Text;
            return true;
        }

        // C con puntero: int * nombre
        if (typed.Count == 3 && typed[0].Kind is CodeTokenKind.Identifier or CodeTokenKind.Keyword &&
            typed[1].Is("*") && typed[2].Kind == CodeTokenKind.Identifier)
        {
            name = typed[2].Text;
            typeName = typed[0].Text + "*";
            return true;
        }

        // Tipo + nombre: int edad, String nombre, List<int> datos, int[] valores.
        if (typed.Count >= 2 && typed[typed.Count - 1].Kind == CodeTokenKind.Identifier &&
            typed[0].Kind is CodeTokenKind.Identifier or CodeTokenKind.Keyword &&
            typed.Take(typed.Count - 1).All(t =>
                t.Kind is CodeTokenKind.Identifier or CodeTokenKind.Keyword ||
                t.Is("[") || t.Is("]") || t.Is("*") || t.Is("<") || t.Is(">") || t.Is(",")))
        {
            name = typed[typed.Count - 1].Text;
            typeName = TokenSpan.Join(TokenSpan.Slice(typed, 0, typed.Count - 1));
            return true;
        }

        // Modificador + nombre sin tipo: 'const total', 'public edad'.
        if (typed.Count == 1 && typed[0].Kind == CodeTokenKind.Identifier && start > 0)
        {
            name = typed[0].Text;
            return true;
        }

        // Sin tipo: asignación sencilla (se narra como asignación, no como declaración).
        return false;
    }
}
