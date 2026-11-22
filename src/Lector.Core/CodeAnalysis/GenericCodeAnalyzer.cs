using System.Text.RegularExpressions;
using Lector.Core.Abstractions;
using Lector.Core.Configuration;
using Lector.Shared.Enums;

namespace Lector.Core.CodeAnalysis;

/// <summary>
/// Analizador léxico/estructural independiente del lenguaje. No ejecuta el código,
/// no depende de analizadores nativos (Tree-sitter) y degrada con elegancia ante
/// código incompleto o errores sintácticos.
/// </summary>
public sealed partial class GenericCodeAnalyzer : ICodeAnalyzer
{
    public string LanguageId => "generic";

    public bool CanAnalyze(string source) => true;

    public IReadOnlyList<CodeStatement> Analyze(string source, CodeReadingOptions options)
    {
        var culture = options.Culture;
        var result = new List<CodeStatement>();
        var inBlockComment = false;
        var logical = JoinContinuations(source);
        var baseIndent = logical.Count == 0 ? 0 : logical.Min(l => LeadingSpaces(l.Text));

        foreach (var (raw, lineNumber) in logical)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var depth = Math.Max(0, (LeadingSpaces(raw) - baseIndent) / 4);

            if (inBlockComment)
            {
                var end = line.IndexOf("*/", StringComparison.Ordinal);
                var content = end >= 0 ? line[..end] : line;
                AddComment(result, lineNumber, content, options, culture, depth);
                inBlockComment = end < 0;
                continue;
            }

            if (line.StartsWith("/*", StringComparison.Ordinal) || line.StartsWith("<!--", StringComparison.Ordinal))
            {
                var close = line.Contains("*/") ? "*/" : "-->";
                var start = line.IndexOf(close, StringComparison.Ordinal);
                if (start < 0)
                {
                    AddComment(result, lineNumber, line[2..].Trim(), options, culture, depth);
                    inBlockComment = true;
                }
                else
                {
                    AddComment(result, lineNumber, line[2..start].Trim(), options, culture, depth);
                }
                continue;
            }

            if (IsSimpleComment(line))
            {
                AddComment(result, lineNumber, StripCommentMarker(line), options, culture, depth);
                continue;
            }

            if (IsStructuralOnly(line))
                continue;

            var statement = AnalyzeLine(line, lineNumber, culture, options.Language ?? "text");
            if (statement is not null)
                result.Add(statement with { Depth = depth });
        }

