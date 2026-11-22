using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Lector.Core.Abstractions;
using Lector.Core.Configuration;
using Lector.Core.Reading;
using Lector.Infrastructure.Documents;
using Lector.Infrastructure.Storage;
using Lector.Infrastructure.Voice;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Storage;

namespace Lector.App.ViewModels;

/// <summary>
/// Expone al usuario todas las opciones que realmente llegan a los procesadores:
/// símbolos, emojis, números, voz local, velocidad e idioma. Ningún control es decorativo.
/// </summary>
public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly ReadingCoordinator _coordinator;
    private readonly ISpeechPlaybackEngine _playback;
    private readonly VoiceManager _voices;
    private readonly LocalStore _store;
    private readonly Dictionary<string, VoiceAvailability> _voiceById = new(StringComparer.Ordinal);

    private string _text = string.Empty;
    private bool _codeModeEnabled;
    private bool _symbolsEnabled = true;
    private string _symbolMode = nameof(SymbolMode.Interpret);
    private string _emojiMode = nameof(EmojiMode.Interpret);
    private string _numberMode = nameof(NumberMode.Contextual);
    private string _codeReadingMode = "Natural";
    private string _readingCulture = "Español";
    private string? _selectedVoice;
    private double _readingRate = 1.0;
    private double _progress;
    private string _status = "Listo";
    private string _currentText = string.Empty;

    public MainViewModel(ReadingCoordinator coordinator, ISpeechPlaybackEngine playback,
        VoiceManager voices, LocalStore store)
    {
        _coordinator = coordinator;
        _playback = playback;
        _voices = voices;
        _store = store;

        // Las preferencias se recuperan al iniciar; los valores por defecto solo se
        // aplican la primera vez (símbolos interpretados, modo código desactivado).
        _codeModeEnabled = _store.GetSetting<bool?>("CodeModeEnabled") ?? false;
        _symbolsEnabled = _store.GetSetting<bool?>("SymbolsEnabled") ?? true;
        _readingRate = _store.GetSetting<double?>("ReadingRate") ?? 1.0;

        _voices.ErrorOccurred += (_, e) => Status = e.Message;

        _playback.StatusChanged += (_, s) =>
        {
            Status = $"{s.State} — fragmento {s.CurrentFragment + 1} de {s.TotalFragments}";
            Progress = s.Fraction;
            CurrentText = s.CurrentText ?? string.Empty;
            (PauseCommand as Command)?.ChangeCanExecute();
            (ResumeCommand as Command)?.ChangeCanExecute();
        };
        _playback.ErrorOccurred += (_, e) => Status = e.Message;

        PlayCommand = new Command(async () => await PlayAsync(), () => !string.IsNullOrWhiteSpace(Text));
        PauseCommand = new Command(async () => await _playback.PauseAsync(), () => _playback.State == PlaybackState.Playing);
        ResumeCommand = new Command(async () => await _playback.ResumeAsync(), () => _playback.State == PlaybackState.Paused);
        StopCommand = new Command(async () => await _playback.StopAsync());
        PasteCommand = new Command(async () => await PasteAsync());
        ImportCommand = new Command(async () => await ImportAsync());
    }

    public ICommand PlayCommand { get; }
    public ICommand PauseCommand { get; }
    public ICommand ResumeCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand PasteCommand { get; }
    public ICommand ImportCommand { get; }

    // 'Verbatim' es el modo interno que usa el interruptor desactivado; no se ofrece
    // como opción del selector para no duplicar el mismo control con otro nombre.
    public string[] SymbolModes { get; } = Enum.GetNames<SymbolMode>()
        .Where(n => n != nameof(SymbolMode.Verbatim)).ToArray();
    public string[] EmojiModes { get; } = Enum.GetNames<EmojiMode>();
    public string[] NumberModes { get; } = Enum.GetNames<NumberMode>();
    public string[] CodeReadingModes { get; } = { "Natural", "Explicación" };
    public string[] ReadingCultures { get; } = { "Español", "English" };

    public ObservableCollection<string> Voices { get; } = new();

    public string Text
    {
        get => _text;
        set { if (Set(ref _text, value)) (PlayCommand as Command)?.ChangeCanExecute(); }
    }

    /// <summary>Activado: el contenido se interpreta como código fuente.</summary>
    public bool CodeModeEnabled
    {
        get => _codeModeEnabled;
        set
        {
            if (!Set(ref _codeModeEnabled, value)) return;
            _store.SetSetting("CodeModeEnabled", value);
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
            _store.SetSetting("SymbolsEnabled", value);
            Status = value ? "Procesamiento de símbolos activado" : "Símbolos sin interpretar";
        }
    }

    public string SymbolMode
    {
        get => _symbolMode;
        set { if (Set(ref _symbolMode, value)) Status = $"Símbolos: {value}"; }
    }

    public string EmojiMode
    {
        get => _emojiMode;
        set => Set(ref _emojiMode, value);
    }

    public string NumberMode
    {
        get => _numberMode;
        set => Set(ref _numberMode, value);
    }

    public string CodeReadingMode
    {
        get => _codeReadingMode;
        set => Set(ref _codeReadingMode, value);
    }

    public string ReadingCulture
    {
        get => _readingCulture;
        set => Set(ref _readingCulture, value);
    }

    public string? SelectedVoice
    {
        get => _selectedVoice;
        set
        {
            if (Set(ref _selectedVoice, value))
                _ = PersistSelectedVoiceAsync(value);
        }
    }

    /// <summary>Aplica y persiste la voz elegida solo si fue verificada como local.</summary>
    private async Task PersistSelectedVoiceAsync(string? label)
    {
        if (label is null || !_voiceById.TryGetValue(label, out var voice) || !voice.IsAvailableOffline)
            return;
        try
        {
            await _voices.SelectDefaultAsync(voice.Voice.Id);
        }
        catch (Exception ex)
        {
            Status = $"No se pudo aplicar la voz seleccionada: {ex.Message}";
        }
    }

    public double ReadingRate
    {
        get => _readingRate;
        set
        {
            var clamped = Math.Clamp(value, 0.1, 5.0);
            if (!Set(ref _readingRate, clamped)) return;
            _store.SetSetting("ReadingRate", clamped);
        }
    }

    public double Progress
    {
        get => _progress;
        set => Set(ref _progress, value);
    }

    public string Status
    {
        get => _status;
        set => Set(ref _status, value);
    }

    public string CurrentText
    {
        get => _currentText;
        set => Set(ref _currentText, value);
    }

    /// <summary>Carga únicamente voces verificadas como locales. Llamar al aparecer la página.</summary>
    public async Task LoadVoicesAsync()
    {
        try
        {
            var available = await _voices.GetVoicesAsync();
            _voiceById.Clear();
            Voices.Clear();
            foreach (var voice in available.Where(v => v.IsAvailableOffline))
            {
                var label = voice.Voice.DisplayName;
                _voiceById[label] = voice;
                Voices.Add(label);
            }

            SelectedVoice = _voices.DefaultVoiceId is not null
                ? Voices.FirstOrDefault(v => _voiceById[v].Voice.Id == _voices.DefaultVoiceId)
                : Voices.FirstOrDefault();

            if (Voices.Count == 0)
                Status = "No hay voces locales verificadas en este dispositivo.";
        }
        catch (Exception ex)
        {
            Status = $"No se pudieron enumerar las voces: {ex.Message}";
        }
    }

    private async Task PlayAsync()
    {
        // El interruptor decide la modalidad; el selector "Natural/Explicación" solo
        // elige cómo se narra el código cuando el modo código está activado.
        var kind = CodeModeEnabled ? ReadingInputKind.Code : ReadingInputKind.PlainText;
        var mode = CodeReadingMode == "Explicación"
            ? Lector.Shared.Enums.CodeReadingMode.Explanation
            : Lector.Shared.Enums.CodeReadingMode.Natural;

        var culture = ReadingCulture == "English" ? ProcessingCulture.English : ProcessingCulture.Spanish;
        var symbolMode = SymbolsEnabled
            ? Parse(SymbolMode, Lector.Shared.Enums.SymbolMode.Interpret)
            : Lector.Shared.Enums.SymbolMode.Verbatim;
        var textOptions = new TextProcessingOptions
        {
            SymbolMode = symbolMode,
            EmojiMode = Parse(EmojiMode, Lector.Shared.Enums.EmojiMode.Interpret),
            NumberMode = Parse(NumberMode, Lector.Shared.Enums.NumberMode.Contextual),
            Culture = culture
        };

        var voiceId = SelectedVoice is not null && _voiceById.TryGetValue(SelectedVoice, out var selected)
            ? selected.Voice.Id
            : _voices.DefaultVoiceId;

        var request = new ReadingRequest(Text, kind, mode,
            TextOptions: textOptions,
            CodeOptions: new CodeReadingOptions { Mode = mode, Culture = culture },
            Playback: new PlaybackRequest(string.Empty,
                VoiceId: voiceId,
                Rate: ReadingRate,
                Culture: culture == ProcessingCulture.Spanish ? "es-ES" : "en-US"));

        Status = "Preparando…";
        await _coordinator.PlayAsync(request);
    }

    private static T Parse<T>(string value, T fallback) where T : struct, Enum =>
        Enum.TryParse<T>(value, ignoreCase: true, out var parsed) ? parsed : fallback;

    private async Task PasteAsync()
    {
        var text = await Clipboard.Default.GetTextAsync();
        if (!string.IsNullOrWhiteSpace(text))
            Text = text;
    }

    private async Task ImportAsync()
    {
        var result = await FilePicker.Default.PickAsync(new PickOptions
        {
            PickerTitle = "Selecciona un documento de texto o código"
        });
        if (result is null)
            return;

        try
        {
            var document = await DocumentImporter.ImportAsync(result.FullPath);
            Text = document.Content;
            CodeModeEnabled = document.IsCode;
            Status = $"Importado: {document.Title}";
        }
        catch (Exception ex)
        {
            Status = $"No se pudo importar: {ex.Message}";
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}
