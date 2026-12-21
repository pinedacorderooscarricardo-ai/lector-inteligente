using Lector.Core.Configuration;
using Lector.Shared.Enums;

namespace Lector.Cli;

/// <summary>Estado de un comando de la consola. Se recrea en cada comando.</summary>
public sealed class CliState
{
    /// <summary>Estado nuevo por comando, conservando solo las preferencias persistentes.</summary>
    public static CliState From(CliState source) => new()
    {
        VoiceId = source.VoiceId,
        Rate = source.Rate,
        Volume = source.Volume
    };

    public bool Speak { get; set; } = true;
    public bool ForceCode { get; set; }

    /// <summary>--texto explícito: manda sobre detección y sobre el archivo importado.</summary>
    public bool ForceText { get; set; }
    public CodeReadingMode CodeMode { get; set; } = CodeReadingMode.Natural;
    public ProcessingCulture Culture { get; set; } = ProcessingCulture.Spanish;
    public SymbolMode SymbolMode { get; set; } = SymbolMode.Interpret;
    public NumberMode NumberMode { get; set; } = NumberMode.Contextual;
    public EmojiMode EmojiMode { get; set; } = EmojiMode.Interpret;
    public string? VoiceId { get; set; }
    public string? PendingVoice { get; set; }
    public double Rate { get; set; } = 1.0;
    public double Volume { get; set; } = 1.0;
    public string? SavePath { get; set; }

    /// <summary>Lenguaje de programación forzado (--lenguaje); null = detección automática.</summary>
    public string? Language { get; set; }

    /// <summary>
    /// El comando 'salir' se ejecutó: el bucle interactivo debe terminar aunque
    /// la orden llegara precedida de opciones. No persiste entre comandos
    /// (<see cref="From"/> no lo copia).
    /// </summary>
    public bool ExitRequested { get; set; }
}
