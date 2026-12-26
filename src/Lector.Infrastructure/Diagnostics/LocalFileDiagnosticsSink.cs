using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Lector.Core.Abstractions;

namespace Lector.Infrastructure.Diagnostics;

/// <summary>
/// Destino local opcional de diagnósticos dentro de la carpeta privada de la
/// aplicación. Escribe líneas JSON acotadas y rota los archivos (por defecto
/// cinco archivos de como máximo 1 MiB). Nunca debe incluir texto de documentos,
/// claves ni rutas completas: sanea rutas, tokens y caracteres de control, y
/// solo guarda el tipo y el mensaje saneado de la excepción.
/// </summary>
public sealed class LocalFileDiagnosticsSink : IDiagnosticsSink
{
    public const int DefaultMaxFileBytes = 1024 * 1024;
    public const int DefaultMaxFiles = 5;
    private const string FilePrefix = "lector-diagnostics";
    private const int MaxMessageChars = 500;
    private const int MaxModuleChars = 80;
    private const string RedactedPath = "[ruta]";
    private const string RedactedToken = "[dato]";

    private static readonly Regex WindowsPath = new(
        @"(?<![\w])[A-Za-z]:[\\/][^\s""'<>|]*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex UncPath = new(
        @"\\\\[^\s""'<>|]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex UnixPath = new(
        @"(?<=[\s""'(])/(?:[^\s/""']+/)+[^\s/""',.;:)]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex LongHex = new(
        @"\b[0-9A-Fa-f]{32,}\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex LongBase64 = new(
        @"(?<![A-Za-z0-9+/])[A-Za-z0-9+/]{32,}={0,2}(?![A-Za-z0-9+/=])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex ConnectionSecret = new(
        @"(?i)\b(password|pwd|data source|datasource|apikey|api_key|token|secret|clave)\s*[:=]\s*[^;\s""']+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly string _directory;
    private readonly bool _enabled;
    private readonly int _maxFileBytes;
    private readonly int _maxFiles;
    private readonly object _sync = new();

    public LocalFileDiagnosticsSink(string directory, bool enabled,
        int maxFileBytes = DefaultMaxFileBytes, int maxFiles = DefaultMaxFiles)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (maxFileBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxFileBytes));
        if (maxFiles <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxFiles));
        _directory = directory;
        _enabled = enabled;
        _maxFileBytes = maxFileBytes;
        _maxFiles = maxFiles;
    }

    public bool Enabled => _enabled;

    /// <summary>
    /// Redacta rutas locales, secretos de conexión, tokens largos y caracteres de
    /// control de un texto breve. Reutilizable por otros destinos de diagnóstico
    /// que no deben exponer datos del equipo.
    /// </summary>
    public static string Redact(string? value, int maxChars = MaxMessageChars) =>
        Sanitize(value, maxChars);

    /// <summary>
    /// Redacta cada línea conservando los saltos: útil para pilas de excepción en
    /// un modo detallado explícito sin exponer rutas ni secretos.
    /// </summary>
    public static string RedactLines(string? value, int maxCharsPerLine = 400)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;
        var lines = value.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        return string.Join(Environment.NewLine, lines.Select(line => Sanitize(line, maxCharsPerLine)));
    }

    public void Log(DiagnosticLevel level, string category, string message, Exception? exception = null)
    {
        if (!_enabled)
            return;

        try
        {
            var entry = new LogEntry(
                DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                level.ToString(),
                Sanitize(category, MaxModuleChars),
                Sanitize(message, MaxMessageChars),
                OperatingSystem.IsWindows() ? "windows" :
                    OperatingSystem.IsAndroid() ? "android" :
                    OperatingSystem.IsLinux() ? "linux" : "unknown",
                typeof(LocalFileDiagnosticsSink).Assembly.GetName().Version?.ToString() ?? string.Empty,
                exception is null
                    ? null
                    : new ExceptionEntry(exception.GetType().FullName ?? exception.GetType().Name,
                        Sanitize(exception.Message, MaxMessageChars)));
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(entry, JsonOptions) +
                Environment.NewLine);
            if (bytes.Length > _maxFileBytes)
                bytes = bytes[.._maxFileBytes];

            lock (_sync)
            {
                Directory.CreateDirectory(_directory);
                var currentPath = CurrentPath();
                var current = new FileInfo(currentPath);
                if (current.Exists && current.Length + bytes.Length > _maxFileBytes)
                    Rotate();
                using var stream = new FileStream(currentPath, FileMode.Append,
                    FileAccess.Write, FileShare.Read);
                stream.Write(bytes);
            }
        }
        catch (Exception)
        {
            // El puerto de diagnóstico no puede tumbar la operación en curso.
        }
    }

    private string CurrentPath() => Path.Combine(_directory, FilePrefix + ".log");

    private void Rotate()
    {
        var currentPath = CurrentPath();
        if (_maxFiles <= 1)
        {
            if (File.Exists(currentPath))
                File.Delete(currentPath);
            return;
        }

        var oldest = RotatedPath(_maxFiles - 1);
        if (File.Exists(oldest))
            File.Delete(oldest);
        for (var i = _maxFiles - 2; i >= 1; i--)
        {
            var source = RotatedPath(i);
            if (File.Exists(source))
                File.Move(source, RotatedPath(i + 1), overwrite: true);
        }
        if (File.Exists(currentPath))
            File.Move(currentPath, RotatedPath(1), overwrite: true);
    }

    private string RotatedPath(int index) =>
        Path.Combine(_directory, $"{FilePrefix}.{index}.log");

    private static string Sanitize(string? value, int maxChars)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var text = value.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ')
            .Replace('\t', ' ');
        var builder = new StringBuilder(text.Length);
        foreach (var ch in text)
            builder.Append(char.IsControl(ch) ? ' ' : ch);
        text = builder.ToString();

        text = WindowsPath.Replace(text, RedactedPath);
        text = UncPath.Replace(text, RedactedPath);
        text = UnixPath.Replace(text, RedactedPath);
        text = ConnectionSecret.Replace(text, "$1=" + RedactedToken);
        text = LongHex.Replace(text, RedactedToken);
        text = LongBase64.Replace(text, RedactedToken);
        if (text.Length > maxChars)
            text = text[..maxChars] + "…";
        return text;
    }

    private sealed record LogEntry(
        string ts,
        string level,
        string module,
        string message,
        string platform,
        string version,
        ExceptionEntry? exception);

    private sealed record ExceptionEntry(string type, string message);
}
