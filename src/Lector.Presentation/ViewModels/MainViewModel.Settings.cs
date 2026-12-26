using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Lector.Core.Abstractions;
using Lector.Core.Reading;
using Lector.Presentation.Coordination;
using Lector.Presentation.Input;
using Lector.Presentation.Platform;
using Lector.Shared.Enums;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.Presentation.ViewModels;

public sealed partial class MainViewModel
{
    // 'Verbatim' es el modo interno que usa el interruptor desactivado; no se ofrece
    // como opción del selector para no duplicar el mismo control con otro nombre.
    public string[] SymbolModes { get; } = Enum.GetNames<Lector.Shared.Enums.SymbolMode>()
        .Where(n => n != nameof(Lector.Shared.Enums.SymbolMode.Verbatim)).ToArray();

    public string[] EmojiModes { get; } = Enum.GetNames<EmojiMode>();

    public string[] NumberModes { get; } = Enum.GetNames<NumberMode>();

    public string[] CodeReadingModes { get; } = { "Natural", "Explicación", "Técnico" };

    public string[] ReadingCultures { get; } = { "Español", "English" };

    /// <summary>
    /// Lenguajes que el usuario puede forzar. Las etiquetas las normaliza el
    /// detector del núcleo ('C#' → csharp, 'C++' → cpp…); «Automático» es la
    /// única que no se envía y deja decidir a la detección por contenido/extensión.
    /// </summary>
    public string[] CodeLanguages { get; } =
    {
        ReaderSettingsCoordinator.AutomaticLanguage, "Python", "C#", "Java", "JavaScript",
        "TypeScript", "C", "C++", "SQL", "CSS", "HTML", "PHP", "JSON", "XML", "Bash",
        "Ruby", "Go", "Rust", "Texto"
    };

    public string Text
    {
        get => _text;
        set
        {
            if (!Set(ref _text, value)) return;
            _playCommand.ChangeCanExecute();
            _togglePlaybackCommand.ChangeCanExecute();
            _clearTextCommand.ChangeCanExecute();
            OnPropertyChanged(nameof(CharacterCountText));
            OnPropertyChanged(nameof(DocumentHeaderTitle));
            OnPropertyChanged(nameof(DocumentHeaderMeta));
            OnPropertyChanged(nameof(DocumentStatsText));
            OnPropertyChanged(nameof(ShowWelcome));
        }
    }

    /// <summary>Activado: el contenido se interpreta como código fuente.</summary>
    public bool CodeModeEnabled
    {
        get => _codeModeEnabled;
        set
        {
            if (!Set(ref _codeModeEnabled, value)) return;
            FireAndForget(() => _readerSettings.SaveAsync("CodeModeEnabled", value, _lifetimeCts.Token));
            Status = value ? "Modo código activado" : "Lectura de texto plano";
        }
    }

    /// <summary>Activado: se aplica el procesamiento de símbolos configurado.</summary>
    public bool SymbolsEnabled
    {
        get => _symbolsEnabled;
        set
        {
            if (!Set(ref _symbolsEnabled, value)) return;
            FireAndForget(() => _readerSettings.SaveAsync("SymbolsEnabled", value, _lifetimeCts.Token));
            Status = value ? "Procesamiento de símbolos activado" : "Símbolos sin interpretar";
        }
    }

    public string SymbolMode
    {
        get => _symbolMode;
        set
        {
            if (!Set(ref _symbolMode, value)) return;
            FireAndForget(() => _readerSettings.SaveAsync("SymbolMode", value, _lifetimeCts.Token));
            Status = $"Símbolos: {value}";
        }
    }

    public string EmojiMode
    {
        get => _emojiMode;
        set
        {
            if (!Set(ref _emojiMode, value)) return;
            FireAndForget(() => _readerSettings.SaveAsync("EmojiMode", value, _lifetimeCts.Token));
        }
    }

    public string NumberMode
    {
        get => _numberMode;
        set
        {
            if (!Set(ref _numberMode, value)) return;
            FireAndForget(() => _readerSettings.SaveAsync("NumberMode", value, _lifetimeCts.Token));
        }
    }

    public string CodeReadingMode
    {
        get => _codeReadingMode;
        set
        {
            if (!Set(ref _codeReadingMode, value)) return;
            FireAndForget(() => _readerSettings.SaveAsync("CodeReadingMode", value, _lifetimeCts.Token));
        }
    }

    /// <summary>Idioma del texto de entrada (no de la voz seleccionada).</summary>
    public string ReadingCulture
    {
        get => _readingCulture;
        set
        {
            if (!Set(ref _readingCulture, value)) return;
            FireAndForget(() => _readerSettings.SaveAsync("ReadingCulture", value, _lifetimeCts.Token));
        }
    }

