using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Lector.Core.Abstractions;
using Lector.Core.Configuration;
using Lector.Core.Reading;
using Lector.Infrastructure.Documents;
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
    private readonly Dictionary<string, VoiceAvailability> _voiceById = new(StringComparer.Ordinal);

    private string _text = string.Empty;
    private string _readingMode = "Automático";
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

    public MainViewModel(ReadingCoordinator coordinator, ISpeechPlaybackEngine playback, VoiceManager voices)
    {
        _coordinator = coordinator;
        _playback = playback;
        _voices = voices;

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

    public ObservableCollection<string> ReadingModes { get; } =
        new() { "Automático", "Texto plano", "Código (natural)", "Código (explicación)" };

    public string[] SymbolModes { get; } = Enum.GetNames<SymbolMode>();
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

    public string ReadingMode
    {
        get => _readingMode;
        set => Set(ref _readingMode, value);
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
        set => Set(ref _selectedVoice, value);
    }

    public double ReadingRate
    {
        get => _readingRate;
        set => Set(ref _readingRate, Math.Clamp(value, 0.1, 5.0));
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
        var (kind, mode) = ReadingMode switch
        {
            "Texto plano" => (ReadingInputKind.PlainText, Lector.Shared.Enums.CodeReadingMode.Natural),
            "Código (natural)" => (ReadingInputKind.Code, Lector.Shared.Enums.CodeReadingMode.Natural),
            "Código (explicación)" => (ReadingInputKind.Code, Lector.Shared.Enums.CodeReadingMode.Explanation),
            _ => (ReadingInputKind.Auto, Lector.Shared.Enums.CodeReadingMode.Natural)
        };

        if (kind == ReadingInputKind.Code && CodeReadingMode == "Explicación")
            mode = Lector.Shared.Enums.CodeReadingMode.Explanation;

        var culture = ReadingCulture == "English" ? ProcessingCulture.English : ProcessingCulture.Spanish;
        var textOptions = new TextProcessingOptions
        {
            SymbolMode = Parse(SymbolMode, Lector.Shared.Enums.SymbolMode.Interpret),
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
            ReadingMode = document.IsCode ? "Código (natural)" : "Texto plano";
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
