using Lector.Core.Abstractions;
using Lector.Core.Configuration;
using Lector.Shared.Enums;

namespace Lector.Core.CodeAnalysis;

/// <summary>
/// Convierte estructuras reconocidas en frases habladas. No inventa intenciones ni
/// significados: solo nombra la construcción y su contenido literal.
/// </summary>
internal static class StatementNarrator
{
    public static CodeStatement Narrate(ParsedStatement statement, CodeReadingOptions options)
    {
        var es = options.Culture == ProcessingCulture.Spanish;
        if (!options.ReadComments && statement.Kind == "comment")
            return new CodeStatement(statement.Line, statement.Original, string.Empty, string.Empty,
                statement.Kind, statement.WasFallback, statement.Depth, statement.CommentTail);

        var policy = new NarrationPolicy(options.ReadStrings, options.SymbolMode,
            options.SymbolExceptions, options.IdentifierStyle);

        var expression = ExpressionNarrator.NarrateTokens(statement.ValueTokens ?? Array.Empty<CodeToken>(),
            options.Culture, policy);
        var name = Pronounce(statement.Name, options);
        var type = TypeName(statement.TypeName, es);
        var value = expression;

        var natural = string.Empty;
        var explanation = string.Empty;

        switch (statement.Kind)
        {
            case "comment":
                var comment = statement.Value ?? string.Empty;
                natural = es ? $"Comentario: {comment}." : $"Comment: {comment}.";
                explanation = es ? $"Comentario: {comment}." : $"Comment: {comment}.";
                break;

            case "import":
                var module = statement.Value ?? string.Empty;
                natural = es ? $"Importa {module}." : $"Imports {module}.";
                explanation = es ? $"Se incorpora el módulo o biblioteca {module}."
                    : $"The module or library {module} is included.";
                break;

            case "class":
            case "interface":
            case "struct":
            case "enum":
            case "record":
                var kindEs = statement.Kind switch
                {
                    "interface" => "Interfaz", "struct" => "Estructura", "enum" => "Enumeración",
                    "record" => "Registro", _ => "Clase"
                };
                var kindExplanationEs = kindEs.ToLowerInvariant();
                var kindEn = char.ToUpperInvariant(statement.Kind[0]) + statement.Kind[1..];
                natural = es ? $"{kindEs} {name}." : $"{kindEn} {name}.";
                explanation = es ? $"Se define la {kindExplanationEs} {name}."
                    : $"The {statement.Kind} {name} is defined.";
                break;

            case "function":
                var parameters = FormatParameters(statement.Parameters, es);
                natural = es ? $"Función {name}{parameters}." : $"Function {name}{parameters}.";
                explanation = es ? $"Se define la función {name}{parameters}."
                    : $"The function {name}{parameters} is defined.";
                break;

            case "if":
                natural = es ? $"Si {value}, entonces." : $"If {value}, then.";
                explanation = es ? $"Se evalúa la condición {value} y, si es cierta, se ejecuta el bloque."
                    : $"The condition {value} is evaluated and the block runs if true.";
                break;

            case "elseif":
                natural = es ? $"En caso contrario, si {value}, entonces." : $"Else if {value}, then.";
                explanation = es ? $"Se evalúa una condición alternativa {value}."
                    : $"An alternative condition {value} is evaluated.";
                break;

            case "else":
                natural = es ? "En caso contrario." : "Otherwise.";
                explanation = es ? "Se ejecuta este bloque cuando la condición anterior no se cumple."
                    : "This block runs when the previous condition is false.";
                break;

            case "for":
                // Las tres expresiones del bucle se narran con la MISMA política que
                // el resto de construcciones: antes se usaba la API histórica con
                // opciones por defecto y se descartaba la tercera expresión.
                var forParts = new List<string>();
                var partCount = Math.Max(statement.PartTokens?.Count ?? 0, statement.Parts?.Count ?? 0);
                for (var p = 0; p < partCount; p++)
                {
                    var partTokens = statement.PartTokens is not null && p < statement.PartTokens.Count
                        ? statement.PartTokens[p]
                        : null;
                    var partText = statement.Parts is not null && p < statement.Parts.Count
                        ? statement.Parts[p]
                        : null;
                    forParts.Add(ExpressionNarrator.NarratePart(partTokens, partText, options.Language,
                        options.Culture, policy));
                }
                var init = forParts.Count > 0 ? forParts[0] : string.Empty;
                var condition = forParts.Count > 1 ? forParts[1] : string.Empty;
                var step = forParts.Count > 2 ? forParts[2] : string.Empty;
                var forClauses = new List<string>();
                if (!string.IsNullOrWhiteSpace(init))
                    forClauses.Add(es ? $"comienza con {init}" : $"starts with {init}");
                if (!string.IsNullOrWhiteSpace(condition))
                    forClauses.Add(es ? $"continúa mientras {condition}" : $"continues while {condition}");
                if (!string.IsNullOrWhiteSpace(step))
                    forClauses.Add(es ? $"en cada iteración {step}" : $"on each iteration {step}");
                var forBody = forClauses.Count > 0
                    ? string.Join("; ", forClauses)
                    : (es ? "sin expresiones reconocidas" : "with no recognized expressions");
                natural = es ? $"Bucle para: {forBody}." : $"For loop: {forBody}.";
                explanation = es ? $"Se repite un bloque: {forBody}." : $"A block repeats: {forBody}.";
                break;

            case "foreach":
                natural = es ? $"Para cada {name} en {value}." : $"For each {name} in {value}.";
                explanation = es ? $"Se recorre {value} y en cada iteración {name} toma el elemento actual."
                    : $"{value} is traversed and {name} takes the current element.";
                break;

            case "while":
                natural = es ? $"Mientras {value}." : $"While {value}.";
                explanation = es ? $"Se repite el bloque mientras se cumpla {value}."
                    : $"The block repeats while {value} holds.";
                break;

            case "do":
                natural = es ? "Bucle hacer mientras." : "Do loop.";
                explanation = es ? "Se ejecuta el bloque al menos una vez y se repite según su condición."
                    : "The block runs at least once and repeats according to its condition.";
                break;

            case "switch":
                natural = es ? $"Selección según {value}." : $"Selection based on {value}.";
                explanation = es ? $"Se elige una rama según el valor {value}."
                    : $"A branch is chosen based on {value}.";
                break;

            case "case":
                natural = es ? $"Caso {value}." : $"Case {value}.";
                explanation = es ? $"Rama correspondiente al valor {value}." : $"Branch for value {value}.";
                break;

            case "try":
                natural = es ? "Intentar." : "Try.";
                explanation = es ? "Se ejecuta un bloque que puede producir una excepción."
                    : "A block that may raise an exception is executed.";
                break;

            case "catch":
                natural = es ? $"Si se produce una excepción {value}." : $"If an exception {value} occurs.";
                explanation = es ? "Se gestiona la excepción producida por el bloque anterior."
                    : "The exception raised by the previous block is handled.";
                break;

            case "finally":
                natural = es ? "Finalmente." : "Finally.";
                explanation = es ? "Se ejecuta este bloque con independencia del resultado anterior."
                    : "This block runs regardless of the previous result.";
                break;

            case "throw":
                natural = es ? $"Lanza {value}." : $"Throws {value}.";
                explanation = es ? $"Se produce una excepción con {value}." : $"An exception with {value} is raised.";
                break;

            case "return":
                natural = string.IsNullOrWhiteSpace(value)
                    ? (es ? "Devuelve." : "Returns.")
                    : (es ? $"Devuelve el valor de {value}." : $"Returns the value of {value}.");
                explanation = es ? $"La función termina y devuelve {value}."
                    : $"The function ends and returns {value}.";
                break;

            case "variable":
                var typeText = string.IsNullOrEmpty(type) ? string.Empty : $" de tipo {type}";
                natural = es
                    ? $"Variable {name}{typeText}, con valor {value}."
                    : $"Variable {name}{typeText}, with value {value}.";
                explanation = es
                    ? $"Se declara la variable {name}{typeText} con el valor {value}."
                    : $"The variable {name}{typeText} is declared with the value {value}.";
                break;

            case "assignment":
                var target = Pronounce(statement.Target, options);
                var op = SymbolWord(statement, options);
                natural = $"{target} {op} {value}.";
                explanation = es ? $"Se almacena en {target} el resultado de {value}."
                    : $"The result of {value} is stored in {target}.";
                break;

            case "call":
                var args = string.IsNullOrWhiteSpace(value)
                    ? string.Empty
                    : (es ? " con " + value : " with " + value);
                natural = es ? $"Llama a {name}{args}." : $"Calls {name}{args}.";
                explanation = es ? $"Se invoca {name} para realizar su operación."
                    : $"{name} is invoked to perform its operation.";
                break;

            case "property":
                natural = $"{Pronounce(statement.Name, options)}: {value}.";
                explanation = es ? $"Se establece {name} con el valor {value}."
                    : $"{name} is set to {value}.";
                break;

            case "html":
                natural = NarrateHtml(statement, options, es);
                explanation = es
                    ? $"Se {(statement.IsClosingTag ? "cierra" : "abre")} el elemento {statement.Tag}."
                    : $"The {statement.Tag} element is {(statement.IsClosingTag ? "closed" : "opened")}.";
                break;

            case "type":
                natural = es ? $"Tipo {name}." : $"Type {name}.";
                explanation = es ? $"Se define el tipo {name}." : $"The type {name} is defined.";
                break;

            case "at-rule":
                natural = es ? $"Regla {statement.Name}: {statement.Value}." : $"{statement.Name} rule: {statement.Value}.";
                explanation = es ? $"Se aplica la regla de estilo {statement.Name}."
                    : $"The {statement.Name} style rule is applied.";
                break;

            case "selector":
                var declarations = NarrateCssDeclarations(statement, options, es);
                natural = es
                    ? $"Selector {statement.Name}{(declarations.Length > 0 ? $" con las propiedades {declarations}" : string.Empty)}."
                    : $"Selector {statement.Name}{(declarations.Length > 0 ? $" with properties {declarations}" : string.Empty)}.";
                explanation = es ? $"Se define el estilo del selector {statement.Name}."
                    : $"The style for selector {statement.Name} is defined.";
                break;

            case "json":
                var json = NarrateJson(statement, options);
                natural = es ? $"Datos JSON: {json}." : $"JSON data: {json}.";
                explanation = es ? $"Se declaran datos JSON: {json}." : $"JSON data is declared: {json}.";
                break;

            case "shebang":
                var interpreter = (statement.Value ?? string.Empty).TrimStart('#', '!').Trim();
                natural = es ? $"Intérprete {interpreter}." : $"Interpreter {interpreter}.";
                explanation = es ? $"El archivo se ejecuta con el intérprete {interpreter}."
                    : $"The file runs with the {interpreter} interpreter.";
                break;

            case "php":
                natural = es ? "Bloque PHP." : "PHP block.";
                explanation = es ? "Comienza un bloque de código PHP." : "A PHP code block begins.";
                break;

            case "end":
                natural = es ? "Fin del bloque." : "End of block.";
                explanation = es ? "Termina el bloque de control iniciado antes."
                    : "The previously opened control block ends.";
                break;

            case "sql":
                var sql = SqlText(statement, options);
                natural = $"{sql}.";
                explanation = es ? $"Se ejecuta la sentencia: {sql}." : $"The statement is executed: {sql}.";
                break;

            default:
                var literal = ExpressionNarrator.NarrateTokens(statement.Tokens, options.Culture, policy);
                natural = es ? $"Código: {literal}." : $"Code: {literal}.";
                explanation = es ? $"Instrucción no interpretada: {literal}."
                    : $"Uninterpreted statement: {literal}.";
                break;
        }

        if (options.ReadComments && !string.IsNullOrWhiteSpace(statement.CommentTail))
        {
            var tail = statement.CommentTail;
            natural += es ? $" Comentario: {tail}." : $" Comment: {tail}.";
            explanation += es ? $" Comentario: {tail}." : $" Comment: {tail}.";
        }

        return new CodeStatement(statement.Line, statement.Original, natural, explanation,
            statement.Kind, statement.WasFallback, statement.Depth, statement.CommentTail);
    }

