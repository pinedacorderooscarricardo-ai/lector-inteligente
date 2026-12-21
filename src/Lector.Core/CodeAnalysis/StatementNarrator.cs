using Lector.Core.Abstractions;
using Lector.Core.Configuration;
using Lector.Core.SymbolProcessing;
using Lector.Shared.Enums;

namespace Lector.Core.CodeAnalysis;

/// <summary>
/// Convierte estructuras reconocidas en frases habladas. No inventa intenciones ni
/// significados: solo nombra la construcción y su contenido literal.
///
/// Punto de entrada único (<see cref="Narrate"/>): prepara el contexto ya
/// narrado (nombre, tipo y valor como expresión) y despacha por
/// responsabilidad —declaraciones, definiciones de función y anotaciones,
/// control de flujo, asignaciones/llamadas/retornos y marcado/datos—
/// sin una clase por construcción. Las palabras de pronunciación (tipos,
/// «void», atributos HTML) no viven aquí: son la tabla única de
/// <see cref="CodeVocabulary"/>, compartida con <see cref="ExpressionNarrator"/>.
/// </summary>
internal static class StatementNarrator
{
    /// <summary>
    /// Datos de una instrucción compartidos por los manejadores. Nombre, tipo y
    /// valor se narran solo la primera vez que se leen: un comentario o un
    /// import no paga la narración completa de la expresión.
    /// </summary>
    private sealed record NarrationContext(
        ParsedStatement Statement,
        CodeReadingOptions Options,
        bool Spanish,
        NarrationPolicy Policy,
        Func<string> NameFactory,
        Func<string> TypeFactory,
        Func<string> ValueFactory)
    {
        private string? _name;
        private string? _type;
        private string? _value;

        public string Name => _name ??= NameFactory();
        public string Type => _type ??= TypeFactory();
        public string Value => _value ??= ValueFactory();
    }

    public static CodeStatement Narrate(ParsedStatement statement, CodeReadingOptions options)
    {
        var es = options.Culture == ProcessingCulture.Spanish;
        if (!options.ReadComments && statement.Kind == "comment")
            return new CodeStatement(statement.Line, statement.Original, string.Empty, string.Empty,
                statement.Kind, statement.WasFallback, statement.Depth, statement.CommentTail);

        var policy = NarrationPolicy.FromOptions(options);

        var context = new NarrationContext(
            statement,
            options,
            es,
            policy,
            NameFactory: () => Pronounce(statement.Name, options),
            TypeFactory: () => TypeName(statement.TypeName, es,
                options.IdentifierStyle == IdentifierPronunciation.Natural),
            ValueFactory: () => ExpressionNarrator.NarrateTokens(
                statement.ValueTokens ?? Array.Empty<CodeToken>(), options.Culture, policy));

        var (natural, explanation) = statement.Kind switch
        {
            "comment" => NarrateComment(context),
            "import" or "class" or "interface" or "struct" or "enum" or "record"
                or "namespace" or "variable" or "field" or "property" or "type"
                => NarrateDeclaration(context),
            "function" or "decorator" or "attribute" => NarrateDefinition(context),
            "if" or "elseif" or "else" or "for" or "foreach" or "while" or "do"
                or "switch" or "case" or "try" or "catch" or "finally" or "with"
                or "jump" or "end"
                => NarrateControlFlow(context),
            "new" or "throw" or "return" or "assignment" or "call" or "await" or "increment"
                => NarrateAssignmentCallOrReturn(context),
            "css-declaration" or "preprocessor" or "doctype" or "text" or "html"
                or "at-rule" or "selector" or "json" or "shebang" or "php" or "sql"
                => NarrateMarkupOrData(context),
            _ => NarrateFallback(context)
        };

        if (options.ReadComments && !string.IsNullOrWhiteSpace(statement.CommentTail))
        {
            var tail = es ? $" Comentario: {statement.CommentTail}." : $" Comment: {statement.CommentTail}.";
            natural += tail;
            explanation += tail;
        }

        return new CodeStatement(statement.Line, statement.Original, natural, explanation,
            statement.Kind, statement.WasFallback, statement.Depth, statement.CommentTail);
    }

