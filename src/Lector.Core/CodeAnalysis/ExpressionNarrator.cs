using System.Text;
using System.Text.RegularExpressions;
using Lector.Shared.Enums;

namespace Lector.Core.CodeAnalysis;

/// <summary>Convierte operadores y estructuras en palabras habladas. Nunca ejecuta código.</summary>
public static partial class ExpressionNarrator
{
    private static readonly (string Pattern, string Es, string En)[] Operators =
    {
        // Los operadores compuestos van primero para que el matching por prefijo
        // no los descomponga en operadores de un solo carácter.
        ("!==", " estrictamente distinto de ", " strictly not equal to "),
        ("===", " estrictamente igual a ", " strictly equal to "),
        ("**", " elevado a la potencia de ", " to the power of "),
        ("??", " valor por defecto ", " null coalescing "),
        ("?.", " acceso seguro a ", " safe access to "),
        ("=>", " devuelve ", " returns "),
        ("&&=", " y acumulado en ", " and assigned "),
        ("||=", " o acumulado en ", " or assigned "),
        ("==", " igual a ", " equals "), ("!=", " distinto de ", " not equal to "),
        (">=", " mayor o igual que ", " greater than or equal to "),
        ("<=", " menor o igual que ", " less than or equal to "),
        ("&&", " y ", " and "), ("||", " o ", " or "),
        ("++", " incrementado en uno ", " incremented by one "),
        ("--", " decrementado en uno ", " decremented by one "),
        ("+=", " incrementado en ", " increased by "), ("-=", " decrementado en ", " decreased by "),
        ("+", " más ", " plus "), ("-", " menos ", " minus "),
        ("*", " multiplicado por ", " times "), ("/", " dividido entre ", " divided by "),
        ("%", " módulo ", " modulo "), (">", " mayor que ", " greater than "),
        ("<", " menor que ", " less than "), ("=", " igual a ", " equals "),
    };

    private static readonly Dictionary<string, (string Es, string En)> Keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["and"] = (" y ", " and "), ["or"] = (" o ", " or "), ["not"] = (" no ", " not "),
        ["true"] = ("verdadero", "true"), ["false"] = ("falso", "false"),
        ["null"] = ("nulo", "null"), ["None"] = ("nulo", "none"),
        ["return"] = ("Devuelve", "Return"), ["await"] = ("espera", "await"),
    };

    /// <summary>Narra una expresión sustituyendo operadores por palabras.</summary>
    public static string Narrate(string expression, ProcessingCulture culture)
    {
        if (string.IsNullOrWhiteSpace(expression)) return string.Empty;

        var strings = new List<string>();
        var masked = StringLiteralPattern().Replace(expression, m =>
        {
            strings.Add(m.Value);
            return $"\u0001{strings.Count - 1}\u0002";
        });

        masked = Regex.Replace(masked, @"\b(?:and|or|not|true|false|null|None)\b", m =>
            Keywords.TryGetValue(m.Value, out var pair)
                ? (culture == ProcessingCulture.Spanish ? pair.Es : pair.En)
                : m.Value, RegexOptions.IgnoreCase);

        var sb = new StringBuilder(masked.Length * 2);
        var i = 0;
        while (i < masked.Length)
        {
            var matched = false;
            foreach (var (op, es, en) in Operators)
            {
                if (i + op.Length > masked.Length ||
                    !string.Equals(masked.Substring(i, op.Length), op, StringComparison.Ordinal))
                    continue;

                sb.Append(culture == ProcessingCulture.Spanish ? es : en);
                i += op.Length;
                matched = true;
                break;
            }
            if (!matched)
                sb.Append(masked[i++]);
        }

        var result = sb.ToString();
        for (var j = 0; j < strings.Count; j++)
            result = result.Replace($"\u0001{j}\u0002", strings[j].Trim('"', '\''));

        return Clean(result);
    }

    public static string OperatorWord(string op, ProcessingCulture culture)
    {
        foreach (var (pattern, es, en) in Operators)
        {
            if (pattern == op)
                return culture == ProcessingCulture.Spanish ? es.Trim() : en.Trim();
        }
        return op;
    }

    private static string Clean(string text) =>
        Regex.Replace(text, @"\s{2,}", " ").Trim();

    [GeneratedRegex(@"(""[^""]*""|'[^']*'|`[^`]*`)", RegexOptions.Compiled)]
    private static partial Regex StringLiteralPattern();
}
