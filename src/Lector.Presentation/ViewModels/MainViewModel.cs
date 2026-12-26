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
public sealed partial class MainViewModel : INotifyPropertyChanged, IDisposable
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
