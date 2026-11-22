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

/// <summary>Estrategia para pronunciar identificadores del código fuente.</summary>
public enum IdentifierPronunciation
{
    /// <summary>Separa palabras en nombres compuestos: 'nombreUsuario' -> 'nombre usuario'.</summary>
    Natural,

    /// <summary>Conserva el identificador original sin dividirlo.</summary>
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

/// <summary>
/// Estado del motor de reproducción. Los valores originales conservan su numeración para no
/// romper consumidores ya compilados; los estados nuevos se añaden al final.
/// </summary>
public enum PlaybackState
{
    Idle = 0,
    Preparing = 1,
    Playing = 2,
    Paused = 3,
    Stopped = 4,
    Failed = 5,

    /// <summary>Se ha aceptado una lectura y se están creando sus recursos.</summary>
    Initializing = 6,

    /// <summary>La cola se está llenando; todavía no hay audio en salida.</summary>
    Buffering = 7,

    /// <summary>Detención en curso: se están cancelando síntesis y salida.</summary>
    Stopping = 8,

    /// <summary>Todos los fragmentos se reprodujeron y no queda audio pendiente.</summary>
    Completed = 9,

    /// <summary>Error terminal del motor (equivalente semántico de <see cref="Failed"/>).</summary>
    Error = 10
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

/// <summary>
/// Estado comprobable de una voz. <see cref="Unknown"/> significa que la plataforma no
/// informa del dato o que la verificación no llegó a completarse; nunca se usa para
/// afirmar que una voz funciona sin conexión.
/// </summary>
public enum VoiceAvailabilityState
{
    /// <summary>No se pudo determinar (plataforma sin información o verificación incompleta).</summary>
    Unknown,

    /// <summary>La voz está instalada, pero no se ha verificado mediante síntesis real.</summary>
    Installed,

    /// <summary>La voz generó audio real en una prueba local con tiempo límite.</summary>
    VerifiedOffline,

    /// <summary>La voz requiere conexión y queda excluida del modo offline.</summary>
    RequiresInternet,

    /// <summary>La prueba de síntesis falló o el audio generado no era válido.</summary>
    VerificationFailed,

    /// <summary>La voz dejó de estar disponible o el motor que la exponía no está registrado.</summary>
    Unavailable
}
