using Lector.Core.Abstractions;
using Lector.Core.Configuration;
using Lector.Core.SymbolProcessing;
using Lector.Shared.Enums;

namespace Lector.Core.CodeAnalysis;

internal static partial class StatementNarrator
{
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
}
