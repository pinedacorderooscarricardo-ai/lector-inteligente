using Lector.Core.Abstractions;
using Lector.Core.Configuration;
using Lector.Core.SymbolProcessing;
using Lector.Shared.Enums;

namespace Lector.Core.CodeAnalysis;

internal static partial class StatementNarrator
{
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
}