    // ------------------------------------------------------------------
    // Comentarios
    // ------------------------------------------------------------------

    private static (string Natural, string Explanation) NarrateComment(NarrationContext context)
    {
        var es = context.Spanish;
        // Sin punto final propio: la plantilla lo añade y un comentario
        // terminado en '.' produciría doble punto hablado.
        var comment = (context.Statement.Value ?? string.Empty).TrimEnd().TrimEnd('.');
        var text = es ? $"Comentario: {comment}." : $"Comment: {comment}.";
        return (text, text);
    }

    // ------------------------------------------------------------------
    // Declaraciones: importación, tipos definidos, namespace, variables,
    // campos, propiedades y alias de tipo
    // ------------------------------------------------------------------

    private static (string Natural, string Explanation) NarrateDeclaration(NarrationContext context)
    {
        var statement = context.Statement;
        var options = context.Options;
        var es = context.Spanish;
        var name = context.Name;
        var type = context.Type;
        var value = context.Value;

        var natural = string.Empty;
        var explanation = string.Empty;

        switch (statement.Kind)
        {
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
                var bases = string.IsNullOrWhiteSpace(statement.BaseList)
                    ? string.Empty
                    : (es
                        ? $", que hereda de {Pronounce(statement.BaseList, options)}"
                        : $", inheriting from {Pronounce(statement.BaseList, options)}");
                natural = es ? $"{kindEs} {name}{bases}." : $"{kindEn} {name}{bases}.";
                explanation = es ? $"Se define la {kindExplanationEs} {name}{bases}."
                    : $"The {statement.Kind} {name}{bases} is defined.";
                break;

            case "namespace":
                natural = es ? $"Espacio de nombres {name}." : $"Namespace {name}.";
                explanation = es ? $"Se declara el espacio de nombres {name}."
                    : $"The namespace {name} is declared.";
                break;

            case "variable":
            case "field":
                var typeText = TypeSuffix(type, es);
                var kindWord = statement.Kind == "field"
                    ? (es ? "Campo" : "Field")
                    : (es ? "Variable" : "Variable");
                if (string.IsNullOrWhiteSpace(value))
                {
                    natural = $"{kindWord} {name}{typeText}.";
                    explanation = es
                        ? $"Se declara {(statement.Kind == "field" ? "el campo" : "la variable")} {name}{typeText}."
                        : $"The {kindWord.ToLowerInvariant()} {name}{typeText} is declared.";
                    break;
                }
                natural = es
                    ? $"{kindWord} {name}{typeText}, con valor {value}."
                    : $"{kindWord} {name}{typeText}, with value {value}.";
                explanation = es
                    ? $"Se declara {(statement.Kind == "field" ? "el campo" : "la variable")} {name}{typeText} con el valor {value}."
                    : $"The {kindWord.ToLowerInvariant()} {name}{typeText} is declared with the value {value}.";
                break;

            case "property":
                var propertyType = TypeSuffix(type, es);
                var optional = statement.IsOptional ? (es ? " opcional" : " optional") : string.Empty;
                var accesses = AccessorText(statement.Accessors, es);
                if (!string.IsNullOrWhiteSpace(value))
                {
                    natural = es
                        ? $"Propiedad {name}{optional}{propertyType}, que devuelve {value}."
                        : $"Property {name}{optional}{propertyType}, returning {value}.";
                    explanation = es
                        ? $"La propiedad {name}{optional}{propertyType} calcula su valor como {value}."
                        : $"The property {name}{optional}{propertyType} computes its value as {value}.";
                }
                else
                {
                    var accessText = accesses.Length > 0
                        ? (es ? $", con {accesses}" : $", with {accesses}")
                        : string.Empty;
                    natural = es
                        ? $"Propiedad {name}{optional}{propertyType}{accessText}."
                        : $"Property {name}{optional}{propertyType}{accessText}.";
                    explanation = es
                        ? $"Se declara la propiedad {name}{optional}{propertyType}{accessText}."
                        : $"The property {name}{optional}{propertyType}{accessText} is declared.";
                }
                break;

            case "type":
                var aliasValue = string.IsNullOrWhiteSpace(value) ? string.Empty : value;
                natural = aliasValue.Length > 0
                    ? (es ? $"Tipo {name}, equivalente a {aliasValue}." : $"Type {name}, equivalent to {aliasValue}.")
                    : (es ? $"Tipo {name}." : $"Type {name}.");
                explanation = es ? $"Se define el tipo {name}." : $"The type {name} is defined.";
                break;
        }

        return (natural, explanation);
    }

