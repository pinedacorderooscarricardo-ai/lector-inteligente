using System.Collections.Frozen;
using Lector.Shared.Enums;

namespace Lector.Core.Configuration;

/// <summary>
/// Opciones que rigen todo el procesamiento de texto. Son inmutables: una variante
/// se crea con <c>with</c>, de modo que ninguna capa puede alterar las opciones de
/// otra por referencia.
/// </summary>
public sealed record TextProcessingOptions
{
    public SymbolMode SymbolMode { get; init; } = SymbolMode.Interpret;
    public EmojiMode EmojiMode { get; init; } = EmojiMode.Interpret;
    public NumberMode NumberMode { get; init; } = NumberMode.Contextual;
    public ProcessingCulture Culture { get; init; } = ProcessingCulture.Spanish;

    private readonly IReadOnlySet<string> _symbolExceptions = FrozenSet<string>.Empty;

    /// <summary>Símbolos que nunca se eliminan ni transforman. Se guarda como conjunto inmutable.</summary>
    public IReadOnlySet<string> SymbolExceptions
    {
        get => _symbolExceptions;
        init => _symbolExceptions = value.ToFrozenSet(StringComparer.Ordinal);
    }

    /// <summary>Pronunciaciones personalizadas: clave = texto original, valor = texto hablado.</summary>
    public IReadOnlyDictionary<string, string> CustomPronunciations { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Si se conservan los saltos de línea como pausa de párrafo.</summary>
    public bool PreserveParagraphPauses { get; init; } = true;

    public static TextProcessingOptions Default => new();
}

/// <summary>Opciones del procesador de símbolos.</summary>
public sealed record SymbolProcessingOptions
{
    public SymbolMode Mode { get; init; } = SymbolMode.Interpret;
    public IReadOnlySet<string> Exceptions { get; init; } = new HashSet<string>(StringComparer.Ordinal);
    public ProcessingCulture Culture { get; init; } = ProcessingCulture.Spanish;
}

/// <summary>Opciones del procesador de números.</summary>
public sealed record NumberProcessingOptions
{
    public NumberMode Mode { get; init; } = NumberMode.Contextual;
    public ProcessingCulture Culture { get; init; } = ProcessingCulture.Spanish;
}

/// <summary>Opciones del procesador de emojis.</summary>
public sealed record EmojiProcessingOptions
{
    public EmojiMode Mode { get; init; } = EmojiMode.Interpret;

    /// <summary>
    /// Idioma de las descripciones habladas. El valor por defecto es español para
    /// no cambiar el comportamiento de los llamadores existentes.
    /// </summary>
    public ProcessingCulture Culture { get; init; } = ProcessingCulture.Spanish;

    /// <summary>Evita repetir la descripción de un emoji que aparece varias veces seguidas.</summary>
    public bool SuppressRepeatedDescriptions { get; init; } = true;

    /// <summary>Número máximo de emojis consecutivos que se narran.</summary>
    public int MaxConsecutiveEmojis { get; init; } = 3;
}

/// <summary>Opciones de lectura de código fuente.</summary>
public sealed record CodeReadingOptions
{
    public CodeReadingMode Mode { get; init; } = CodeReadingMode.Natural;
    public ProcessingCulture Culture { get; init; } = ProcessingCulture.Spanish;

    /// <summary>Lenguaje forzado; si es null se detecta automáticamente.</summary>
    public string? Language { get; init; }

    /// <summary>Nombre de archivo opcional: la extensión se usa como evidencia de detección.</summary>
    public string? FileName { get; init; }

    /// <summary>Si se leen los comentarios como texto normal.</summary>
    public bool ReadComments { get; init; } = true;

    /// <summary>Si se narran las cadenas de texto literalmente.</summary>
    public bool ReadStrings { get; init; } = true;

    /// <summary>Preferencia del usuario para pronunciar identificadores compuestos.</summary>
    public IdentifierPronunciation IdentifierStyle { get; init; } = IdentifierPronunciation.Natural;

    /// <summary>Modo de símbolos configurado por el usuario, aplicado también al código.</summary>
    public SymbolMode SymbolMode { get; init; } = Lector.Shared.Enums.SymbolMode.Interpret;

    private readonly IReadOnlySet<string> _symbolExceptions = FrozenSet<string>.Empty;

    /// <summary>Símbolos que el usuario quiere pronunciar literalmente.</summary>
    public IReadOnlySet<string> SymbolExceptions
    {
        get => _symbolExceptions;
        init => _symbolExceptions = value.ToFrozenSet(StringComparer.Ordinal);
    }
}
