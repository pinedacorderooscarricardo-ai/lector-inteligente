using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Lector.Core.Abstractions;
using Lector.Core.Reading;
using Lector.Shared.Enums;
using Lector.Shared.Errors;
using Lector.Shared.Models;
using Microsoft.Maui.ApplicationModel;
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
    private readonly IVoiceCatalog _catalog;
    private readonly IPreferencesStore _preferences;
    private readonly IDocumentImportService _documents;
    private readonly Func<Task<string?>> _pasteText;
    private readonly Func<Task<string?>> _pickFile;
    private readonly Action<Action> _dispatch;
    private readonly Func<bool> _isMainThread;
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
    private bool _isAdvancedExpanded;
    private bool _isBusy;
    private string _importError = string.Empty;
    private string? _importedText;
    private string? _importedFileName;

    public MainViewModel(ReadingCoordinator coordinator, ISpeechPlaybackEngine playback,
        IVoiceCatalog catalog, IPreferencesStore preferences, IDocumentImportService documents,
        Func<Task<string?>>? pasteText = null, Func<Task<string?>>? pickFile = null,
        Action<Action>? dispatch = null, Func<bool>? isMainThread = null)
    {
        _coordinator = coordinator;
        _playback = playback;
        _catalog = catalog;
        _preferences = preferences;
        _documents = documents;

        // Los servicios de plataforma se pueden sustituir en pruebas; en producción se
        // usan las implementaciones de MAUI.
        _pasteText = pasteText ?? (() => Clipboard.Default.GetTextAsync());
        _pickFile = pickFile ?? PickFileAsync;
        _dispatch = dispatch ?? RunOnUiThread;
        _isMainThread = isMainThread ?? (() => MainThread.IsMainThread);

        // Las preferencias se recuperan al iniciar; los valores por defecto solo se
        // aplican la primera vez (símbolos interpretados, modo código desactivado).
        // La lectura es una consulta local breve y no bloquea la interfaz.
        _codeModeEnabled = _preferences.Get<bool?>("CodeModeEnabled") ?? false;
        _symbolsEnabled = _preferences.Get<bool?>("SymbolsEnabled") ?? true;
        _readingRate = _preferences.Get<double?>("ReadingRate") ?? 1.0;
        _offlineOnly = _preferences.Get<bool?>("OfflineVoicesOnly") ?? true;

        // Los selectores también persisten (antes cada reinicio los devolvía a
        // Interpret/Contextual/Natural/Español). Solo se acepta un valor que
        // siga estando entre las opciones ofrecidas por la interfaz.
        if (_preferences.Get<string?>("SymbolMode") is { } symbolMode && SymbolModes.Contains(symbolMode))
            _symbolMode = symbolMode;
        if (_preferences.Get<string?>("EmojiMode") is { } emojiMode && EmojiModes.Contains(emojiMode))
            _emojiMode = emojiMode;
        if (_preferences.Get<string?>("NumberMode") is { } numberMode && NumberModes.Contains(numberMode))
            _numberMode = numberMode;
        if (_preferences.Get<string?>("CodeReadingMode") is { } codeReadingMode && CodeReadingModes.Contains(codeReadingMode))
            _codeReadingMode = codeReadingMode;
        if (_preferences.Get<string?>("ReadingCulture") is { } readingCulture && ReadingCultures.Contains(readingCulture))
            _readingCulture = readingCulture;

        _catalog.ErrorOccurred += (_, e) => _dispatch(() => Status = e.Message);
        _playback.StatusChanged += (_, s) => _dispatch(() =>
        {
            Status = PlaybackStatusFormatter.Compact(s);
            Progress = s.Fraction;
            CurrentText = s.CurrentText ?? string.Empty;
            RefreshPlaybackUi();
        });
        _playback.ErrorOccurred += (_, e) => _dispatch(() => Status = e.Message);

        PlayCommand = new Command(async () => await SafeAsync(PlayAsync), () => !string.IsNullOrWhiteSpace(Text));
        PauseCommand = new Command(async () => await SafeAsync(() => _playback.PauseAsync()),
            () => _playback.State is PlaybackState.Playing or PlaybackState.Buffering or PlaybackState.Preparing);
        ResumeCommand = new Command(async () => await SafeAsync(() => _playback.ResumeAsync()),
            () => _playback.State == PlaybackState.Paused);
        StopCommand = new Command(async () => await SafeAsync(StopAsync));
        PasteCommand = new Command(async () => await SafeAsync(PasteAsync));
        ImportCommand = new Command(async () => await SafeAsync(ImportAsync, showBusy: true), () => !IsBusy);
        RefreshVoicesCommand = new Command(async () => await SafeAsync(() => LoadVoicesAsync(forceRefresh: true), showBusy: true), () => !IsBusy);
        ToggleAdvancedCommand = new Command(() => IsAdvancedExpanded = !IsAdvancedExpanded);
        TogglePlaybackCommand = new Command(async () => await SafeAsync(TogglePlaybackAsync), CanTogglePlayback);
    }

    public ICommand PlayCommand { get; }
    public ICommand PauseCommand { get; }
    public ICommand ResumeCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand PasteCommand { get; }
    public ICommand ImportCommand { get; }
    public ICommand RefreshVoicesCommand { get; }
    public ICommand ToggleAdvancedCommand { get; }
    public ICommand TogglePlaybackCommand { get; }

    /// <summary>Error de importación mostrado junto al campo, no solo en la barra de estado.</summary>
    public string ImportError
    {
        get => _importError;
        private set
        {
            if (!Set(ref _importError, value)) return;
            OnPropertyChanged(nameof(HasImportError));
        }
    }

    public bool HasImportError => !string.IsNullOrWhiteSpace(ImportError);

    /// <summary>Verdadero mientras importa un documento o actualiza el catálogo de voces.</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!Set(ref _isBusy, value)) return;
            (ImportCommand as Command)?.ChangeCanExecute();
            (RefreshVoicesCommand as Command)?.ChangeCanExecute();
        }
    }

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
        set
        {
            if (!Set(ref _text, value)) return;
            (PlayCommand as Command)?.ChangeCanExecute();
            (TogglePlaybackCommand as Command)?.ChangeCanExecute();
            OnPropertyChanged(nameof(CharacterCountText));
        }
    }

    /// <summary>Activado: el contenido se interpreta como código fuente.</summary>
    public bool CodeModeEnabled
    {
        get => _codeModeEnabled;
        set
        {
            if (!Set(ref _codeModeEnabled, value)) return;
            _ = PersistAsync("CodeModeEnabled", value);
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
            _ = PersistAsync("SymbolsEnabled", value);
            Status = value ? "Procesamiento de símbolos activado" : "Símbolos sin interpretar";
        }
    }

    public string SymbolMode
    {
        get => _symbolMode;
        set
        {
            if (!Set(ref _symbolMode, value)) return;
            _ = PersistAsync("SymbolMode", value);
            Status = $"Símbolos: {value}";
        }
    }

    public string EmojiMode
    {
        get => _emojiMode;
        set
        {
            if (!Set(ref _emojiMode, value)) return;
            _ = PersistAsync("EmojiMode", value);
        }
    }

    public string NumberMode
    {
        get => _numberMode;
        set
        {
            if (!Set(ref _numberMode, value)) return;
            _ = PersistAsync("NumberMode", value);
        }
    }

    public string CodeReadingMode
    {
        get => _codeReadingMode;
        set
        {
            if (!Set(ref _codeReadingMode, value)) return;
            _ = PersistAsync("CodeReadingMode", value);
        }
    }

    /// <summary>Idioma del texto de entrada (no de la voz seleccionada).</summary>
    public string ReadingCulture
    {
        get => _readingCulture;
        set
        {
            if (!Set(ref _readingCulture, value)) return;
            _ = PersistAsync("ReadingCulture", value);
        }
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
            _ = PersistAsync("OfflineVoicesOnly", value);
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
          VoicePresentation.StateText(SelectedVoiceOption.Availability.State);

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

            await _catalog.SelectAvailableAsync(option.Availability, _offlineOnly, persist: true);
            VoiceStatus = $"Voz aplicada: {option.Label}";
        }
        catch (Exception ex)
        {
            VoiceStatus = $"No se pudo aplicar la voz seleccionada: {UserFacingErrors.Describe(ex)}";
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
            _ = PersistAsync("ReadingRate", clamped);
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

    /// <summary>Controla el panel de ajustes avanzados de la pantalla única.</summary>
    public bool IsAdvancedExpanded
    {
        get => _isAdvancedExpanded;
        set
        {
            if (Set(ref _isAdvancedExpanded, value))
                OnPropertyChanged(nameof(AdvancedToggleText));
        }
    }

    public string AdvancedToggleText => IsAdvancedExpanded ? "Ocultar ▴" : "Opciones ▾";

    public string CharacterCountText => $"{Text.Length:N0} caracteres";

    private bool IsPlaying => _playback.State is PlaybackState.Playing or PlaybackState.Buffering
        or PlaybackState.Preparing or PlaybackState.Initializing;

    /// <summary>Un solo botón: pausa durante la lectura, play/reanudar en el resto de estados.</summary>
    public string PlayButtonGlyph => IsPlaying ? "❚❚" : "▶";

    public string PlayButtonLabel => IsPlaying
        ? "Pausar lectura"
        : _playback.State == PlaybackState.Paused ? "Reanudar lectura" : "Leer en voz alta";

    /// <summary>Icono vectorial del botón de reproducción, coherente con su etiqueta accesible.</summary>
    public string PlayButtonIcon => IsPlaying ? "pause.svg" : "play.svg";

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
                _catalog.InvalidateVerification();

            var available = await _catalog.GetVoicesAsync();
            var options = available
                .Where(v => !_offlineOnly || v.IsAvailableOffline)
                .Select(v => new VoiceOption(VoicePresentation.KeyOf(v),
                    VoicePresentation.LabelOf(v), v))
                .OrderBy(v => v.Label, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();

            VoiceOption? restored = null;
            _suppressSelectionPersistence = true;
            try
            {
                Voices.Clear();
                foreach (var option in options)
                    Voices.Add(option);

                var persisted = _catalog.DefaultVoiceId;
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
            VoiceStatus = VoicePresentation.BuildStatus(available, options, restored is not null,
                VoiceStatus, _voiceWasReconciled);
        }
        catch (Exception ex)
        {
            VoiceStatus = $"No se pudieron enumerar las voces: {UserFacingErrors.Describe(ex)}";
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
            _catalog.ClearDefaultVoice();
            VoiceStatus = "La voz guardada ya no está instalada. Se propone una alternativa.";
            return;
        }
        if (!known.IsAvailableOffline && _offlineOnly)
            VoiceStatus = "La voz guardada no funciona sin conexión. Se propone una alternativa local.";
    }

    /// <summary>Escribe una preferencia fuera del hilo de UI y no propaga fallos de SQLite.</summary>
    private async Task PersistAsync<T>(string key, T value)
    {
        try
        {
            await _preferences.SetAsync(key, value).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatch(() =>
                Status = $"No se pudo guardar la preferencia: {UserFacingErrors.Describe(ex)}");
        }
    }

    /// <summary>
    /// Envuelve cada comando de la interfaz para que una excepción nunca se escape
    /// hacia el bucle de eventos y cierre la aplicación.
    /// </summary>
    private async Task SafeAsync(Func<Task> action, bool showBusy = false)
    {
        try
        {
            if (showBusy) _dispatch(() => IsBusy = true);

            // Sin ConfigureAwait(false): las continuaciones deben volver al hilo
            // de UI para actualizar propiedades enlazadas.
            await action();
        }
        catch (OperationCanceledException)
        {
            _dispatch(() => Status = "Operación cancelada.");
        }
        catch (Exception ex)
        {
            _dispatch(() => Status = $"Error: {UserFacingErrors.Describe(ex)}");
        }
        finally
        {
            if (showBusy) _dispatch(() => IsBusy = false);
        }
    }

    private async Task TogglePlaybackAsync()
    {
        if (IsPlaying)
        {
            await _playback.PauseAsync();
            RefreshPlaybackUi();
            return;
        }
        if (_playback.State == PlaybackState.Paused)
        {
            await _playback.ResumeAsync();
            RefreshPlaybackUi();
            return;
        }
        await PlayAsync();
        RefreshPlaybackUi();
    }

    private bool CanTogglePlayback() => IsPlaying || _playback.State == PlaybackState.Paused
        || (_playback.State != PlaybackState.Stopping && !string.IsNullOrWhiteSpace(Text));

    private async Task StopAsync()
    {
        await _playback.StopAsync();
        RefreshPlaybackUi();
    }

    private void RefreshPlaybackUi()
    {
        (PauseCommand as Command)?.ChangeCanExecute();
        (ResumeCommand as Command)?.ChangeCanExecute();
        (TogglePlaybackCommand as Command)?.ChangeCanExecute();
        OnPropertyChanged(nameof(PlayButtonGlyph));
        OnPropertyChanged(nameof(PlayButtonLabel));
        OnPropertyChanged(nameof(PlayButtonIcon));
    }

    private async Task PlayAsync()
    {
        // La extensión del archivo importado solo es evidencia mientras el
        // texto no se haya editado: si el usuario lo modifica, deja de aplicar.
        var sourceFileName = string.Equals(Text, _importedText, StringComparison.Ordinal)
            ? _importedFileName
            : null;
        var preferences = new ReadingPreferences(
            CodeModeEnabled, CodeReadingMode, ReadingCulture, SymbolsEnabled,
            SymbolMode, EmojiMode, NumberMode, ReadingRate,
            SourceFileName: sourceFileName);
        var voiceId = SelectedVoiceOption?.VoiceId ?? _catalog.DefaultVoiceId;

        Status = "Preparando…";
        await _coordinator.PlayAsync(ReadingRequestFactory.Create(Text, preferences, voiceId));
    }

    private async Task PasteAsync()
    {
        var text = await _pasteText();
        if (!string.IsNullOrWhiteSpace(text))
            Text = text;
    }

    private async Task ImportAsync()
    {
        ImportError = string.Empty;
        try
        {
            var path = await _pickFile();
            if (path is null)
                return;

            var document = await _documents.ImportAsync(path);
            Text = document.Content;
            _importedText = document.Content;
            _importedFileName = document.Title;
            // El modo código se muestra según el documento, pero sin persistir:
            // importar un .txt no debe apagar para siempre el modo que el
            // usuario tenía activado (el setter de CodeModeEnabled guarda).
            _codeModeEnabled = document.IsCode;
            OnPropertyChanged(nameof(CodeModeEnabled));
            ImportError = string.Empty;
            Status = $"Importado: {document.Title}";
        }
        catch (Exception ex)
        {
            ImportError = $"No se pudo importar: {UserFacingErrors.Describe(ex)}";
            Status = ImportError;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        if (_isMainThread())
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            return;
        }

        // Red de seguridad: cualquier ruta que se olvide de marshalar no debe
        // tocar controles de plataforma desde un hilo secundario.
        _dispatch(() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name)));
    }

    private static async Task<string?> PickFileAsync()
    {
        var result = await FilePicker.Default.PickAsync(new PickOptions
        {
            PickerTitle = "Selecciona un documento de texto o código"
        });
        return result?.FullPath;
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