    // ------------------------------------------------------------------
    // Definiciones: funciones y las anotaciones que las preceden
    // ------------------------------------------------------------------

    private static (string Natural, string Explanation) NarrateDefinition(NarrationContext context)
    {
        var statement = context.Statement;
        var options = context.Options;
        var es = context.Spanish;
        var name = context.Name;
        var type = context.Type;
        var value = context.Value;

        var natural = string.Empty;
        var explanation = string.Empty;

        switch (statement.Kind)
        {
            case "function":
                var parameters = FormatParameters(statement.Parameters, es, options);
                var returns = !string.IsNullOrWhiteSpace(value)
                    ? (es ? $", que devuelve {value}" : $", returning {value}")
                    : HasReturnType(statement.TypeName)
                        ? (es ? $", que devuelve {type}" : $", returning {type}")
                        : string.Empty;
                natural = es ? $"Función {name}{parameters}{returns}."
                    : $"Function {name}{parameters}{returns}.";
                explanation = es ? $"Se define la función {name}{parameters}{returns}."
                    : $"The function {name}{parameters}{returns} is defined.";
                break;

            case "decorator":
                var decoratorArgs = WithArguments(value, es);
                natural = es ? $"Decorador {name}{decoratorArgs}." : $"Decorator {name}{decoratorArgs}.";
                explanation = es ? $"Se aplica el decorador {name}{decoratorArgs} a la definición siguiente."
                    : $"The decorator {name}{decoratorArgs} is applied to the next definition.";
                break;

            case "attribute":
                var attributeArgs = WithArguments(value, es);
                natural = es ? $"Atributo {name}{attributeArgs}." : $"Attribute {name}{attributeArgs}.";
                explanation = es ? $"Se aplica el atributo {name}{attributeArgs}."
                    : $"The attribute {name}{attributeArgs} is applied.";
                break;
        }

        return (natural, explanation);
    }

    // ------------------------------------------------------------------
    // Control de flujo: condiciones, bucles, selección, excepciones y saltos
    // ------------------------------------------------------------------

    private static (string Natural, string Explanation) NarrateControlFlow(NarrationContext context)
    {
        var statement = context.Statement;
        var options = context.Options;
        var es = context.Spanish;
        var policy = context.Policy;
        var name = context.Name;
        var value = context.Value;

        var natural = string.Empty;
        var explanation = string.Empty;

        switch (statement.Kind)
        {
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
                var isDefault = statement.Tokens.Count > 0 && statement.Tokens[0].IsWord("default");
                natural = isDefault
                    ? (es ? "Caso por defecto." : "Default case.")
                    : (es ? $"Caso {value}." : $"Case {value}.");
                explanation = isDefault
                    ? (es ? "Rama que se ejecuta si ningún caso anterior coincide."
                        : "Branch that runs when no previous case matches.")
                    : (es ? $"Rama correspondiente al valor {value}." : $"Branch for value {value}.");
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

            case "with":
                natural = es ? $"Con {value}." : $"With {value}.";
                explanation = es ? $"Se abre un bloque con el contexto {value}."
                    : $"A block is opened with the context {value}.";
                break;

            case "jump":
                var jump = (statement.Name ?? string.Empty).ToLowerInvariant();
                natural = jump switch
                {
                    "continue" => es ? "Continúa con la siguiente iteración." : "Continues with the next iteration.",
                    "pass" => es ? "Continúa sin hacer nada." : "Continues without doing anything.",
                    _ => es ? "Sale del bloque actual." : "Exits the current block."
                };
                explanation = natural;
                break;

            case "end":
                natural = es ? "Fin del bloque." : "End of block.";
                explanation = es ? "Termina el bloque de control iniciado antes."
                    : "The previously opened control block ends.";
                break;
        }

        return (natural, explanation);
    }

