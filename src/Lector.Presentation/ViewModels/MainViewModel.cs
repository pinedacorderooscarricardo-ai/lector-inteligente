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

/// <summary>
/// Expone al usuario todas las opciones que realmente llegan a los procesadores:
/// símbolos, emojis, números, voz local, velocidad e idioma. Ningún control es decorativo.
/// La lógica de cada área vive en coordinadores propios; este ViewModel mantiene el
/// contrato enlazado por XAML y orquesta las actualizaciones visibles.
/// </summary>
public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly ReadingCoordinator _coordinator;
    private readonly ISpeechPlaybackEngine _playback;
    private readonly IVoiceCatalog _catalog;
    private readonly PlaybackPresentationCoordinator _playbackPresentation;
    private readonly ReaderSettingsCoordinator _readerSettings;
    private readonly DocumentImportCoordinator _documentImport;
    private readonly VoicePresentationCoordinator _voicePresentation;
    private readonly ProfilePresentationCoordinator _profilePresentation;
    private readonly Action<Action> _dispatch;
    private readonly Func<bool> _isMainThread;
    // Se conservan los delegados para poder desuscribirse: el ViewModel es singleton
    // y un evento del catálogo o del reproductor no debe retenerlo tras su cierre.
    private readonly EventHandler<SpeechError> _catalogErrorHandler;
    private readonly EventHandler<PlaybackStatus> _playbackStatusHandler;
    private readonly EventHandler<SpeechError> _playbackErrorHandler;
    private int _disposed;
    // Dueño: este ViewModel. Se cancela en Dispose para que ninguna operación en
    // vuelo (carga de voces, importación, guardado de preferencias) siga tocando
    // estado tras el cierre. No se dispone la fuente: las continuaciones en vuelo
    // aún pueden sostener el token y usarlo tras disponer lanzaría
    // ObjectDisposedException en vez de completar la cancelación; es terminal
    // (singleton) y la propia fuente solo retiene estado hasta el GC.
    private readonly CancellationTokenSource _lifetimeCts = new();

    private readonly ViewModelCommand _playCommand;
    private readonly ViewModelCommand _pauseCommand;
    private readonly ViewModelCommand _resumeCommand;
    private readonly ViewModelCommand _stopCommand;
    private readonly ViewModelCommand _pasteCommand;
    private readonly ViewModelCommand _importCommand;
    private readonly ViewModelCommand _refreshVoicesCommand;
    private readonly ViewModelCommand _toggleAdvancedCommand;
    private readonly ViewModelCommand _togglePlaybackCommand;
    private readonly ViewModelCommand _newProfileCommand;
    private readonly ViewModelCommand _saveProfileCommand;
    private readonly ViewModelCommand _duplicateProfileCommand;
    private readonly ViewModelCommand _deleteProfileCommand;
    private readonly ViewModelCommand _applyProfileCommand;
    private readonly ViewModelCommand _zoomInCommand;
    private readonly ViewModelCommand _zoomOutCommand;
    private readonly ViewModelCommand _clearTextCommand;
    private readonly ViewModelCommand _skipForwardCommand;
    private readonly ViewModelCommand _skipBackwardCommand;
    // Historial de documentos importados: opcional (null en pruebas antiguas y CLI);
    // sin almacén las operaciones de historial quedan vacías, nunca simuladas.
    private readonly IReadingHistoryStore? _history;

    private string _text = string.Empty;
    private bool _codeModeEnabled;
    private bool _symbolsEnabled = true;
    private string _symbolMode = nameof(Lector.Shared.Enums.SymbolMode.Interpret);
    private string _emojiMode = nameof(Lector.Shared.Enums.EmojiMode.Interpret);
    private string _numberMode = nameof(Lector.Shared.Enums.NumberMode.Contextual);
    private string _codeReadingMode = "Natural";
    private string _readingCulture = "Español";
    private string _programmingLanguage = ReaderSettingsCoordinator.AutomaticLanguage;
    private VoiceOption? _selectedVoiceOption;
    private bool _offlineOnly = true;
    private string _voiceStatus = "Consultando voces…";
    private double _readingRate = 1.0;
    private double _readingVolume = 1.0;
    private double _readingPitch = 1.0;
    private VoiceProfile? _selectedProfile;
    private string _profileName = string.Empty;
    private string _profileStatus = "Selecciona una voz y guarda tu primer perfil.";
    private double _progress;
    private string _status = "Listo";
    private string _currentText = string.Empty;
    private bool _suppressSelectionPersistence;
    private bool _isAdvancedExpanded;
    private bool _isBusy;
    private string _importError = string.Empty;
    private string? _importedText;
    private string? _importedFileName;
    private string _importedFormat = "text";
    private bool _importedIsCode;
    private double _readerZoom = 1.0;
    private string _playbackPositionText = "0:00";
    private string _playbackDurationText = "0:00";
    private string _historyStatus = string.Empty;
    // Mayor generación de sesión aceptada en la interfaz: un estado tardío de una
    // sesión anterior (saltos, stop+play) no puede retroceder la posición visible.
    private long _playbackGeneration;

    public MainViewModel(ReadingCoordinator coordinator, ISpeechPlaybackEngine playback,
        IVoiceCatalog catalog, IPreferencesStore preferences, IDocumentImportService documents,
        IVoiceProfileStore profiles,
        Func<Task<string?>>? pasteText = null, Func<Task<string?>>? pickFile = null,
        Action<Action>? dispatch = null, Func<bool>? isMainThread = null,
        IClipboardService? clipboard = null, IFilePickerService? filePicker = null,
        IUiDispatcher? uiDispatcher = null, IReadingHistoryStore? history = null)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _playback = playback ?? throw new ArgumentNullException(nameof(playback));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(profiles);

        // Los delegados explícitos tienen prioridad (pruebas); en producción llegan
        // los servicios de plataforma y, si faltan, se usan alternativas inocuas.
        Func<Task<string?>> pasteFallback;
        if (clipboard is { } clipboardService)
            pasteFallback = clipboardService.GetTextAsync;
        else
            pasteFallback = static () => Task.FromResult<string?>(null);
        var paste = pasteText ?? pasteFallback;

        Func<Task<string?>> pickFallback;
        if (filePicker is { } pickerService)
            pickFallback = pickerService.PickFileAsync;
        else
            pickFallback = static () => Task.FromResult<string?>(null);
        var pick = pickFile ?? pickFallback;

        Action<Action> dispatchFallback;
        Func<bool> mainThreadFallback;
        if (uiDispatcher is { } dispatcher)
        {
            dispatchFallback = dispatcher.Post;
            mainThreadFallback = () => dispatcher.IsMainThread;
        }
        else
        {
            dispatchFallback = static action => action();
            mainThreadFallback = static () => true;
        }
        _dispatch = dispatch ?? dispatchFallback;
        _isMainThread = isMainThread ?? mainThreadFallback;
        _history = history;

        _playbackPresentation = new PlaybackPresentationCoordinator(playback);
        _readerSettings = new ReaderSettingsCoordinator(preferences);
        _documentImport = new DocumentImportCoordinator(documents, pick, paste);
        _voicePresentation = new VoicePresentationCoordinator(catalog, playback);
        _profilePresentation = new ProfilePresentationCoordinator(
            profiles, _voicePresentation.SelectionGate);
        _readerSettings.SaveFailed += OnSettingsSaveFailed;

        // Las preferencias se recuperan al iniciar; los valores por defecto solo se
        // aplican la primera vez (símbolos interpretados, modo código desactivado).
        // Un fallo del almacén no debe impedir arrancar: se usan los valores por defecto.
        try { ApplySettings(_readerSettings.Load(SymbolModes, EmojiModes, NumberModes,
            CodeReadingModes, ReadingCultures, CodeLanguages)); }
        catch (Exception ex)
        {
            Status = $"No se pudieron cargar las preferencias: {UserFacingErrors.Describe(ex)}";
        }

        _catalogErrorHandler = (_, e) => _dispatch(() => Status = e.Message);
        _playbackStatusHandler = (_, s) => _dispatch(() =>
        {
            if (s.SessionGeneration < _playbackGeneration)
                return;
            _playbackGeneration = s.SessionGeneration;
            Status = PlaybackStatusFormatter.Compact(s);
            Progress = s.Fraction;
            CurrentText = s.CurrentText ?? string.Empty;
            PlaybackPositionText = FormatTime(s.Position);
            PlaybackDurationText = FormatTime(s.Duration);
            RefreshPlaybackUi();
        });
        _playbackErrorHandler = (_, e) => _dispatch(() => Status = e.Message);

        _catalog.ErrorOccurred += _catalogErrorHandler;
        _playback.StatusChanged += _playbackStatusHandler;
        _playback.ErrorOccurred += _playbackErrorHandler;

        _playCommand = new ViewModelCommand(async () => await SafeAsync(PlayAsync),
            () => !string.IsNullOrWhiteSpace(Text));
        _pauseCommand = new ViewModelCommand(async () => await SafeAsync(PauseAsync),
            () => _playbackPresentation.IsPlaying);
        _resumeCommand = new ViewModelCommand(async () => await SafeAsync(ResumeAsync),
            () => _playbackPresentation.IsPaused);
        _stopCommand = new ViewModelCommand(async () => await SafeAsync(StopAsync));
        _pasteCommand = new ViewModelCommand(async () => await SafeAsync(PasteAsync));
        _importCommand = new ViewModelCommand(async () => await SafeAsync(ImportAsync, showBusy: true),
            () => !IsBusy);
        _refreshVoicesCommand = new ViewModelCommand(
            async () => await SafeAsync(() => LoadVoicesAsync(forceRefresh: true), showBusy: true),
            () => !IsBusy);
        _toggleAdvancedCommand = new ViewModelCommand(() => IsAdvancedExpanded = !IsAdvancedExpanded);
        _togglePlaybackCommand = new ViewModelCommand(
            async () => await SafeAsync(TogglePlaybackAsync), CanTogglePlayback);
        _newProfileCommand = new ViewModelCommand(NewProfile);
        _saveProfileCommand = new ViewModelCommand(async () => await SafeAsync(SaveProfileAsync));
        _duplicateProfileCommand = new ViewModelCommand(
            async () => await SafeAsync(DuplicateProfileAsync), () => SelectedProfile is not null);
        _deleteProfileCommand = new ViewModelCommand(
            async () => await SafeAsync(DeleteProfileAsync), () => SelectedProfile is not null);
        _applyProfileCommand = new ViewModelCommand(
            async () => await SafeAsync(ApplyProfileAsync), () => SelectedProfile is not null);
        _zoomInCommand = new ViewModelCommand(() => ReaderZoom += 0.1);
        _zoomOutCommand = new ViewModelCommand(() => ReaderZoom -= 0.1);
        _clearTextCommand = new ViewModelCommand(ClearText,
            () => !string.IsNullOrWhiteSpace(Text));
        _skipForwardCommand = new ViewModelCommand(
            async () => await SafeAsync(() => SkipAsync(1)), () => _playbackPresentation.CanSkip);
        _skipBackwardCommand = new ViewModelCommand(
            async () => await SafeAsync(() => SkipAsync(-1)), () => _playbackPresentation.CanSkip);

        try { LoadProfiles(); }
        catch (Exception ex)
        {
            ProfileStatus = $"No se pudieron cargar los perfiles: {UserFacingErrors.Describe(ex)}";
        }

        try { LoadHistory(); }
        catch (Exception ex)
        {
            HistoryStatus = $"No se pudo cargar el historial: {UserFacingErrors.Describe(ex)}";
        }
    }

    public ICommand PlayCommand => _playCommand;
    public ICommand PauseCommand => _pauseCommand;
    public ICommand ResumeCommand => _resumeCommand;
    public ICommand StopCommand => _stopCommand;
    public ICommand PasteCommand => _pasteCommand;
    public ICommand ImportCommand => _importCommand;
    public ICommand RefreshVoicesCommand => _refreshVoicesCommand;
    public ICommand ToggleAdvancedCommand => _toggleAdvancedCommand;
    public ICommand TogglePlaybackCommand => _togglePlaybackCommand;
    public ICommand NewProfileCommand => _newProfileCommand;
    public ICommand SaveProfileCommand => _saveProfileCommand;
    public ICommand DuplicateProfileCommand => _duplicateProfileCommand;
    public ICommand DeleteProfileCommand => _deleteProfileCommand;
    public ICommand ApplyProfileCommand => _applyProfileCommand;
    public ICommand ZoomInCommand => _zoomInCommand;
    public ICommand ZoomOutCommand => _zoomOutCommand;
    public ICommand ClearTextCommand => _clearTextCommand;
    public ICommand SkipForwardCommand => _skipForwardCommand;
    public ICommand SkipBackwardCommand => _skipBackwardCommand;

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
            _importCommand.ChangeCanExecute();
            _refreshVoicesCommand.ChangeCanExecute();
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

    public ObservableCollection<VoiceOption> Voices { get; } = new();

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

    public VoiceOption? SelectedVoiceOption
    {
        get => _selectedVoiceOption;
        set
        {
            var previous = _selectedVoiceOption;
            if (!Set(ref _selectedVoiceOption, value)) return;
            OnPropertyChanged(nameof(SelectedVoiceDetails));
            if (_suppressSelectionPersistence || value is null)
                return;
            FireAndForget(() => ApplyVoiceSelectionAsync(value, previous));
        }
    }

    /// <summary>Idioma, plataforma y estado de la voz elegida, sin abrir otro selector.</summary>
    public string SelectedVoiceDetails => SelectedVoiceOption is null
        ? "Ninguna voz seleccionada: se usará la voz guardada o la del sistema."
        : $"{SelectedVoiceOption.Availability.Voice.Culture} · {SelectedVoiceOption.Availability.Platform} · " +
          VoicePresentation.StateText(SelectedVoiceOption.Availability.State);

    /// <summary>Mensaje estable sobre el catálogo de voces (no se sobrescribe con cada evento).</summary>
    public string VoiceStatus
    {
        get => _voiceStatus;
        set => Set(ref _voiceStatus, value);
    }

    private bool PlaybackActive() => _playbackPresentation.HoldsVoice;

    private async Task ApplyVoiceSelectionAsync(VoiceOption option, VoiceOption? previous)
    {
        await _voicePresentation.SelectAsync(option, _offlineOnly,
            isCurrentSelection: () => ReferenceEquals(_selectedVoiceOption, option),
            playbackActive: PlaybackActive,
            reportStatus: status => VoiceStatus = status,
            revertSelection: () => RevertSelection(previous, option),
            ct: _lifetimeCts.Token);
    }

    /// <summary>Devuelve el selector a la voz anterior si la intentada no llegó a aplicarse.</summary>
    private void RevertSelection(VoiceOption? previous, VoiceOption attempted)
    {
        if (!ReferenceEquals(_selectedVoiceOption, attempted) || ReferenceEquals(previous, attempted))
            return;

        _suppressSelectionPersistence = true;
        try { SelectedVoiceOption = previous; }
        finally { _suppressSelectionPersistence = false; }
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

    public ObservableCollection<VoiceProfile> Profiles { get; } = new();

    public VoiceProfile? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (!Set(ref _selectedProfile, value)) return;
            if (value is not null)
                ProfileName = value.Name;
            OnPropertyChanged(nameof(ProfileDetails));
            _duplicateProfileCommand.ChangeCanExecute();
            _deleteProfileCommand.ChangeCanExecute();
            _applyProfileCommand.ChangeCanExecute();
        }
    }

    /// <summary>Resumen del perfil elegido: voz, motor y parámetros guardados.</summary>
    public string ProfileDetails => SelectedProfile is null
        ? "Ningún perfil seleccionado."
        : $"{SelectedProfile.VoiceId} · {SelectedProfile.EngineId} · " +
          $"{SelectedProfile.Rate:0.0}× · tono {SelectedProfile.Pitch:0.0} · " +
          $"volumen {SelectedProfile.Volume:0.0}";

    public string ProfileName
    {
        get => _profileName;
        set => Set(ref _profileName, value);
    }

    public string ProfileStatus
    {
        get => _profileStatus;
        set => Set(ref _profileStatus, value);
    }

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

    private void LoadProfiles()
    {
        Profiles.Clear();
        var loaded = _profilePresentation.Load();
        foreach (var profile in loaded.Profiles)
            Profiles.Add(profile);

        SelectedProfile = loaded.Selected;
    }

    // ---- Historial de documentos importados ----

    public ObservableCollection<ReadingHistoryEntry> HistoryEntries { get; } = new();

    public bool HasHistory => HistoryEntries.Count > 0;

    public string HistoryStatus
    {
        get => _historyStatus;
        set => Set(ref _historyStatus, value);
    }

    private void LoadHistory()
    {
        HistoryEntries.Clear();
        if (_history is null)
            return;

        foreach (var entry in _history.GetRecent())
            HistoryEntries.Add(entry);

        OnPropertyChanged(nameof(HasHistory));
    }

    /// <summary>Registra un documento importado al frente del historial (sin contenido: solo su ruta).</summary>
    private void RecordHistory(ImportedDocument document)
    {
        if (_history is null || string.IsNullOrWhiteSpace(document.Path))
            return;

        try
        {
            _history.Add(new ReadingHistoryEntry(
                Guid.NewGuid().ToString("N"), document.Title, document.Path,
                document.Format, document.IsCode, DateTimeOffset.UtcNow.UtcTicks));
            LoadHistory();
        }
        catch (Exception ex)
        {
            HistoryStatus = $"No se pudo registrar en el historial: {UserFacingErrors.Describe(ex)}";
        }
    }

    /// <summary>
    /// Reimporta el documento de una entrada y lo deja en el editor. Devuelve
    /// <c>true</c> si se aplicó (la página puede navegar a Leer); el fallo va a
    /// <see cref="ImportError"/>/<see cref="HistoryStatus"/>, no se silencia.
    /// </summary>
    public async Task<bool> OpenHistoryEntryAsync(ReadingHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ImportError = string.Empty;
        var result = await _documentImport.ImportPathAsync(entry.SourcePath, _lifetimeCts.Token);
        if (result.Document is not { } document)
        {
            if (result.Error is not null)
            {
                ImportError = result.Error;
                HistoryStatus = result.Error;
                Status = result.Error;
            }
            return false;
        }

        ApplyImported(document);
        return true;
    }

    public void DeleteHistoryEntry(ReadingHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (_history is null)
            return;

        try
        {
            _history.Delete(entry.Id);
            LoadHistory();
        }
        catch (Exception ex)
        {
            HistoryStatus = $"No se pudo eliminar del historial: {UserFacingErrors.Describe(ex)}";
        }
    }

    public void ClearHistory()
    {
        if (_history is null)
            return;

        try
        {
            _history.Clear();
            LoadHistory();
            HistoryStatus = "Historial limpiado";
        }
        catch (Exception ex)
        {
            HistoryStatus = $"No se pudo limpiar el historial: {UserFacingErrors.Describe(ex)}";
        }
    }

    /// <summary>
    /// Desvincula el editor del perfil seleccionado: el próximo Guardar crea
    /// uno nuevo en vez de sobrescribir el actual. Sin esto, tras el primer
    /// perfil no había forma de crear un segundo distinto de Duplicar.
    /// </summary>
    private void NewProfile()
    {
        SelectedProfile = null;
        ProfileName = string.Empty;
        ProfileStatus = "Nuevo perfil: elige una voz y pulsa Guardar.";
    }

    private Task SaveProfileAsync()
    {
        var result = _profilePresentation.Save(SelectedProfile, ProfileName, SelectedVoiceOption,
            ReadingRate, ReadingVolume, ReadingPitch);
        if (result.Profile is null)
        {
            ProfileStatus = result.Status;
            return Task.CompletedTask;
        }

        LoadProfiles();
        SelectedProfile = Profiles.FirstOrDefault(p => p.Id == result.Profile.Id);
        ProfileStatus = result.Status;
        return Task.CompletedTask;
    }

    private Task DuplicateProfileAsync()
    {
        if (SelectedProfile is null) return Task.CompletedTask;

        var result = _profilePresentation.Duplicate(SelectedProfile.Id);
        if (!result.ReloadProfiles)
        {
            if (result.Status is not null)
                ProfileStatus = result.Status;
            return Task.CompletedTask;
        }

        LoadProfiles();
        if (result.Profile is not null)
        {
            SelectedProfile = Profiles.FirstOrDefault(p => p.Id == result.Profile.Id);
            ProfileStatus = result.Status!;
        }
        return Task.CompletedTask;
    }

    private Task DeleteProfileAsync()
    {
        if (SelectedProfile is null) return Task.CompletedTask;

        var result = _profilePresentation.Delete(SelectedProfile.Id, SelectedProfile.Name);
        if (!result.ReloadProfiles)
        {
            if (result.Status is not null)
                ProfileStatus = result.Status;
            return Task.CompletedTask;
        }

        ProfileStatus = result.Status!;
        LoadProfiles();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Aplica el perfil al motor y refleja en la interfaz lo realmente aplicado:
    /// voz del catálogo, velocidad, volumen y tono que usará la siguiente lectura.
    /// </summary>
    private async Task ApplyProfileAsync()
    {
        var profile = SelectedProfile;
        if (profile is null) return;

        // La actualización visual ocurre dentro de la misma compuerta que la
        // aplicación: así el selector no puede quedar por delante del motor.
        await _profilePresentation.ApplyAsync(profile, PlaybackActive, Voices,
            applyToUi: (match, applied) =>
            {
                // El perfil ya persistió voz y motor: no repetir la escritura.
                _suppressSelectionPersistence = true;
                try { SelectedVoiceOption = match; }
                finally { _suppressSelectionPersistence = false; }

                ReadingRate = applied.Rate;
                ReadingVolume = applied.Volume;
                ReadingPitch = applied.Pitch;
            },
            reportStatus: status => ProfileStatus = status, ct: _lifetimeCts.Token);
    }

    public double Progress
    {
        get => _progress;
        set
        {
            if (Set(ref _progress, value))
                OnPropertyChanged(nameof(ProgressText));
        }
    }

    /// <summary>Avance de la lectura como porcentaje, para la etiqueta del reproductor.</summary>
    public string ProgressText => $"{(int)Math.Round(Progress * 100)}%";

    /// <summary>Posición de audio del fragmento en curso (m·ss), si la salida la informa.</summary>
    public string PlaybackPositionText
    {
        get => _playbackPositionText;
        private set => Set(ref _playbackPositionText, value);
    }

    /// <summary>Duración del fragmento en curso (m·ss), si la salida la informa.</summary>
    public string PlaybackDurationText
    {
        get => _playbackDurationText;
        private set => Set(ref _playbackDurationText, value);
    }

    private static string FormatTime(TimeSpan time) =>
        time < TimeSpan.Zero ? "0:00" : $"{(int)time.TotalMinutes}:{time.Seconds:D2}";

    public string Status
    {
        get => _status;
        set => Set(ref _status, value);
    }

    public string CurrentText
    {
        get => _currentText;
        set
        {
            if (Set(ref _currentText, value))
                OnPropertyChanged(nameof(HasCurrentText));
        }
    }

    /// <summary>Oculta la línea del fragmento en curso cuando aún no suena ninguno.</summary>
    public bool HasCurrentText => !string.IsNullOrWhiteSpace(CurrentText);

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

    // Caché por versión del texto: los getters enlazados (cabecera, metadatos y
    // estadísticas) se leen en cada pulsación y antes recorrían el documento
    // entero cada uno (comparación, bytes UTF-8 y conteo de palabras).
    private string? _statsText;
    private string? _statsImportedText;
    private string? _statsImportedFileName;
    private int _statsWords;
    private int _statsBytes;
    private bool _statsImportedUnmodified;

    private void EnsureStats()
    {
        var text = Text;
        if (ReferenceEquals(text, _statsText) &&
            ReferenceEquals(_importedText, _statsImportedText) &&
            ReferenceEquals(_importedFileName, _statsImportedFileName))
            return;

        _statsText = text;
        _statsImportedText = _importedText;
        _statsImportedFileName = _importedFileName;
        _statsWords = CountWords(text);
        _statsImportedUnmodified = _importedFileName is not null &&
            string.Equals(text, _importedText, StringComparison.Ordinal);
        _statsBytes = _statsImportedUnmodified ? Encoding.UTF8.GetByteCount(text) : 0;
    }

    /// <summary>Texto del documento importado aún sin editar (mismo criterio que en PlayAsync).</summary>
    private bool IsImportedUnmodified
    {
        get
        {
            EnsureStats();
            return _statsImportedUnmodified;
        }
    }

    /// <summary>Nombre de la cabecera del editor: el archivo importado o el estado del texto libre.</summary>
    public string DocumentHeaderTitle => IsImportedUnmodified
        ? _importedFileName!
        : string.IsNullOrWhiteSpace(Text) ? "Pega tu texto o código" : "Texto sin guardar";

    /// <summary>Tamaño y tipo del documento importado; sin importar, el conteo de caracteres.</summary>
    public string DocumentHeaderMeta
    {
        get
        {
            EnsureStats();
            return _statsImportedUnmodified
                ? $"{FormatBytes(_statsBytes)} • {ImportedFormatLabel}"
                : CharacterCountText;
        }
    }

    private string ImportedFormatLabel => _importedFormat switch
    {
        "txt" or "md" or "markdown" or "log" => "Texto plano",
        "docx" => "Microsoft Word",
        "pdf" => "PDF",
        "epub" => "EPUB",
        "rtf" => "RTF",
        var other => _importedIsCode ? "Código fuente" : other.ToUpperInvariant(),
    };

    private static string FormatBytes(int bytes) =>
        bytes < 1024 ? $"{bytes} B" : $"{bytes / 1024d:0.0} KB";

    /// <summary>Estadística del pie del editor: palabras y caracteres reales del texto.</summary>
    public string DocumentStatsText
    {
        get
        {
            EnsureStats();
            var wordText = _statsWords == 1 ? "1 palabra" : $"{_statsWords:N0} palabras";
            return $"{wordText} • {Text.Length:N0} caracteres";
        }
    }

    private static int CountWords(string text)
    {
        var count = 0;
        var inWord = false;
        foreach (var ch in text.AsSpan())
        {
            if (char.IsWhiteSpace(ch))
                inWord = false;
            else if (!inWord)
            {
                inWord = true;
                count++;
            }
        }
        return count;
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

    /// <summary>Un solo botón: pausa durante la lectura, play/reanudar en el resto de estados.</summary>
    public string PlayButtonGlyph => _playbackPresentation.Glyph;

    public string PlayButtonLabel => _playbackPresentation.Label;

    /// <summary>
    /// Texto del botón principal del editor: la misma acción que el botón redondo
    /// del reproductor, con una etiqueta explícita para que se entienda sin iconos.
    /// </summary>
    public string PlayButtonText => _playbackPresentation.Text;

    /// <summary>Icono vectorial del botón de reproducción, coherente con su etiqueta accesible.</summary>
    public string PlayButtonIcon => _playbackPresentation.Icon;

    /// <summary>Carga el catálogo una sola vez; 'Actualizar' fuerza una nueva verificación.</summary>
    public async Task LoadVoicesAsync(bool forceRefresh = false)
    {
        var result = await _voicePresentation.LoadAsync(forceRefresh, _offlineOnly, ReportVoiceStatus,
            _lifetimeCts.Token);
        if (result.Outcome != VoiceLoadOutcome.Loaded)
            return;

        _suppressSelectionPersistence = true;
        VoiceOption? chosen;
        try
        {
            Voices.Clear();
            foreach (var option in result.Options)
                Voices.Add(option);

            SelectedVoiceOption = result.Chosen;
            chosen = SelectedVoiceOption;
            OnPropertyChanged(nameof(SelectedVoiceDetails));
        }
        finally
        {
            _suppressSelectionPersistence = false;
        }

        var applied = await _voicePresentation.ApplyRestoredAsync(chosen, _offlineOnly,
            result.PersistChosen, _lifetimeCts.Token);
        if (applied.Status is not null)
            VoiceStatus = applied.Status;
    }

    private void ReportVoiceStatus(string status) => VoiceStatus = status;

    /// <summary>
    /// Observa una tarea lanzada desde un setter. Al cerrar la aplicación con
    /// trabajo pendiente la tarea puede cancelarse (token de vida) o fallar y
    /// nadie la espera: sin observarla quedarían excepciones perdidas.
    /// </summary>
    private void FireAndForget(Func<Task> operation) => _ = ObserveAsync(operation);

    private async Task ObserveAsync(Func<Task> operation)
    {
        try
        {
            await operation();
        }
        catch (OperationCanceledException)
        {
            // Cierre de la aplicación o cambio descartado: no es un error.
        }
        catch (Exception ex)
        {
            _dispatch(() => Status = $"Error: {UserFacingErrors.Describe(ex)}");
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
        try
        {
            await _playbackPresentation.ToggleAsync(PlayAsync, _lifetimeCts.Token);
        }
        finally
        {
            RefreshPlaybackUi();
        }
    }

    private async Task PauseAsync()
    {
        try
        {
            await _playbackPresentation.PauseAsync(_lifetimeCts.Token);
        }
        finally
        {
            RefreshPlaybackUi();
        }
    }

    private void ClearText()
    {
        Text = string.Empty;
        Status = "Texto limpiado";
    }

    private async Task SkipAsync(int fragmentDelta)
    {
        try
        {
            await _playbackPresentation.SkipAsync(fragmentDelta, _lifetimeCts.Token);
        }
        finally
        {
            RefreshPlaybackUi();
        }
    }

    private async Task ResumeAsync()
    {
        try
        {
            await _playbackPresentation.ResumeAsync(_lifetimeCts.Token);
        }
        finally
        {
            RefreshPlaybackUi();
        }
    }

    private bool CanTogglePlayback() =>
        _playbackPresentation.CanToggle(!string.IsNullOrWhiteSpace(Text));

    private async Task StopAsync()
    {
        try
        {
            await _playbackPresentation.StopAsync(_lifetimeCts.Token);
        }
        finally
        {
            RefreshPlaybackUi();
        }
    }

    private void RefreshPlaybackUi()
    {
        _pauseCommand.ChangeCanExecute();
        _resumeCommand.ChangeCanExecute();
        _togglePlaybackCommand.ChangeCanExecute();
        _skipForwardCommand.ChangeCanExecute();
        _skipBackwardCommand.ChangeCanExecute();
        OnPropertyChanged(nameof(PlayButtonGlyph));
        OnPropertyChanged(nameof(PlayButtonLabel));
        OnPropertyChanged(nameof(PlayButtonText));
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
            SourceFileName: sourceFileName,
            ProgrammingLanguage: EffectiveProgrammingLanguage,
            ReadingVolume: ReadingVolume,
            ReadingPitch: ReadingPitch);
        var voiceId = SelectedVoiceOption?.VoiceId ?? _catalog.DefaultVoiceId;

        Status = "Preparando…";
        try
        {
            await _coordinator.PlayAsync(
                ReadingRequestFactory.Create(Text, preferences, voiceId), _lifetimeCts.Token);
        }
        finally
        {
            RefreshPlaybackUi();
        }
    }

    private async Task PasteAsync()
    {
        var result = await _documentImport.PasteAsync(_lifetimeCts.Token);
        if (result.Text is null)
            return;

        Text = result.Text;
        if (result.Status is not null)
            Status = result.Status;
    }

    private async Task ImportAsync()
    {
        ImportError = string.Empty;
        var result = await _documentImport.ImportAsync(_lifetimeCts.Token);
        if (result.Document is not { } document)
        {
            if (result.Error is not null)
            {
                ImportError = result.Error;
                Status = result.Error;
            }
            return;
        }

        ApplyImported(document);
    }

    /// <summary>Deja un documento importado en el editor y lo registra en el historial.</summary>
    private void ApplyImported(ImportedDocument document)
    {
        Text = document.Content;
        _importedText = document.Content;
        _importedFileName = document.Title;
        _importedFormat = document.Format.ToLowerInvariant();
        _importedIsCode = document.IsCode;
        // Text ya notificó la cabecera antes de fijar estos campos: repetirla.
        OnPropertyChanged(nameof(DocumentHeaderTitle));
        OnPropertyChanged(nameof(DocumentHeaderMeta));
        // El modo código se muestra según el documento, pero sin persistir:
        // importar un .txt no debe apagar para siempre el modo que el
        // usuario tenía activado (el setter de CodeModeEnabled guarda).
        _codeModeEnabled = document.IsCode;
        OnPropertyChanged(nameof(CodeModeEnabled));
        ImportError = string.Empty;
        Status = $"Importado: {document.Title}";
        RecordHistory(document);
    }

    private void OnSettingsSaveFailed(string message) => _dispatch(() => Status = message);

    /// <summary>
    /// Desuscribe de los eventos del catálogo y del reproductor y cancela las
    /// operaciones en vuelo. Es un singleton del contenedor, que lo libera al
    /// cerrar; un ViewModel que sobreviva a sus servicios (pruebas, recarga) no
    /// debe retenerlos. No libera los servicios inyectados ni los semáforos: los
    /// servicios son del contenedor y un cierre con operaciones pendientes no
    /// debe hacerlas fallar con <see cref="ObjectDisposedException"/>; la fuente
    /// de cancelación se cancela pero no se dispone (ver <see cref="_lifetimeCts"/>).
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _catalog.ErrorOccurred -= _catalogErrorHandler;
        _playback.StatusChanged -= _playbackStatusHandler;
        _playback.ErrorOccurred -= _playbackErrorHandler;
        _readerSettings.SaveFailed -= OnSettingsSaveFailed;
        // Primero desuscribir (arriba) y luego cancelar: lo que termine tras el
        // cierre no debe volver a tocar la pantalla.
        _lifetimeCts.Cancel();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        // Tras Dispose nadie debe recibir notificaciones (controles ya cerrados);
        // los campos siguen cambiando para que una lectura tardía sea coherente.
        if (Volatile.Read(ref _disposed) != 0)
            return;

        if (_isMainThread())
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            return;
        }

        // Red de seguridad: cualquier ruta que se olvide de marshalar no debe
        // tocar controles de plataforma desde un hilo secundario.
        _dispatch(() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name)));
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
