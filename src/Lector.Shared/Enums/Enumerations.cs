namespace Lector.Shared.Enums;

/// <summary>Comportamiento configurable de los símbolos.</summary>
public enum SymbolMode
{
    /// <summary>Eliminar símbolos no informativos.</summary>
    Omit,

    /// <summary>Transformar símbolos en expresiones comprensibles según contexto.</summary>
    Interpret,

    /// <summary>Pronunciar la representación exacta del símbolo.</summary>
    Literal,

    /// <summary>Conservar el símbolo tal cual, sin interpretación ni pronunciación especial.</summary>
    Verbatim
}

/// <summary>Comportamiento configurable de los emojis.</summary>
public enum EmojiMode
{
    Omit,
    Interpret
}

/// <summary>Estrategia de pronunciación de números.</summary>
public enum NumberMode
{
    /// <summary>Interpretar según contexto (fechas, horas, porcentajes, etc.).</summary>
    Contextual,

    /// <summary>Leer los dígitos de uno en uno (útil para identificadores y versiones).</summary>
    Digits,

    /// <summary>Conservar la representación textual sin transformar.</summary>
    Verbatim
}

/// <summary>Modo de narración del código fuente.</summary>
public enum CodeReadingMode
{
    /// <summary>Frases habladas comprensibles.</summary>
    Natural,

    /// <summary>Explicación del propósito de cada instrucción.</summary>
    Explanation,

    /// <summary>Lectura técnica de reserva cuando no se puede interpretar una estructura.</summary>
    TechnicalFallback
}

/// <summary>Estado del motor de reproducción.</summary>
public enum PlaybackState
{
    Idle,
    Preparing,
    Playing,
    Paused,
    Stopped,
    Failed
}

/// <summary>Género de una voz de síntesis.</summary>
public enum VoiceGender
{
    Neutral,
    Male,
    Female
}

/// <summary>Idioma de procesamiento narrativo.</summary>
public enum ProcessingCulture
{
    Spanish,
    English
}
