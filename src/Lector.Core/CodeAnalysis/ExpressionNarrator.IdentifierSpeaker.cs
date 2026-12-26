using System.Text;
using Lector.Core.Configuration;
using Lector.Core.SymbolProcessing;
using Lector.Core.TextProcessing;
using Lector.Shared.Enums;

namespace Lector.Core.CodeAnalysis;

public static partial class ExpressionNarrator
{
    /// <summary>Separación camelCase/guiones/números para que el TTS no lea un bloque pegado.</summary>
    private static class IdentifierSpeaker
    {
        internal static string Pronounce(string identifier)
        {
            if (string.IsNullOrWhiteSpace(identifier)) return identifier;
            if (identifier.Length > 64) return identifier;

            var result = new StringBuilder(identifier.Length + 8);
            foreach (var rawPart in SplitOnSeparators(identifier))
            {
                if (result.Length > 0) result.Append(' ');
                result.Append(SplitCamelCase(rawPart));
            }
            return TextNormalization.CollapseWhitespace(result.ToString());
        }

        private static IEnumerable<string> SplitOnSeparators(string value)
        {
            var start = -1;
            for (var i = 0; i <= value.Length; i++)
            {
                var valid = i < value.Length && (char.IsLetterOrDigit(value[i]));
                if (valid && start < 0) start = i;
                if (!valid && start >= 0)
                {
                    yield return value[start..i];
                    start = -1;
                }
            }
        }

        private static string SplitCamelCase(string part)
        {
            if (part.Length <= 2) return part;
            var sb = new StringBuilder(part.Length + 8);
            sb.Append(part[0]);

            for (var i = 1; i < part.Length; i++)
            {
                var current = part[i];
                var previous = part[i - 1];
                var next = i + 1 < part.Length ? part[i + 1] : '\0';

                var digitChange = char.IsDigit(previous) != char.IsDigit(current);
                var lowerToUpper = char.IsLower(previous) && char.IsUpper(current);
                // HTTPResponse -> HTTP Response: se corta antes de la última mayúscula
                // de un acrónimo cuando detrás viene una palabra con inicial mayúscula.
                var acronymBoundary = char.IsUpper(previous) && char.IsUpper(current) && char.IsLower(next);

                if (digitChange || lowerToUpper || acronymBoundary)
                    sb.Append(' ');
                // 'nombreUsuario' se pronuncia 'nombre usuario'; 'HTTPResponse' conserva
                // la mayúscula porque el límite pertenece a un acrónimo. Si tras la
                // mayúscula de inicio viene otra mayúscula, es un acrónimo completo
                // ('myHTTPResponse' -> 'my HTTP Response', no 'my hTTP Response').
                var acronymRun = char.IsUpper(current) && i + 1 < part.Length && char.IsUpper(part[i + 1]);
                sb.Append(lowerToUpper && !acronymRun ? char.ToLowerInvariant(current) : current);
            }
            return sb.ToString();
        }
    }
}
