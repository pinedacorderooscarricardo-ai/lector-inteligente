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
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Storage;

namespace Lector.App.ViewModels;

/// <summary>Opción estable del selector: la identidad es VoiceId+EngineId, nunca el texto visible.</summary>
public sealed record VoiceOption(string Key, string Label, VoiceAvailability Availability)
{
    public string VoiceId => Availability.Voice.Id;
}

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
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private readonly SemaphoreSlim _selectionGate = new(1, 1);

    private string _text = string.Empty;
    private bool _codeModeEnabled;
    private bool _symbolsEnabled = true;
    private string _symbolMode = nameof(Lector.Shared.Enums.SymbolMode.Interpret);
    private string _emojiMode = nameof(Lector.Shared.Enums.EmojiMode.Interpret);
    private string _numberMode = nameof(Lector.Shared.Enums.NumberMode.Contextual);
    private string _codeReadingMode = "Natural";
    private string _readingCulture = "Español";
    private VoiceOption? _selectedVoiceOption;
    private bool _offlineOnly = true;
    private string _voiceStatus = "Consultando voces…";
    private double _readingRate = 1.0;
    private double _progress;
    private string _status = "Listo";
    private string _currentText = string.Empty;
    private bool _voicesLoaded;
    private bool _suppressSelectionPersistence;
    private bool _voiceWasReconciled;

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
        _offlineOnly = _store.GetSetting<bool?>("OfflineVoicesOnly") ?? true;

        _voices.ErrorOccurred += (_, e) => RunOnUiThread(() => Status = e.Message);
        _playback.StatusChanged += (_, s) => RunOnUiThread(() =>
        {
            Status = s.TotalFragments == 0
                ? s.State.ToString()
                : $"{s.State} — fragmento {s.CurrentFragment + 1} de {s.TotalFragments}";
            Progress = s.Fraction;
            CurrentText = s.CurrentText ?? string.Empty;
            (PauseCommand as Command)?.ChangeCanExecute();
            (ResumeCommand as Command)?.ChangeCanExecute();
        });
        _playback.ErrorOccurred += (_, e) => RunOnUiThread(() => Status = e.Message);

        PlayCommand = new Command(async () => await SafeAsync(PlayAsync), () => !string.IsNullOrWhiteSpace(Text));
        PauseCommand = new Command(async () => await SafeAsync(() => _playback.PauseAsync()),
            () => _playback.State is PlaybackState.Playing or PlaybackState.Buffering or PlaybackState.Preparing);
        ResumeCommand = new Command(async () => await SafeAsync(() => _playback.ResumeAsync()),
            () => _playback.State == PlaybackState.Paused);
        StopCommand = new Command(async () => await SafeAsync(() => _playback.StopAsync()));
        PasteCommand = new Command(async () => await SafeAsync(PasteAsync));
        ImportCommand = new Command(async () => await SafeAsync(ImportAsync));
        RefreshVoicesCommand = new Command(async () => await SafeAsync(() => LoadVoicesAsync(forceRefresh: true)));
    }

    public ICommand PlayCommand { get; }
    public ICommand PauseCommand { get; }
    public ICommand ResumeCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand PasteCommand { get; }
    public ICommand ImportCommand { get; }
    public ICommand RefreshVoicesCommand { get; }

    // 'Verbatim' es el modo interno que usa el interruptor desactivado; no se ofrece
    // como opción del selector para no duplicar el mismo control con otro nombre.
    public string[] SymbolModes { get; } = Enum.GetNames<Lector.Shared.Enums.SymbolMode>()
        .Where(n => n != nameof(Lector.Shared.Enums.SymbolMode.Verbatim)).ToArray();
    public string[] EmojiModes { get; } = Enum.GetNames<EmojiMode>();
    public string[] NumberModes { get; } = Enum.GetNames<NumberMode>();
    public string[] CodeReadingModes { get; } = { "Natural", "Explicación", "Técnico" };
    public string[] ReadingCultures { get; } = { "Español", "English" };

    public ObservableCollection<VoiceOption> Voices { get; } = new();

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

    /// <summary>Idioma del texto de entrada (no de la voz seleccionada).</summary>
    public string ReadingCulture
    {
        get => _readingCulture;
        set => Set(ref _readingCulture, value);
    }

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
            _store.SetSetting("OfflineVoicesOnly", value);
            _voicesLoaded = false;
            _ = LoadVoicesAsync();
        }
    }

    public VoiceOption? SelectedVoiceOption
    {
        get => _selectedVoiceOption;
        set
        {
            if (!Set(ref _selectedVoiceOption, value)) return;
            OnPropertyChanged(nameof(SelectedVoiceDetails));
            if (_suppressSelectionPersistence || value is null)
                return;
            _ = ApplyVoiceSelectionAsync(value);
        }
    }

    /// <summary>Idioma, plataforma y estado de la voz elegida, sin abrir otro selector.</summary>
    public string SelectedVoiceDetails => SelectedVoiceOption is null
        ? "Ninguna voz seleccionada: se usará la voz del sistema."
        : $"{SelectedVoiceOption.Availability.Voice.Culture} · {SelectedVoiceOption.Availability.Platform} · " +
          StateText(SelectedVoiceOption.Availability.State);

    /// <summary>Mensaje estable sobre el catálogo de voces (no se sobrescribe con cada evento).</summary>
    public string VoiceStatus
    {
        get => _voiceStatus;
        set => Set(ref _voiceStatus, value);
    }

    private async Task ApplyVoiceSelectionAsync(VoiceOption option)
    {
        await _selectionGate.WaitAsync();
        try
        {
            // Dos cambios rápidos en el Picker: solo se aplica el último.
            if (!ReferenceEquals(_selectedVoiceOption, option))
                return;

            await _voices.SelectAvailableAsync(option.Availability, requireVerified: _offlineOnly);
            VoiceStatus = $"Voz aplicada: {option.Label}";
        }
        catch (Exception ex)
        {
            VoiceStatus = $"No se pudo aplicar la voz seleccionada: {ex.Message}";
        }
        finally
        {
            _selectionGate.Release();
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

    /// <summary>Carga el catálogo una sola vez; 'Actualizar' fuerza una nueva verificación.</summary>
    public async Task LoadVoicesAsync(bool forceRefresh = false)
    {
        if (_voicesLoaded && !forceRefresh)
            return;

        await _loadGate.WaitAsync();
        try
        {
            if (_voicesLoaded && !forceRefresh)
                return;

            // La verificación prueba cada voz sintetizando audio y cambiando la voz
            // del motor: hacerlo durante una lectura la interrumpiría.
            if (_playback.State is PlaybackState.Playing or PlaybackState.Buffering
                               or PlaybackState.Paused or PlaybackState.Preparing)
            {
                VoiceStatus = "Detén la lectura para actualizar las voces.";
                return;
            }

            VoiceStatus = "Verificando voces…";
            _voiceWasReconciled = false;
            if (forceRefresh)
                _voices.InvalidateVerification();

            var available = await _voices.GetVoicesAsync();
            var options = available
                .Where(v => !_offlineOnly || v.IsAvailableOffline)
                .Select(v => new VoiceOption(KeyOf(v), LabelOf(v), v))
                .OrderBy(v => v.Label, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();

            VoiceOption? restored = null;
            _suppressSelectionPersistence = true;
            try
            {
                Voices.Clear();
                foreach (var option in options)
                    Voices.Add(option);

                var persisted = _voices.DefaultVoiceId;
                restored = persisted is null
                    ? null
                    : options.FirstOrDefault(v =>
                        string.Equals(v.VoiceId, persisted, StringComparison.OrdinalIgnoreCase));

                // No se hacen cambios silenciosos: si la voz guardada desaparece o deja
                // de ser local, se informa y se elige una alternativa de forma explícita.
                if (persisted is not null && restored is null)
                    ReconcileMissingVoice(available, persisted);

                SelectedVoiceOption = restored ?? options.FirstOrDefault();
                OnPropertyChanged(nameof(SelectedVoiceDetails));
            }
            finally
            {
                _suppressSelectionPersistence = false;
            }

            _voicesLoaded = true;
            VoiceStatus = BuildVoiceStatus(available, options, restored is not null,
                VoiceStatus, _voiceWasReconciled);
        }
        catch (Exception ex)
        {
            VoiceStatus = $"No se pudieron enumerar las voces: {ex.Message}";
        }
        finally
        {
            _loadGate.Release();
        }
    }

    private void ReconcileMissingVoice(IReadOnlyList<VoiceAvailability> available, string persisted)
    {
        var known = available.FirstOrDefault(v =>
            string.Equals(v.Voice.Id, persisted, StringComparison.OrdinalIgnoreCase));
        _voiceWasReconciled = true;
        if (known is null)
        {
            _voices.ClearDefaultVoice();
            VoiceStatus = "La voz guardada ya no está instalada. Se propone una alternativa.";
            return;
        }
        if (!known.IsAvailableOffline && _offlineOnly)
            VoiceStatus = "La voz guardada no funciona sin conexión. Se propone una alternativa local.";
    }

    private static string BuildVoiceStatus(IReadOnlyList<VoiceAvailability> available,
        IReadOnlyList<VoiceOption> options, bool restored, string currentStatus, bool reconciled)
    {
        if (reconciled)
            return currentStatus;

        if (available.Count == 0 || options.Count == 0)
        {
            if (available.Any(v => v.State == VoiceAvailabilityState.RequiresInternet))
                return "Todas las voces requieren conexión; no hay alternativa local.";
            if (available.Count > 0)
                return "Ninguna voz superó la verificación local; no se puede garantizar uso sin Internet.";
            return "No hay voces locales verificadas en este dispositivo.";
        }

        return restored
            ? $"{options.Count} voz/voces disponibles."
            : $"{options.Count} voz/voces disponibles. Se seleccionó la primera de forma automática.";
    }

    private static string KeyOf(VoiceAvailability v) => $"{v.EngineId}:{v.Voice.Id}";

    private static string LabelOf(VoiceAvailability v) =>
        $"{v.Voice.Name} ({v.Voice.Culture}) · {v.Platform}" +
        (v.State == VoiceAvailabilityState.VerifiedOffline ? " · local" : string.Empty);

    private static string StateText(VoiceAvailabilityState state) => state switch
    {
        VoiceAvailabilityState.VerifiedOffline => "verificada offline",
        VoiceAvailabilityState.Installed => "instalada (sin verificar)",
        VoiceAvailabilityState.RequiresInternet => "requiere conexión",
        VoiceAvailabilityState.VerificationFailed => "verificación fallida",
        VoiceAvailabilityState.Unavailable => "no disponible",
        _ => "estado indeterminado"
    };

    /// <summary>
    /// Envuelve cada comando de la interfaz para que una excepción nunca se escape
    /// hacia el bucle de eventos y cierre la aplicación.
    /// </summary>
    private async Task SafeAsync(Func<Task> action)
    {
        try
        {
            // Sin ConfigureAwait(false): las continuaciones deben volver al hilo
            // de UI para actualizar propiedades enlazadas.
            await action();
        }
        catch (OperationCanceledException)
        {
            RunOnUiThread(() => Status = "Operación cancelada.");
        }
        catch (Exception ex)
        {
            RunOnUiThread(() => Status = $"Error: {ex.Message}");
        }
    }

    private async Task PlayAsync()
    {
        // El interruptor decide la modalidad; el selector "Natural/Explicación" solo
        // elige cómo se narra el código cuando el modo código está activado.
        var kind = CodeModeEnabled ? ReadingInputKind.Code : ReadingInputKind.PlainText;
        var mode = CodeReadingMode switch
        {
            "Explicación" or "Explanation" => Lector.Shared.Enums.CodeReadingMode.Explanation,
            "Técnico" or "Technical" => Lector.Shared.Enums.CodeReadingMode.TechnicalFallback,
            _ => Lector.Shared.Enums.CodeReadingMode.Natural
        };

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

        var voiceId = SelectedVoiceOption?.VoiceId ?? _voices.DefaultVoiceId;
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
        try
        {
            var result = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "Selecciona un documento de texto o código"
            });
            if (result is null)
                return;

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

    private void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        if (MainThread.IsMainThread)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            return;
        }

        // Red de seguridad: cualquier ruta que se olvide de marshalar no debe
        // tocar controles de plataforma desde un hilo secundario.
        MainThread.BeginInvokeOnMainThread(() =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name)));
    }

    private static void RunOnUiThread(Action action)
    {
        if (MainThread.IsMainThread)
            action();
        else
            MainThread.BeginInvokeOnMainThread(action);
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}