    // ------------------------------------------------------------------
    // Asignaciones, llamadas, esperas, incrementos, creación y retornos
    // ------------------------------------------------------------------

    private static (string Natural, string Explanation) NarrateAssignmentCallOrReturn(NarrationContext context)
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
            case "new":
                if (string.IsNullOrWhiteSpace(name))
                {
                    natural = es ? $"Crea una instancia de {value}." : $"Creates an instance of {value}.";
                    explanation = natural;
                }
                else
                {
                    var newArgs = WithValue(value, es);
                    natural = es ? $"Crea una instancia de {name}{newArgs}." : $"Creates an instance of {name}{newArgs}.";
                    explanation = es ? $"Se construye un objeto {name}."
                        : $"An object of {name} is constructed.";
                }
                break;

            case "throw":
                natural = es ? $"Lanza {value}." : $"Throws {value}.";
                explanation = es ? $"Se produce una excepción con {value}." : $"An exception with {value} is raised.";
                break;

            case "return":
                natural = string.IsNullOrWhiteSpace(value)
                    ? (es ? "Devuelve." : "Returns.")
                    : (es ? $"Devuelve el valor de {value}." : $"Returns the value of {value}.");
                explanation = string.IsNullOrWhiteSpace(value)
                    ? (es ? "La función termina sin devolver un valor." : "The function ends without returning a value.")
                    : (es ? $"La función termina y devuelve {value}."
                        : $"The function ends and returns {value}.");
                break;

            case "assignment":
                var target = Pronounce(statement.Target, options);
                var op = SymbolWord(statement, options);
                natural = $"{target} {op} {value}.";
                explanation = es ? $"Se almacena en {target} el resultado de {value}."
                    : $"The result of {value} is stored in {target}.";
                break;

            case "call":
                var args = WithValue(value, es);
                natural = es ? $"Llama a {name}{args}." : $"Calls {name}{args}.";
                explanation = es ? $"Se invoca {name} para realizar su operación."
                    : $"{name} is invoked to perform its operation.";
                break;

            case "await":
                if (string.IsNullOrWhiteSpace(name))
                {
                    // 'await tarea;' sin llamada: no hay nombre que anunciar.
                    natural = es ? $"Espera el resultado de {value}." : $"Awaits the result of {value}.";
                    explanation = es ? "Se espera el resultado de la operación asíncrona."
                        : "The result of the asynchronous operation is awaited.";
                    break;
                }
                var awaitedArgs = WithValue(value, es);
                natural = es ? $"Espera la llamada a {name}{awaitedArgs}." : $"Awaits the call to {name}{awaitedArgs}.";
                explanation = es ? $"Se inicia {name} y se espera su resultado."
                    : $"{name} is started and its result is awaited.";
                break;

