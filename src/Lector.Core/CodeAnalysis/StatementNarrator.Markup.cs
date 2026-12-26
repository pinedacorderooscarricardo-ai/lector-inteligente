using Lector.Core.Abstractions;
using Lector.Core.Configuration;
using Lector.Core.SymbolProcessing;
using Lector.Shared.Enums;

namespace Lector.Core.CodeAnalysis;

internal static partial class StatementNarrator
{
    private static (string Natural, string Explanation) NarrateMarkupOrData(NarrationContext context)
    {
        var statement = context.Statement;
        var options = context.Options;
        var es = context.Spanish;
        var name = context.Name;
        var value = context.Value;

        var natural = string.Empty;
        var explanation = string.Empty;

        switch (statement.Kind)
        {
            case "css-declaration":
                natural = es ? $"Declaración {name}: {value}." : $"Declaration {name}: {value}.";
                explanation = es ? $"Se aplica la propiedad {name} con el valor {value}."
                    : $"The property {name} is applied with the value {value}.";
                break;

            case "preprocessor":
                var directiveValue = string.IsNullOrWhiteSpace(value) ? string.Empty : $" {value}";
                natural = es ? $"Directiva {name}{directiveValue}." : $"Directive {name}{directiveValue}.";
                explanation = es ? $"Se procesa la directiva {name}{directiveValue} antes de compilar."
                    : $"The {name}{directiveValue} directive is processed before compilation.";
                break;

            case "doctype":
                var documentType = string.IsNullOrWhiteSpace(value) ? string.Empty : $" {value}";
                natural = es ? $"Tipo de documento:{documentType}." : $"Document type:{documentType}.";
                explanation = es ? $"Se declara el tipo de documento{documentType}."
                    : $"The document type{documentType} is declared.";
                break;

            case "text":
                var contentText = (statement.Value ?? string.Empty).Trim();
                natural = es ? $"Texto: {contentText}." : $"Text: {contentText}.";
                explanation = es ? $"Se lee el contenido textual: {contentText}."
                    : $"The text content is read: {contentText}.";
                break;

            case "html":
                natural = NarrateHtml(statement, options, es);
                explanation = es
                    ? $"Se {(statement.IsClosingTag ? "cierra" : "abre")} el elemento {statement.Tag}."
                    : $"The {statement.Tag} element is {(statement.IsClosingTag ? "closed" : "opened")}.";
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

            case "sql":
                var sql = SqlText(statement, options);
                natural = $"{sql}.";
                explanation = es ? $"Se ejecuta la sentencia: {sql}." : $"The statement is executed: {sql}.";
                break;
        }

        return (natural, explanation);
    }

    private static string NarrateHtml(ParsedStatement statement, CodeReadingOptions options, bool spanish)
    {
        var culture = options.Culture;
        var policy = NarrationPolicy.FromOptions(options);
        var language = options.Language ?? "html";
        var tag = statement.Tag ?? string.Empty;
        if (statement.IsClosingTag)
            return spanish ? $"Cierre de etiqueta {tag}." : $"Closing {tag} tag.";

        var text = statement.SelfClosing
            ? (spanish ? $"Etiqueta {tag} autocerrada" : $"Self-closing {tag} tag")
            : (spanish ? $"Apertura de etiqueta {tag}" : $"Opening {tag} tag");

        if (!string.IsNullOrWhiteSpace(statement.Attributes))
        {
            var attributes = NarrateHtmlAttributes(statement.Attributes, language, culture, policy, spanish);
            text += spanish ? $" con atributos {attributes}" : $" with attributes {attributes}";
        }
        if (!string.IsNullOrWhiteSpace(statement.Content))
        {
            // El contenido entre etiquetas es texto, no código: se lee tal cual
            // (sin tokenizarlo, que convertiría '!' en «no» o '+' en «más»).
            var content = statement.Content.Trim();
            text += spanish ? $", contenido {content}" : $", content {content}";
        }
        text += ".";

        if (statement.HasClosingTag)
            text += spanish ? $" Cierre de etiqueta {tag}." : $" Closing {tag} tag.";
        return text;
    }

    /// <summary>
    /// Atributos HTML como pares nombre/valor («clase caja, identificador
    /// principal») en vez de la lectura literal «class igual a caja»: el signo
    /// '=' no aporta significado en un atributo y los nombres habituales
    /// (class, id) tienen lectura propia en español.
    /// </summary>
    private static string NarrateHtmlAttributes(string attributes, string language,
        ProcessingCulture culture, NarrationPolicy policy, bool spanish)
    {
        var tokens = SourceLexer.Tokenize(attributes, language);
        var parts = new List<string>();
        var i = 0;
        while (i < tokens.Count)
        {
            var token = tokens[i];
            if (token.Kind is not (CodeTokenKind.Identifier or CodeTokenKind.Keyword))
            {
                i++;
                continue;
            }

            var name = token.Text;
            var spokenName = spanish && CodeVocabulary.SpanishHtmlAttributeWords.TryGetValue(name, out var attributeWord)
                ? attributeWord
                : ExpressionNarrator.PronounceIdentifier(name, culture);

            i++;
            if (i < tokens.Count && tokens[i].Is("="))
            {
                i++;
                var valueTokens = new List<CodeToken>();
                while (i < tokens.Count && tokens[i].Kind != CodeTokenKind.NewLine &&
                       !(tokens[i].Kind is CodeTokenKind.Identifier or CodeTokenKind.Keyword &&
                         i + 1 < tokens.Count && tokens[i + 1].Is("=")))
                {
                    valueTokens.Add(tokens[i]);
                    i++;
                }

                var value = ExpressionNarrator.NarrateTokens(valueTokens, culture, policy);
                parts.Add(string.IsNullOrEmpty(value) ? spokenName : $"{spokenName} {value}");
            }
            else
            {
                parts.Add(spokenName);
            }
        }

        return parts.Count > 0
            ? string.Join(", ", parts)
            : ExpressionNarrator.NarratePart(null, attributes, language, culture, policy);
    }

    private static string NarrateCssDeclarations(ParsedStatement statement, CodeReadingOptions options,
        bool spanish)
    {
        var tokens = statement.Tokens;
        // Sin ToArray(): se recorre la lista dos veces como mucho y no se copia.
        var open = -1;
        for (var i = 0; i < tokens.Count; i++)
            if (tokens[i].Is("{")) { open = i; break; }
        if (open < 0) return string.Empty;
        var close = -1;
        for (var i = tokens.Count - 1; i >= 0; i--)
            if (tokens[i].Is("}")) { close = i; break; }
        if (close <= open) close = tokens.Count;

        var policy = NarrationPolicy.FromOptions(options);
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
        var policy = NarrationPolicy.FromOptions(options);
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
        // Se respeta el estilo de identificadores del usuario (antes se forzaba
        // Verbatim); las comas de las listas SQL se conservan como pausa para
        // que «nombre, edad» no se lea como un solo nombre.
        var policy = NarrationPolicy.FromOptions(options) with
        {
            KeepListPunctuation = true
        };
        var tokens = statement.Tokens.Select(t => t.Is("*") &&
                options.SymbolMode is not (SymbolMode.Verbatim or SymbolMode.Literal)
                ? new CodeToken(CodeTokenKind.Identifier,
                    options.Culture == ProcessingCulture.Spanish ? "asterisco" : "asterisk", t.Line, t.Start, t.End)
                : t).ToArray();
        return ExpressionNarrator.NarrateTokens(tokens, options.Culture, policy);
    }
}