    /// <summary>
    /// Lenguaje forzado para el código. «Automático» no se propaga: el motor
    /// detecta por contenido y, si el documento se importó, por su extensión.
    /// </summary>
    public string ProgrammingLanguage
    {
        get => _programmingLanguage;
        set
        {
            if (!Set(ref _programmingLanguage, value)) return;
            FireAndForget(() => _readerSettings.SaveAsync("ProgrammingLanguage", value, _lifetimeCts.Token));
        }
    }

    private string? EffectiveProgrammingLanguage =>
        _programmingLanguage == ReaderSettingsCoordinator.AutomaticLanguage
            ? null
            : _programmingLanguage;

    /// <summary>
    /// Solo se ofrecen voces verificadas localmente. Al desactivarlo se muestran todas
    /// con su estado real; nunca se afirma que una voz no verificada funciona offline.
    /// </summary>
    public bool OfflineOnly
    {
        get => _offlineOnly;
        set
        {
            if (!Set(ref _offlineOnly, value)) return;
            OnPropertyChanged(nameof(OfflinePillText));
            FireAndForget(() => _readerSettings.SaveAsync("OfflineVoicesOnly", value, _lifetimeCts.Token));
            _voicePresentation.MarkVoicesDirty();
            FireAndForget(() => LoadVoicesAsync());
        }
    }

    public double ReadingRate
    {
        get => _readingRate;
        set
        {
            var clamped = ReaderSettingsCoordinator.ClampReadingRate(value);
            if (!Set(ref _readingRate, clamped)) return;
            FireAndForget(() => _readerSettings.SaveAsync("ReadingRate", clamped, _lifetimeCts.Token));
        }
    }

    /// <summary>Volumen de síntesis (0–1). Se aplica a la reproducción y a los perfiles.</summary>
    public double ReadingVolume
    {
        get => _readingVolume;
        set
        {
            var clamped = ReaderSettingsCoordinator.ClampReadingVolume(value);
            if (!Set(ref _readingVolume, clamped)) return;
            FireAndForget(() => _readerSettings.SaveAsync("ReadingVolume", clamped, _lifetimeCts.Token));
        }
    }

    /// <summary>Tono de síntesis (0–2). Solo tiene efecto si el motor lo soporta.</summary>
    public double ReadingPitch
    {
        get => _readingPitch;
        set
        {
            var clamped = ReaderSettingsCoordinator.ClampReadingPitch(value);
            if (!Set(ref _readingPitch, clamped)) return;
            FireAndForget(() => _readerSettings.SaveAsync("ReadingPitch", clamped, _lifetimeCts.Token));
        }
    }

    // ---- Perfiles de voz ----

    /// <summary>Aplica las preferencias ya validadas sin pasar por los setters que persisten.</summary>
    private void ApplySettings(ReaderSettings settings)
    {
        _codeModeEnabled = settings.CodeModeEnabled;
        _symbolsEnabled = settings.SymbolsEnabled;
        _readingRate = settings.ReadingRate;
        _readingVolume = settings.ReadingVolume;
        _readingPitch = settings.ReadingPitch;
        _offlineOnly = settings.OfflineOnly;
        _readerZoom = settings.ReaderZoom;
        _symbolMode = settings.SymbolMode;
        _emojiMode = settings.EmojiMode;
        _numberMode = settings.NumberMode;
        _codeReadingMode = settings.CodeReadingMode;
        _readingCulture = settings.ReadingCulture;
        _programmingLanguage = settings.ProgrammingLanguage;
    }

    /// <summary>Banner de bienvenida visible solo mientras no hay texto que leer.</summary>
    public bool ShowWelcome => string.IsNullOrWhiteSpace(Text);

    /// <summary>Etiqueta de la pastilla de modo sin conexión (barra lateral y cabecera).</summary>
    public string OfflinePillText => OfflineOnly ? "Modo Offline" : "Todas las voces";

    /// <summary>Zoom del texto del editor (botones A−/A+), persistido como el resto de preferencias.</summary>
    public double ReaderZoom
    {
        get => _readerZoom;
        set
        {
            var clamped = ReaderSettingsCoordinator.ClampReaderZoom(value);
            if (!Set(ref _readerZoom, clamped)) return;
            OnPropertyChanged(nameof(ReaderFontSize));
            OnPropertyChanged(nameof(ReaderZoomText));
            FireAndForget(() => _readerSettings.SaveAsync("ReaderZoom", clamped, _lifetimeCts.Token));
        }
    }

    /// <summary>Tamaño de fuente efectivo del editor: 16 sp al 100 %.</summary>
    public double ReaderFontSize => 16 * ReaderZoom;

    public string ReaderZoomText => $"{(int)Math.Round(ReaderZoom * 100)}%";
}
