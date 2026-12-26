using Lector.Core.Abstractions;
using Lector.Core.Configuration;
using Lector.Core.SymbolProcessing;
using Lector.Shared.Enums;

namespace Lector.Core.CodeAnalysis;

internal static partial class StatementNarrator
{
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
}
