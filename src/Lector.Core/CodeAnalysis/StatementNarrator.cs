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
internal static partial class StatementNarrator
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
}