            case "increment":
                var increments = statement.Operator == "++";
                // Con SymbolMode Literal (o excepción del usuario) manda el
                // nombre del símbolo, igual que en el resto de operadores: no
                // vale decir la frase semántica en un modo que pide literalidad.
                var literalIncrement = options.SymbolMode == SymbolMode.Literal ||
                                       options.SymbolExceptions.Contains(statement.Operator ?? string.Empty);
                natural = literalIncrement
                    ? $"{name} {SymbolWord(statement, options)}."
                    : es
                        ? $"{(increments ? "Incrementa" : "Decrementa")} {name} en uno."
                        : $"{(increments ? "Increments" : "Decrements")} {name} by one.";
                explanation = es
                    ? $"Se {(increments ? "suma" : "resta")} uno a {name}."
                    : $"One is {(increments ? "added to" : "subtracted from")} {name}.";
                break;
        }

        return (natural, explanation);
    }

    // ------------------------------------------------------------------
    // Marcado y datos: CSS, HTML, directivas, texto, JSON, SQL y afines
    // ------------------------------------------------------------------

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

    private static (string Natural, string Explanation) NarrateFallback(NarrationContext context)
    {
        var literal = ExpressionNarrator.NarrateTokens(context.Statement.Tokens, context.Options.Culture, context.Policy);
        return context.Spanish
            ? ($"Código: {literal}.", $"Instrucción no interpretada: {literal}.")
            : ($"Code: {literal}.", $"Uninterpreted statement: {literal}.");
    }

    // ------------------------------------------------------------------
    // Ayudantes compartidos
    // ------------------------------------------------------------------

    private static string SymbolWord(ParsedStatement statement, CodeReadingOptions options)
    {
        var op = statement.Operator ?? "=";
        if (options.SymbolExceptions.Contains(op) ||
            options.SymbolMode == SymbolMode.Literal)
        {
            // «signo de más», «igual»…: el nombre del símbolo, no su lectura
            // interpretada. Las excepciones del usuario mandan también aquí.
            return ExpressionNarrator.LiteralOperatorWord(op, options.Culture);
        }
        if (options.SymbolMode == SymbolMode.Verbatim)
            return op;
        return ExpressionNarrator.OperatorWord(op, options.Culture);
    }

    private static string Pronounce(string? value, CodeReadingOptions options)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        return options.IdentifierStyle == IdentifierPronunciation.Natural
            ? ExpressionNarrator.PronounceIdentifier(value, options.Culture)
            : value;
    }

    /// <summary>Sufijo « con …»/« with …» para el valor narrado, vacío si no hay valor.</summary>
    private static string WithValue(string value, bool spanish) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : spanish ? " con " + value : " with " + value;

    /// <summary>Sufijo « con argumentos …»/« with arguments …» de decoradores y atributos.</summary>
    private static string WithArguments(string value, bool spanish) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : spanish ? " con argumentos " + value : " with arguments " + value;

    /// <summary>Sufijo « de tipo …»/« of type …», vacío si el tipo ya venido vacío.</summary>
    private static string TypeSuffix(string type, bool spanish) =>
        string.IsNullOrEmpty(type)
            ? string.Empty
            : spanish ? $" de tipo {type}" : $" of type {type}";

    private static string FormatParameters(IReadOnlyList<string>? parameters, bool spanish,
        CodeReadingOptions? options = null)
    {
        if (parameters is null || parameters.Count == 0) return string.Empty;
        // El estilo de identificador del usuario también rige aquí (antes se
        // pronunciaban siempre separados, incluso con el estilo Verbatim).
        var spoken = parameters.Select(p =>
        {
            // Entrada «nombre=valor» (valor por defecto del parser): se anuncia
            // el nombre pronunciado y después el valor, en el idioma de lectura.
            var equals = p.IndexOf('=');
            if (equals > 0)
            {
                var name = p[..equals];
                var defaultValue = p[(equals + 1)..];
                var spokenName = options?.IdentifierStyle == IdentifierPronunciation.Verbatim
                    ? name
                    : ExpressionNarrator.PronounceIdentifier(name,
                        spanish ? ProcessingCulture.Spanish : ProcessingCulture.English);
                return spanish
                    ? $"{spokenName} con valor por defecto {defaultValue}"
                    : $"{spokenName} defaulting to {defaultValue}";
            }
            return options?.IdentifierStyle == IdentifierPronunciation.Verbatim
                ? p
                : ExpressionNarrator.PronounceIdentifier(p,
                    spanish ? ProcessingCulture.Spanish : ProcessingCulture.English);
        }).ToArray();
        if (spanish)
            return spoken.Length == 1
                ? $" con parámetro {spoken[0]}"
                : $" con parámetros {string.Join(", ", spoken[..^1])} y {spoken[^1]}";
        return spoken.Length == 1
            ? $" with parameter {spoken[0]}"
            : $" with parameters {string.Join(", ", spoken[..^1])} and {spoken[^1]}";
    }

    private static bool HasReturnType(string? type)
    {
        if (string.IsNullOrWhiteSpace(type)) return false;
        var lower = type.ToLowerInvariant().TrimEnd('*').Trim();
        return !CodeVocabulary.VoidTypeWords.Contains(lower);
    }

    private static string AccessorText(string? accessors, bool spanish)
    {
        if (string.IsNullOrWhiteSpace(accessors)) return string.Empty;
        var set = accessors.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(a => a.Trim().ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        if (!spanish)
        {
            var partsEn = new List<string>();
            if (set.Contains("get")) partsEn.Add("read");
            if (set.Contains("set")) partsEn.Add("write");
            if (set.Contains("init")) partsEn.Add("initialization");
            if (set.Contains("add")) partsEn.Add("add");
            if (set.Contains("remove")) partsEn.Add("remove");
            return string.Join(" and ", partsEn);
        }

        if (set.Contains("get") && (set.Contains("set") || set.Contains("init")))
            return "lectura y escritura";
        if (set.Contains("get")) return "lectura";
        if (set.Contains("set") || set.Contains("init")) return "escritura";
        if (set.Contains("add") || set.Contains("remove")) return "suscripción";
        return string.Empty;
    }

    // Tope de anidamiento de genéricos/arrays: sin él, un tipo patológico
    // «A<A<A<…» desbordaba la pila (incapturable), a diferencia de las
    // interpolaciones, que ya están capadas. Al alcanzarlo se degrada a
    // «tipo»/«type» conservando el resto de la narración.
    private const int MaxTypeNestingDepth = 32;

    private static string TypeName(string? type, bool spanish, bool naturalStyle = true, int depth = 0)
    {
        if (string.IsNullOrWhiteSpace(type)) return string.Empty;
        if (depth >= MaxTypeNestingDepth) return spanish ? "tipo" : "type";
        var trimmed = type.Trim();
        // El puntero («int*») se anuncia («entero puntero»): no se recorta en
        // silencio como si fuera el tipo base.
        var pointerSuffix = trimmed.EndsWith('*') ? (spanish ? " puntero" : " pointer") : string.Empty;
        if (pointerSuffix.Length > 0)
            trimmed = trimmed.TrimEnd('*').Trim();
        var culture = spanish ? ProcessingCulture.Spanish : ProcessingCulture.English;
        string Spoken(string raw) => naturalStyle
            ? ExpressionNarrator.PronounceIdentifier(raw, culture)
            : raw;

        var generic = trimmed.IndexOf('<');
        if (generic > 0 && trimmed.EndsWith('>'))
        {
            var outer = trimmed[..generic];
            var inner = trimmed[(generic + 1)..^1];
            var innerName = TypeName(inner, spanish, naturalStyle, depth + 1);
            return (spanish ? $"{Spoken(outer)} de {innerName}" : $"{Spoken(outer)} of {innerName}") + pointerSuffix;
        }
        if (trimmed.EndsWith("[]", StringComparison.Ordinal))
            return (spanish ? $"arreglo de {TypeName(trimmed[..^2], true, naturalStyle, depth + 1)}"
                : $"array of {TypeName(trimmed[..^2], false, naturalStyle, depth + 1)}") + pointerSuffix;

        var lower = trimmed.ToLowerInvariant().TrimEnd('*');
        // Formas nominales (no adjetivos): se usan tras «de tipo» y tras
        // «devuelve», donde «entera» sonaba a adjetivo suelto («devuelve
        // entera») y «entero» nombra el tipo («devuelve un entero» se lee
        // bien en los dos contextos con la fórmula actual). La tabla de
        // formas nominales es única: CodeVocabulary.SpanishTypeWords.
        if (!spanish) return Spoken(trimmed.Replace("::", " ")) + pointerSuffix;
        var result = CodeVocabulary.SpanishTypeWords.TryGetValue(lower, out var spokenType)
            ? spokenType
            : Spoken(trimmed.Replace("::", " "));
        return result + pointerSuffix;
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