    private static string SymbolWord(ParsedStatement statement, CodeReadingOptions options) =>
        options.SymbolMode == SymbolMode.Verbatim
            ? statement.Operator ?? string.Empty
            : ExpressionNarrator.OperatorWord(statement.Operator ?? "=", options.Culture);

    private static string Pronounce(string? value, CodeReadingOptions options)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        return options.IdentifierStyle == IdentifierPronunciation.Natural
            ? ExpressionNarrator.PronounceIdentifier(value, options.Culture)
            : value;
    }

    private static string FormatParameters(IReadOnlyList<string>? parameters, bool spanish)
    {
        if (parameters is null || parameters.Count == 0) return string.Empty;
        var spoken = parameters.Select(p => ExpressionNarrator.PronounceIdentifier(p,
            spanish ? ProcessingCulture.Spanish : ProcessingCulture.English)).ToArray();
        if (spanish)
            return spoken.Length == 1
                ? $" con parámetro {spoken[0]}"
                : $" con parámetros {string.Join(", ", spoken[..^1])} y {spoken[^1]}";
        return $" with parameters {string.Join(", ", spoken)}";
    }

    private static string TypeName(string? type, bool spanish)
    {
        if (string.IsNullOrWhiteSpace(type)) return string.Empty;
        var lower = type.ToLowerInvariant().TrimEnd('*');
        if (!spanish) return type;
        return lower switch
        {
            "int" or "integer" or "long" or "short" => "entera",
            "string" or "char" => "de texto",
            "bool" or "boolean" => "booleana",
            "float" or "double" or "decimal" => "decimal",
            "void" => "vacía",
            _ => type
        };
    }

    private static string NarrateHtml(ParsedStatement statement, CodeReadingOptions options, bool spanish)
    {
        var culture = options.Culture;
        var policy = new NarrationPolicy(options.ReadStrings, options.SymbolMode,
            options.SymbolExceptions, options.IdentifierStyle);
        var language = options.Language ?? "html";
        var tag = statement.Tag ?? string.Empty;
        if (statement.IsClosingTag)
            return spanish ? $"Cierre de etiqueta {tag}." : $"Closing {tag} tag.";

        var text = statement.SelfClosing
            ? (spanish ? $"Etiqueta {tag} autocerrada" : $"Self-closing {tag} tag")
            : (spanish ? $"Apertura de etiqueta {tag}" : $"Opening {tag} tag");

        if (!string.IsNullOrWhiteSpace(statement.Attributes))
        {
            var attributes = ExpressionNarrator.NarratePart(null, statement.Attributes, language, culture, policy);
            text += spanish ? $" con atributos {attributes}" : $" with attributes {attributes}";
        }
        if (!string.IsNullOrWhiteSpace(statement.Content))
        {
            var content = ExpressionNarrator.NarratePart(null, statement.Content, language, culture, policy);
            text += spanish ? $", contenido {content}" : $", content {content}";
        }
        text += ".";

        if (statement.HasClosingTag)
            text += spanish ? $" Cierre de etiqueta {tag}." : $" Closing {tag} tag.";
        return text;
    }

    private static string NarrateCssDeclarations(ParsedStatement statement, CodeReadingOptions options,
        bool spanish)
    {
        var tokens = statement.Tokens;
        var open = Array.FindIndex(tokens.ToArray(), t => t.Is("{"));
        if (open < 0) return string.Empty;
        var close = Array.FindLastIndex(tokens.ToArray(), t => t.Is("}"));
        if (close <= open) close = tokens.Count;

        var policy = new NarrationPolicy(options.ReadStrings, options.SymbolMode,
            options.SymbolExceptions, options.IdentifierStyle);
        var declarations = new List<string>();
        var start = open + 1;
        for (var i = start; i <= close; i++)
        {
            if (i != close && !tokens[i].Is(";")) continue;
            if (i == start) { start = i + 1; continue; }
            var part = tokens.Skip(start).Take(i - start).ToArray();
            var colon = Array.FindIndex(part, t => t.Is(":"));
            if (colon > 0)
            {
                var key = string.Concat(part.Take(colon).Select(t => t.Text));
                var value = ExpressionNarrator.NarrateTokens(part.Skip(colon + 1).ToArray(),
                    options.Culture, policy);
                declarations.Add($"{key}: {value}");
            }
            start = i + 1;
        }
        return string.Join(spanish ? ", " : ", ", declarations);
    }

    private static string NarrateJson(ParsedStatement statement, CodeReadingOptions options)
    {
        var culture = options.Culture;
        var policy = new NarrationPolicy(options.ReadStrings, options.SymbolMode,
            options.SymbolExceptions, options.IdentifierStyle);
        var tokens = statement.Tokens;
        var start = 0;
        var end = tokens.Count;
        if (start < end && (tokens[start].Is("{") || tokens[start].Is("["))) start++;
        if (end > start && (tokens[end - 1].Is("}") || tokens[end - 1].Is("]"))) end--;

        var parts = new List<string>();
        var depth = 0;
        var partStart = start;
        for (var i = start; i <= end; i++)
        {
            var boundary = i == end || (depth == 0 && tokens[i].Is(","));
            if (boundary)
            {
                if (i > partStart)
                {
                    var part = tokens.Skip(partStart).Take(i - partStart).ToArray();
                    var colon = Array.FindIndex(part, t => t.Is(":"));
                    if (colon > 0)
                    {
                        var key = ExpressionNarrator.NarrateTokens(part.Take(colon).ToArray(), culture, policy);
                        var value = ExpressionNarrator.NarrateTokens(part.Skip(colon + 1).ToArray(), culture, policy);
                        parts.Add($"{key}: {value}");
                    }
                    else
                    {
                        parts.Add(ExpressionNarrator.NarrateTokens(part, culture, policy));
                    }
                }
                partStart = i + 1;
                continue;
            }
            if (tokens[i].Is("{") || tokens[i].Is("[")) depth++;
            else if (tokens[i].Is("}") || tokens[i].Is("]")) depth = Math.Max(0, depth - 1);
        }

        return string.Join("; ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
    }

    private static string SqlText(ParsedStatement statement, CodeReadingOptions options)
    {
        var policy = new NarrationPolicy(options.ReadStrings, options.SymbolMode,
            options.SymbolExceptions, IdentifierPronunciation.Verbatim);
        var tokens = statement.Tokens.Select(t => t.Is("*")
            ? new CodeToken(CodeTokenKind.Identifier,
                options.Culture == ProcessingCulture.Spanish ? "asterisco" : "asterisk", t.Line, t.Start, t.End)
            : t).ToArray();
        return ExpressionNarrator.NarrateTokens(tokens, options.Culture, policy);
    }
}