        return result;
    }

    private static int LeadingSpaces(string line)
    {
        var count = 0;
        foreach (var c in line)
        {
            if (c == ' ') count++;
            else if (c == '\t') count += 4;
            else break;
        }
        return count;
    }

    /// <summary>
    /// Une las líneas que forman una sola instrucción (continuación explícita con
    /// '\', paréntesis/corchetes sin cerrar o terminación en operador/coma).
    /// </summary>
    private static List<(string Text, int Line)> JoinContinuations(string source)
    {
        var rawLines = source.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var result = new List<(string, int)>();
        var buffer = new System.Text.StringBuilder();
        var startLine = 0;

        for (var i = 0; i < rawLines.Length; i++)
        {
            var line = rawLines[i];
            var isFirst = buffer.Length == 0;
            if (isFirst)
                startLine = i + 1;
            else
                buffer.Append(' ');
            // Se conserva la indentación de la primera línea para calcular la
            // profundidad del bloque; las continuaciones se unen sin sangría.
            buffer.Append(isFirst ? line : line.Trim());

            var candidate = buffer.ToString();
            if (Continues(candidate))
                continue;

            result.Add((candidate, startLine));
            buffer.Clear();
        }

        if (buffer.Length > 0)
            result.Add((buffer.ToString(), startLine));
        return result;
    }

    private static bool Continues(string text)
    {
        if (text.EndsWith('\\'))
            return true;

        var round = text.Count(c => c == '(') - text.Count(c => c == ')');
        var square = text.Count(c => c == '[') - text.Count(c => c == ']');
        if (round > 0 || square > 0)
            return true;

        var trimmed = text.TrimEnd();
        // ':' NO continúa: en Python marca el inicio de un bloque (if/for/def/clase).
        return new[] { "+", "-", "*", "/", "=", ",", ".", "&&", "||", "?", "=>" }
            .Any(op => trimmed.EndsWith(op, StringComparison.Ordinal));
    }

    private static void AddComment(List<CodeStatement> result, int line, string content,
        CodeReadingOptions options, ProcessingCulture culture, int depth)
    {
        if (!options.ReadComments || string.IsNullOrWhiteSpace(content)) return;
        var text = content.Trim();
        result.Add(new CodeStatement(line, text, text, $"Comentario: {text}.", "comment", Depth: depth));
    }

    private static bool IsSimpleComment(string line) =>
        line.StartsWith("//", StringComparison.Ordinal) ||
        (line.StartsWith("#", StringComparison.Ordinal) &&
         !line.StartsWith("#include", StringComparison.Ordinal) &&
         !line.StartsWith("#!", StringComparison.Ordinal)) ||
        line.StartsWith("--", StringComparison.Ordinal);

    private static string StripCommentMarker(string line)
    {
        foreach (var marker in new[] { "//", "#", "--" })
        {
            if (line.StartsWith(marker, StringComparison.Ordinal))
                return line[marker.Length..].Trim();
        }
        return line;
    }

    private static bool IsStructuralOnly(string line) =>
        line is "{" or "}" or "};" or "})" or ")" or "(" or "else" or "[" or "]" or ",";

    private static CodeStatement? AnalyzeLine(string line, int lineNumber, ProcessingCulture culture, string language)
    {
        var es = culture == ProcessingCulture.Spanish;

        // Directivas de compilación e importaciones.
        if (Regex.IsMatch(line, @"^(?:using|import|from|include|require|#include)\b", RegexOptions.IgnoreCase))
        {
            var module = Regex.Replace(line, @"^(?:using|import|from|include|require|#include)\s+", "", RegexOptions.IgnoreCase)
                .TrimEnd(';', ':', '"', '>', '\'', ' ');
            return new CodeStatement(lineNumber, line,
                es ? $"Importa {module}." : $"Imports {module}.",
                es ? $"Se incorporate el módulo o biblioteca {module}." : $"The module or library {module} is included.",
                "import");
        }

        // Clases, interfaces y estructuras.
        var classMatch = Regex.Match(line, @"\b(?:class|interface|struct|enum)\s+(\w+)", RegexOptions.IgnoreCase);
        if (classMatch.Success)
        {
            var name = classMatch.Groups[1].Value;
            var kind = classMatch.Value.Split(' ')[0].ToLowerInvariant();
            var kindEs = kind switch
            {
                "class" => "Clase",
                "interface" => "Interfaz",
                "struct" => "Estructura",
                "enum" => "Enumeración",
                _ => Cap(kind)
            };
            var kindExplanationEs = kind switch
            {
                "interface" => "interfaz",
                "struct" => "estructura",
                "enum" => "enumeración",
                _ => "clase"
            };
            return new CodeStatement(lineNumber, line,
                es ? $"{kindEs} {name}." : $"{Cap(kind)} {name}.",
                es ? $"Se define la {kindExplanationEs} {name}." : $"The {kind} {name} is defined.",
                "class");
        }

        // Funciones y métodos.
        var funcMatch = Regex.Match(line,
            @"\bdef\s+(\w+)\s*\(([^)]*)\)|\bfunction\s+(\w+)\s*\(([^)]*)\)|(?:^|\s)([\w~]+)\s*\(([^)]*)\)\s*(?:\{|=>)",
            RegexOptions.IgnoreCase);
        if (funcMatch.Success)
        {
            var name = FirstNonEmpty(funcMatch.Groups[1].Value, funcMatch.Groups[3].Value, funcMatch.Groups[5].Value);
            var parameters = FirstNonEmpty(funcMatch.Groups[2].Value, funcMatch.Groups[4].Value, funcMatch.Groups[6].Value);
            var paramsText = FormatParameters(parameters, es);
            return new CodeStatement(lineNumber, line,
                es ? $"Función {name}{paramsText}." : $"Function {name}{paramsText}.",
                es ? $"Se define la función {name}{paramsText}." : $"The function {name}{paramsText} is defined.",
                "function");
        }

        // Condicionales.
        var ifMatch = Regex.Match(line, @"^\s*(?:if|elif|else if)\s*(?:\((.*)\)|(.+?))\s*[:{]?\s*$", RegexOptions.IgnoreCase);
        if (ifMatch.Success)
        {
            var condition = FirstNonEmpty(ifMatch.Groups[1].Value, ifMatch.Groups[2].Value).TrimEnd(':', '{', ';');
            var spoken = ExpressionNarrator.Narrate(condition, culture);
            return new CodeStatement(lineNumber, line,
                es ? $"Si {spoken}, entonces." : $"If {spoken}, then.",
                es ? $"Se evalúa la condición {spoken} y, si es cierta, se ejecuta el bloque." :
                      $"The condition {spoken} is evaluated and the block runs if true.",
                "if");
        }

        if (Regex.IsMatch(line, @"^\s*else\b", RegexOptions.IgnoreCase))
            return new CodeStatement(lineNumber, line,
                es ? "En caso contrario." : "Otherwise.",
                es ? "Se ejecuta este bloque cuando la condición anterior no se cumple." :
                      "This block runs when the previous condition is false.",
                "else");

        // Bucles.
        var forMatch = Regex.Match(line, @"^\s*for\s*\(([^;]*);([^;]*);([^)]*)\)", RegexOptions.IgnoreCase);
        if (forMatch.Success)
        {
            var init = ExpressionNarrator.Narrate(forMatch.Groups[1].Value.Trim(), culture);
            var cond = ExpressionNarrator.Narrate(forMatch.Groups[2].Value.Trim(), culture);
            return new CodeStatement(lineNumber, line,
                es ? $"Bucle para: {init}; mientras {cond}." : $"For loop: {init}; while {cond}.",
                es ? $"Se repite un bloque comenzando con {init} mientras se cumpla {cond}." :
                      $"A block repeats starting with {init} while {cond} holds.",
                "for");
        }

        var forIn = Regex.Match(line, @"^\s*for\s+(\w+)\s+in\s+(.+?)\s*:\s*$", RegexOptions.IgnoreCase);
        if (forIn.Success)
        {
            var variable = forIn.Groups[1].Value;
            var collection = ExpressionNarrator.Narrate(forIn.Groups[2].Value, culture);
            return new CodeStatement(lineNumber, line,
                es ? $"Para cada {variable} en {collection}." : $"For each {variable} in {collection}.",
                es ? $"Se recorre {collection} y en cada iteración {variable} toma el elemento actual." :
                      $"{collection} is traversed and {variable} takes the current element.",
                "for");
        }

        var whileMatch = Regex.Match(line, @"^\s*while\s*(?:\((.*)\)|(.+?))\s*[:{]?\s*$", RegexOptions.IgnoreCase);
        if (whileMatch.Success)
        {
            var condition = ExpressionNarrator.Narrate(FirstNonEmpty(whileMatch.Groups[1].Value, whileMatch.Groups[2].Value), culture);
            return new CodeStatement(lineNumber, line,
                es ? $"Mientras {condition}." : $"While {condition}.",
                es ? $"Se repite el bloque mientras se cumpla {condition}." : $"The block repeats while {condition} holds.",
                "while");
        }

        // Retorno.
        var returnMatch = Regex.Match(line, @"^\s*return\s*(.*?)\s*;?\s*$", RegexOptions.IgnoreCase);
        if (returnMatch.Success)
        {
            var value = ExpressionNarrator.Narrate(returnMatch.Groups[1].Value.Trim(), culture);
            return new CodeStatement(lineNumber, line,
                es ? $"Devuelve {value}." : $"Returns {value}.",
                es ? $"La función termina y devuelve {value}." : $"The function ends and returns {value}.",
                "return");
        }

        // Consultas SQL.
        if (Regex.IsMatch(line, @"^\s*(?:SELECT|INSERT|UPDATE|DELETE|CREATE)\b", RegexOptions.IgnoreCase))
            return AnalyzeSql(line, lineNumber, culture);

        // Etiquetas HTML.
        var htmlMatch = Regex.Match(line, @"^\s*<\s*(/?)\s*([\w\-]+)", RegexOptions.None);
        if (htmlMatch.Success)
        {
            var tag = htmlMatch.Groups[2].Value;
            var closing = htmlMatch.Groups[1].Value == "/";
            return new CodeStatement(lineNumber, line,
                es ? $"{(closing ? "Cierre" : "Apertura")} de etiqueta {tag}." :
                      $"{(closing ? "Closing" : "Opening")} {tag} tag.",
                es ? $"Se {(closing ? "cierra" : "abre")} el elemento {tag}." :
                      $"The {tag} element is {(closing ? "closed" : "opened")}.",
                "html");
        }

        // Propiedades CSS / pares clave-valor JSON.
        var propertyMatch = Regex.Match(line, @"^\s*[""]?([\w\-]+)[""]?\s*:\s*(.+?)[;,]?\s*$");
        if (propertyMatch.Success && !line.Contains('='))
        {
            var key = propertyMatch.Groups[1].Value;
            var value = ExpressionNarrator.Narrate(propertyMatch.Groups[2].Value.TrimEnd(';', ','), culture);
            return new CodeStatement(lineNumber, line,
                es ? $"{key}: {value}." : $"{key}: {value}.",
                es ? $"Se establece {key} con el valor {value}." : $"{key} is set to {value}.",
                "property");
        }

        // Declaraciones de variables: JS/TS (const/let/var), C# (tipo + nombre) y
        // Python con anotación de tipo (x: int = 5).
        var variableMatch = Regex.Match(line,
            @"^\s*(?:(?:const|let|var)\s+|(?:int|string|bool|double|float|long|decimal|char|object|auto)\s+)(?<name>\w+)(?:\s*:\s*[\w<>\[\],\.?\|]+)?\s*=\s*(?<value>.+?)\s*;?\s*$",
            RegexOptions.IgnoreCase);
        if (!variableMatch.Success)
            variableMatch = Regex.Match(line,
                @"^(?<name>\w+)\s*:\s*[\w<>\[\],\.?\|]+\s*=\s*(?<value>.+?)\s*;?\s*$");

        if (variableMatch.Success)
        {
            var name = variableMatch.Groups["name"].Value;
            var value = ExpressionNarrator.Narrate(variableMatch.Groups["value"].Value.TrimEnd(';'), culture);
            return new CodeStatement(lineNumber, line,
                $"Variable {name}: {value}.",
                es ? $"Se declara la variable {name} con el valor {value}." :
                      $"The variable {name} is declared with the value {value}.",
                "variable");
        }

        // Asignación.
        // El lookahead evita confundir '=' con '==', '===' o '=>': esos operadores
        // deben narrarse por ExpressionNarrator, no como una asignación.
        var assignMatch = Regex.Match(line, @"^(?<target>[\w.\[\]""']+)\s*(?<op>=|\+=|-=|\*=|/=|%=)(?![=>])\s*(?<value>.+?)\s*;?\s*$");
        if (assignMatch.Success)
        {
            var target = assignMatch.Groups["target"].Value;
            var op = assignMatch.Groups["op"].Value;
            var value = assignMatch.Groups["value"].Value.TrimEnd(';');
            var spokenValue = ExpressionNarrator.Narrate(value, culture);
            var opWord = ExpressionNarrator.OperatorWord(op, culture);
            return new CodeStatement(lineNumber, line,
                es ? $"{target} {opWord} {spokenValue}." : $"{target} {opWord} {spokenValue}.",
                es ? $"Se almacena en {target} el resultado de {spokenValue}." :
                      $"The result of {spokenValue} is stored in {target}.",
                "assignment");
        }

        // Llamada a función.
        var callMatch = Regex.Match(line, @"^([\w.]+)\s*\((.*)\)\s*;?\s*$");
        if (callMatch.Success)
        {
            var name = callMatch.Groups[1].Value;
            var args = ExpressionNarrator.Narrate(callMatch.Groups[2].Value, culture);
            return new CodeStatement(lineNumber, line,
                es ? $"Llama a {name}{(string.IsNullOrWhiteSpace(args) ? "" : " con " + args)}." :
                      $"Calls {name}{(string.IsNullOrWhiteSpace(args) ? "" : " with " + args)}.",
                es ? $"Se invoca {name} para realizar su operación." : $"{name} is invoked to perform its operation.",
                "call");
        }

        // Reserva técnica: se lee el contenido sin inventar una explicación.
        var literal = ExpressionNarrator.Narrate(line.TrimEnd(';', '{', '}'), culture);
        return new CodeStatement(lineNumber, line,
            es ? $"Código: {literal}." : $"Code: {literal}.",
            es ? $"Instrucción no interpretada: {literal}." : $"Uninterpreted statement: {literal}.",
            "fallback", WasFallback: true);
    }

    private static CodeStatement AnalyzeSql(string line, int lineNumber, ProcessingCulture culture)
    {
        var es = culture == ProcessingCulture.Spanish;
        var clean = Regex.Replace(line, @";\s*$", "");
        var text = ExpressionNarrator.Narrate(clean, culture);
        return new CodeStatement(lineNumber, line,
            es ? $"{text}." : $"{text}.",
            es ? $"Se ejecuta la sentencia: {text}." : $"The statement is executed: {text}.",
            "sql");
    }

    private static string FormatParameters(string parameters, bool spanish)
    {
        if (string.IsNullOrWhiteSpace(parameters)) return string.Empty;
        var names = parameters.Split(',')
            .Select(p => Regex.Replace(p.Trim(), @"^\w+\s+", ""))
            .Where(p => p.Length > 0)
            .ToArray();
        if (names.Length == 0) return string.Empty;
        return spanish
            ? $" con parámetros {string.Join(", ", names[..^1])}{(names.Length > 1 ? " y " : "")}{names[^1]}"
            : $" with parameters {string.Join(", ", names)}";
    }

    private static string FirstNonEmpty(params string[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? string.Empty;

    private static string Cap(string value) =>
        string.IsNullOrEmpty(value) ? value : char.ToUpperInvariant(value[0]) + value[1..];
}
