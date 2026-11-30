using Lector.Shared.Enums;

namespace Lector.Core.Configuration;

/// <summary>Opciones que rigen todo el procesamiento de texto.</summary>
public sealed class TextProcessingOptions
{
    public SymbolMode SymbolMode { get; set; } = SymbolMode.Interpret;
    public EmojiMode EmojiMode { get; set; } = EmojiMode.Interpret;
    public NumberMode NumberMode { get; set; } = NumberMode.Contextual;
    public ProcessingCulture Culture { get; set; } = ProcessingCulture.Spanish;

    /// <summary>Símbolos que nunca se eliminan ni transforman.</summary>
    public IReadOnlySet<string> SymbolExceptions { get; set; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Pronunciaciones personalizadas: clave = texto original, valor = texto hablado.</summary>
    public IReadOnlyDictionary<string, string> CustomPronunciations { get; set; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Si se conservan los saltos de línea como pausa de párrafo.</summary>
    public bool PreserveParagraphPauses { get; set; } = true;

    public static TextProcessingOptions Default => new();
}

/// <summary>Opciones del procesador de símbolos.</summary>
public sealed class SymbolProcessingOptions
{
    public SymbolMode Mode { get; set; } = SymbolMode.Interpret;
    public IReadOnlySet<string> Exceptions { get; set; } = new HashSet<string>(StringComparer.Ordinal);
    public ProcessingCulture Culture { get; set; } = ProcessingCulture.Spanish;
}

/// <summary>Opciones del procesador de números.</summary>
public sealed class NumberProcessingOptions
{
    public NumberMode Mode { get; set; } = NumberMode.Contextual;
    public ProcessingCulture Culture { get; set; } = ProcessingCulture.Spanish;
}

/// <summary>Opciones del procesador de emojis.</summary>
public sealed class EmojiProcessingOptions
{
    public EmojiMode Mode { get; set; } = EmojiMode.Interpret;

    /// <summary>
    /// Idioma de las descripciones habladas. El valor por defecto es español para
    /// no cambiar el comportamiento de los llamadores existentes.
    /// </summary>
    public ProcessingCulture Culture { get; set; } = ProcessingCulture.Spanish;

    /// <summary>Evita repetir la descripción de un emoji que aparece varias veces seguidas.</summary>
    public bool SuppressRepeatedDescriptions { get; set; } = true;

    /// <summary>Número máximo de emojis consecutivos que se narran.</summary>
    public int MaxConsecutiveEmojis { get; set; } = 3;
}

/// <summary>Opciones de lectura de código fuente.</summary>
public sealed class CodeReadingOptions
{
    public CodeReadingMode Mode { get; set; } = CodeReadingMode.Natural;
    public ProcessingCulture Culture { get; set; } = ProcessingCulture.Spanish;

    /// <summary>Lenguaje forzado; si es null se detecta automáticamente.</summary>
    public string? Language { get; set; }

    /// <summary>Nombre de archivo opcional: la extensión se usa como evidencia de detección.</summary>
    public string? FileName { get; set; }

    /// <summary>Si se leen los comentarios como texto normal.</summary>
    public bool ReadComments { get; set; } = true;

    /// <summary>Si se narran las cadenas de texto literalmente.</summary>
    public bool ReadStrings { get; set; } = true;

    /// <summary>Preferencia del usuario para pronunciar identificadores compuestos.</summary>
    public IdentifierPronunciation IdentifierStyle { get; set; } = IdentifierPronunciation.Natural;

    /// <summary>Modo de símbolos configurado por el usuario, aplicado también al código.</summary>
    public SymbolMode SymbolMode { get; set; } = Lector.Shared.Enums.SymbolMode.Interpret;

    /// <summary>Símbolos que el usuario quiere pronunciar literalmente.</summary>
    public IReadOnlySet<string> SymbolExceptions { get; set; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Copia independiente para no mutar las opciones del llamador.</summary>
    public CodeReadingOptions Clone() => new()
    {
        Mode = Mode,
        Culture = Culture,
        Language = Language,
        FileName = FileName,
        ReadComments = ReadComments,
        ReadStrings = ReadStrings,
        IdentifierStyle = IdentifierStyle,
        SymbolMode = SymbolMode,
        SymbolExceptions = new HashSet<string>(SymbolExceptions, StringComparer.Ordinal)
    };
}
