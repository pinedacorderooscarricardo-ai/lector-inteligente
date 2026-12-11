using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text;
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
public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly ReadingCoordinator _coordinator;
    private readonly ISpeechPlaybackEngine _playback;
    private readonly IVoiceCatalog _catalog;
    private readonly IPreferencesStore _preferences;
    private readonly IDocumentImportService _documents;
    private readonly IVoiceProfileStore _profiles;
    private readonly Func<Task<string?>> _pasteText;
    private readonly Func<Task<string?>> _pickFile;
    private readonly Action<Action> _dispatch;
    private readonly Func<bool> _isMainThread;
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private readonly SemaphoreSlim _selectionGate = new(1, 1);
    // Se conservan los delegados para poder desuscribirse: el ViewModel es singleton
    // y un evento del catálogo o del reproductor no debe retenerlo tras su cierre.
    private readonly EventHandler<SpeechError> _catalogErrorHandler;
    private readonly EventHandler<PlaybackStatus> _playbackStatusHandler;
    private readonly EventHandler<SpeechError> _playbackErrorHandler;
    private int _disposed;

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
    private double _readingVolume = 1.0;
    private double _readingPitch = 1.0;
    private VoiceProfile? _selectedProfile;
    private string _profileName = string.Empty;
    private string _profileStatus = "Selecciona una voz y guarda tu primer perfil.";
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
    private string _importedFormat = "text";
    private bool _importedIsCode;
    private double _readerZoom = 1.0;

    public MainViewModel(ReadingCoordinator coordinator, ISpeechPlaybackEngine playback,
        IVoiceCatalog catalog, IPreferencesStore preferences, IDocumentImportService documents,
        IVoiceProfileStore profiles,
        Func<Task<string?>>? pasteText = null, Func<Task<string?>>? pickFile = null,
        Action<Action>? dispatch = null, Func<bool>? isMainThread = null)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _playback = playback ?? throw new ArgumentNullException(nameof(playback));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
        _documents = documents ?? throw new ArgumentNullException(nameof(documents));
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));

        // Los servicios de plataforma se pueden sustituir en pruebas; en producción se
        // usan las implementaciones de MAUI.
        _pasteText = pasteText ?? (() => Clipboard.Default.GetTextAsync());
        _pickFile = pickFile ?? PickFileAsync;
        _dispatch = dispatch ?? RunOnUiThread;
        _isMainThread = isMainThread ?? (() => MainThread.IsMainThread);

        // Las preferencias se recuperan al iniciar; los valores por defecto solo se
        // aplican la primera vez (símbolos interpretados, modo código desactivado).
        // Un fallo del almacén no debe impedir arrancar: se usan los valores por defecto.
        try { LoadPreferences(); }
        catch (Exception ex)
        {
            Status = $"No se pudieron cargar las preferencias: {UserFacingErrors.Describe(ex)}";
        }

        _catalogErrorHandler = (_, e) => _dispatch(() => Status = e.Message);
        _playbackStatusHandler = (_, s) => _dispatch(() =>
        {
            Status = PlaybackStatusFormatter.Compact(s);
            Progress = s.Fraction;
            CurrentText = s.CurrentText ?? string.Empty;
            RefreshPlaybackUi();
        });
        _playbackErrorHandler = (_, e) => _dispatch(() => Status = e.Message);

        _catalog.ErrorOccurred += _catalogErrorHandler;
        _playback.StatusChanged += _playbackStatusHandler;
        _playback.ErrorOccurred += _playbackErrorHandler;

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
        NewProfileCommand = new Command(NewProfile);
        SaveProfileCommand = new Command(async () => await SafeAsync(SaveProfileAsync));
        DuplicateProfileCommand = new Command(async () => await SafeAsync(DuplicateProfileAsync),
            () => SelectedProfile is not null);
        DeleteProfileCommand = new Command(async () => await SafeAsync(DeleteProfileAsync),
            () => SelectedProfile is not null);
        ApplyProfileCommand = new Command(async () => await SafeAsync(ApplyProfileAsync),
            () => SelectedProfile is not null);
        ZoomInCommand = new Command(() => ReaderZoom += 0.1);
        ZoomOutCommand = new Command(() => ReaderZoom -= 0.1);

        try { LoadProfiles(); }
        catch (Exception ex)
        {
            ProfileStatus = $"No se pudieron cargar los perfiles: {UserFacingErrors.Describe(ex)}";
        }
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
    public ICommand NewProfileCommand { get; }
    public ICommand SaveProfileCommand { get; }
    public ICommand DuplicateProfileCommand { get; }
    public ICommand DeleteProfileCommand { get; }
    public ICommand ApplyProfileCommand { get; }
    public ICommand ZoomInCommand { get; }
    public ICommand ZoomOutCommand { get; }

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
            OnPropertyChanged(nameof(OfflinePillText));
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
            var previous = _selectedVoiceOption;
            if (!Set(ref _selectedVoiceOption, value)) return;
            OnPropertyChanged(nameof(SelectedVoiceDetails));
            if (_suppressSelectionPersistence || value is null)
                return;
            _ = ApplyVoiceSelectionAsync(value, previous);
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

    /// <summary>¿Hay una lectura capturada (sonando o pausada) que un cambio de voz no debe tocar?</summary>
    private bool PlaybackActive() => IsPlaying
        || _playback.State is PlaybackState.Paused or PlaybackState.Stopping;

    private async Task ApplyVoiceSelectionAsync(VoiceOption option, VoiceOption? previous)
    {
        var gateTaken = false;
        try
        {
            await _selectionGate.WaitAsync();
            gateTaken = true;
            try
            {
                // Dos cambios rápidos en el Picker: solo se aplica el último.
                if (!ReferenceEquals(_selectedVoiceOption, option))
                    return;

                // La petición en curso capturó voz y parámetros al empezar:
                // cambiar el motor ahora solo surtiría efecto en fragmentos
                // sueltos (Windows re-selecciona por fragmento) y la UI mentiría.
                if (PlaybackActive())
                {
                    VoiceStatus = "Detén la lectura para cambiar la voz.";
                    RevertSelection(previous, option);
                    return;
                }

                await _catalog.SelectAvailableAsync(option.Availability, _offlineOnly, persist: true);
                VoiceStatus = $"Voz aplicada: {option.Label}";
            }
            finally
            {
                if (gateTaken) _selectionGate.Release();
            }
        }
        catch (Exception ex)
        {
            VoiceStatus = $"No se pudo aplicar la voz seleccionada: {UserFacingErrors.Describe(ex)}";
            RevertSelection(previous, option);
        }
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
            var clamped = double.IsFinite(value) ? Math.Clamp(value, 0.1, 5.0) : 1.0;
            if (!Set(ref _readingRate, clamped)) return;
            _ = PersistAsync("ReadingRate", clamped);
        }
    }

    /// <summary>Volumen de síntesis (0–1). Se aplica a la reproducción y a los perfiles.</summary>
    public double ReadingVolume
    {
        get => _readingVolume;
        set
        {
            var clamped = double.IsFinite(value) ? Math.Clamp(value, 0.0, 1.0) : 1.0;
            if (!Set(ref _readingVolume, clamped)) return;
            _ = PersistAsync("ReadingVolume", clamped);
        }
    }

    /// <summary>Tono de síntesis (0–2). Solo tiene efecto si el motor lo soporta.</summary>
    public double ReadingPitch
    {
        get => _readingPitch;
        set
        {
            var clamped = double.IsFinite(value) ? Math.Clamp(value, 0.0, 2.0) : 1.0;
            if (!Set(ref _readingPitch, clamped)) return;
            _ = PersistAsync("ReadingPitch", clamped);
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
            (DuplicateProfileCommand as Command)?.ChangeCanExecute();
            (DeleteProfileCommand as Command)?.ChangeCanExecute();
            (ApplyProfileCommand as Command)?.ChangeCanExecute();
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

    /// <summary>
    /// Recupera las preferencias con validación: un valor guardado puede ser JSON
    /// válido pero absurdo (99, -1, NaN) y llegar al motor para fallar al reproducir.
    /// </summary>
    private void LoadPreferences()
    {
        _codeModeEnabled = _preferences.Get<bool?>("CodeModeEnabled") ?? false;
        _symbolsEnabled = _preferences.Get<bool?>("SymbolsEnabled") ?? true;
        _readingRate = ClampPreference(_preferences.Get<double?>("ReadingRate"), 1.0, 0.1, 5.0);
        _readingVolume = ClampPreference(_preferences.Get<double?>("ReadingVolume"), 1.0, 0.0, 1.0);
        _readingPitch = ClampPreference(_preferences.Get<double?>("ReadingPitch"), 1.0, 0.0, 2.0);
        _offlineOnly = _preferences.Get<bool?>("OfflineVoicesOnly") ?? true;
        _readerZoom = Math.Round(ClampPreference(_preferences.Get<double?>("ReaderZoom"), 1.0, 0.8, 2.0) * 10) / 10;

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
    }

    /// <summary>Recorta al rango admitido; un valor no finito (NaN/∞) usa el de por defecto.</summary>
    private static double ClampPreference(double? value, double fallback, double min, double max) =>
        value is { } v && double.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;

    private void LoadProfiles()
    {
        Profiles.Clear();
        foreach (var profile in _profiles.GetProfiles())
            Profiles.Add(profile);

        var active = _profiles.GetActiveProfile();
        SelectedProfile = active ?? Profiles.FirstOrDefault();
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
        var voice = SelectedVoiceOption;
        if (voice is null)
        {
            ProfileStatus = "Selecciona una voz antes de guardar el perfil.";
            return Task.CompletedTask;
        }

        var name = string.IsNullOrWhiteSpace(ProfileName)
            ? $"Perfil {voice.Label}"
            : ProfileName.Trim();
        var profile = new VoiceProfile(
            SelectedProfile?.Id ?? Guid.NewGuid().ToString("N"),
            name,
            voice.VoiceId,
            voice.Availability.EngineId,
            ReadingRate,
            ReadingVolume,
            ReadingPitch);

        try
        {
            _profiles.SaveProfile(profile);
        }
        catch (Exception ex)
        {
            ProfileStatus = $"No se pudo guardar el perfil: {UserFacingErrors.Describe(ex)}";
            return Task.CompletedTask;
        }

        LoadProfiles();
        SelectedProfile = Profiles.FirstOrDefault(p => p.Id == profile.Id);
        ProfileStatus = $"Perfil guardado: {profile.Name}";
        return Task.CompletedTask;
    }

    private Task DuplicateProfileAsync()
    {
        if (SelectedProfile is null) return Task.CompletedTask;
        VoiceProfile? copy;
        try { copy = _profiles.DuplicateProfile(SelectedProfile.Id); }
        catch (Exception ex)
        {
            ProfileStatus = $"No se pudo duplicar el perfil: {UserFacingErrors.Describe(ex)}";
            return Task.CompletedTask;
        }

        LoadProfiles();
        if (copy is not null)
        {
            SelectedProfile = Profiles.FirstOrDefault(p => p.Id == copy.Id);
            ProfileStatus = $"Perfil duplicado: {copy.Name}";
        }
        return Task.CompletedTask;
    }

    private Task DeleteProfileAsync()
    {
        if (SelectedProfile is null) return Task.CompletedTask;
        var name = SelectedProfile.Name;
        bool deleted;
        try { deleted = _profiles.DeleteProfile(SelectedProfile.Id); }
        catch (Exception ex)
        {
            ProfileStatus = $"No se pudo eliminar el perfil: {UserFacingErrors.Describe(ex)}";
            return Task.CompletedTask;
        }

        ProfileStatus = deleted ? $"Perfil eliminado: {name}" : "El perfil ya no existía.";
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

        // Misma compuerta que la selección manual: sin ella, un cambio rápido
        // de voz y un Apply podían persistirse en orden inverso al invocado y
        // el perfil quedaba desactivado en silencio.
        await _selectionGate.WaitAsync();
        try
        {
            if (PlaybackActive())
            {
                ProfileStatus = "Detén la lectura para aplicar un perfil: la petición en curso conserva su voz y parámetros.";
                return;
            }

            try
            {
                await _profiles.ApplyProfileAsync(profile);
            }
            catch (Exception ex)
            {
                ProfileStatus = $"No se pudo aplicar el perfil: {UserFacingErrors.Describe(ex)}";
                return;
            }

            // La identidad es motor+voz, no solo el id de la voz. Si no está en
            // la lista (p. ej. filtrada por «solo locales»), la selección se
            // limpia: PlayAsync usará la voz persistida por el perfil, no una
            // anterior que el selector conservara en silencio.
            var match = Voices.FirstOrDefault(v =>
                string.Equals(v.VoiceId, profile.VoiceId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(v.Availability.EngineId, profile.EngineId, StringComparison.OrdinalIgnoreCase));

            // El perfil ya persistió voz y motor: no repetir la escritura.
            _suppressSelectionPersistence = true;
            try { SelectedVoiceOption = match; }
            finally { _suppressSelectionPersistence = false; }

            ReadingRate = profile.Rate;
            ReadingVolume = profile.Volume;
            ReadingPitch = profile.Pitch;
            ProfileStatus = $"Perfil aplicado: {profile.Name}";
        }
        finally
        {
            _selectionGate.Release();
        }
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

    /// <summary>Texto del documento importado aún sin editar (mismo criterio que en PlayAsync).</summary>
    private bool IsImportedUnmodified => _importedFileName is not null
        && string.Equals(Text, _importedText, StringComparison.Ordinal);

    /// <summary>Nombre de la cabecera del editor: el archivo importado o el estado del texto libre.</summary>
    public string DocumentHeaderTitle => IsImportedUnmodified
        ? _importedFileName!
        : string.IsNullOrWhiteSpace(Text) ? "Pega tu texto o código" : "Texto sin guardar";

    /// <summary>Tamaño y tipo del documento importado; sin importar, el conteo de caracteres.</summary>
    public string DocumentHeaderMeta => IsImportedUnmodified
        ? $"{FormatBytes(Encoding.UTF8.GetByteCount(Text))} • {ImportedFormatLabel}"
        : CharacterCountText;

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
            var words = CountWords(Text);
            var wordText = words == 1 ? "1 palabra" : $"{words:N0} palabras";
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
            var clamped = double.IsFinite(value) ? Math.Clamp(value, 0.8, 2.0) : 1.0;
            clamped = Math.Round(clamped * 10) / 10;
            if (!Set(ref _readerZoom, clamped)) return;
            OnPropertyChanged(nameof(ReaderFontSize));
            OnPropertyChanged(nameof(ReaderZoomText));
            _ = PersistAsync("ReaderZoom", clamped);
        }
    }

    /// <summary>Tamaño de fuente efectivo del editor: 16 sp al 100 %.</summary>
    public double ReaderFontSize => 16 * ReaderZoom;

    public string ReaderZoomText => $"{(int)Math.Round(ReaderZoom * 100)}%";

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

        var gateTaken = false;
        try
        {
            await _loadGate.WaitAsync();
            gateTaken = true;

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

            // La lectura pudo empezar mientras el catálogo (y sus pruebas de
            // síntesis) estaba en curso: en ese caso no se toca la selección
            // ni la lista a mitad de reproducción.
            if (PlaybackActive())
            {
                VoiceStatus = "Detén la lectura para actualizar las voces.";
                return;
            }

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
                var persistedEngine = _catalog.DefaultEngineId;
                restored = persisted is null
                    ? null
                    : options.FirstOrDefault(v =>
                        string.Equals(v.VoiceId, persisted, StringComparison.OrdinalIgnoreCase) &&
                        (persistedEngine is null ||
                         string.Equals(v.Availability.EngineId, persistedEngine, StringComparison.OrdinalIgnoreCase)))
                    // Motor persistido obsoleto: se conserva el rescate por voz.
                    ?? options.FirstOrDefault(v =>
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

            await ApplyRestoredVoiceAsync(restored).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            VoiceStatus = $"No se pudieron enumerar las voces: {UserFacingErrors.Describe(ex)}";
        }
        finally
        {
            if (gateTaken) _loadGate.Release();
        }
    }

    /// <summary>
    /// Deja aplicada en el motor la voz que muestra el selector al arrancar:
    /// sin esto, `CurrentVoiceId` quedaba en la voz del sistema hasta la
    /// primera síntesis aunque la restaurada fuera otra. Si la guardada hubo
    /// que reconciliarla (desinstalada o filtrada), la alternativa propuesta
    /// pasa a ser la persistida —antes el almacén seguía apuntando a la voz
    /// desaparecida y cada arranque repetía el aviso—. Si la restaurada venía
    /// de un perfil activo, `persist: false` conserva ese perfil activo.
    /// </summary>
    private async Task ApplyRestoredVoiceAsync(VoiceOption? restored)
    {
        var chosen = SelectedVoiceOption;
        if (chosen is null || PlaybackActive())
            return;

        try
        {
            await _catalog.SelectAvailableAsync(chosen.Availability, _offlineOnly,
                persist: _voiceWasReconciled && restored is null).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            VoiceStatus = $"No se pudo aplicar la voz seleccionada: {UserFacingErrors.Describe(ex)}";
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
            SourceFileName: sourceFileName,
            ReadingVolume: ReadingVolume,
            ReadingPitch: ReadingPitch);
        var voiceId = SelectedVoiceOption?.VoiceId ?? _catalog.DefaultVoiceId;

        Status = "Preparando…";
        await _coordinator.PlayAsync(ReadingRequestFactory.Create(Text, preferences, voiceId));
    }

    // Tope del pegado manual: el portapapeles puede contener MBs que el Editor
    // debe componer antes de sonar. Los documentos importados no pasan por aquí
    // (ya tienen sus propios límites en el importador).
    private const int MaxPastedLength = 5_000_000;

    private async Task PasteAsync()
    {
        var text = await _pasteText();
        if (string.IsNullOrWhiteSpace(text))
            return;

        if (text.Length > MaxPastedLength)
        {
            Text = text[..MaxPastedLength];
            Status = $"El texto pegado supera los {MaxPastedLength:N0} caracteres y se ha recortado.";
        }
        else
        {
            Text = text;
        }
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
        }
        catch (Exception ex)
        {
            ImportError = $"No se pudo importar: {UserFacingErrors.Describe(ex)}";
            Status = ImportError;
        }
    }

    /// <summary>
    /// Desuscribe de los eventos del catálogo y del reproductor. Es un singleton del
    /// contenedor, que lo libera al cerrar; un ViewModel que sobreviva a sus servicios
    /// (pruebas, recarga) no debe retenerlos. No libera los servicios inyectados ni los
    /// semáforos: los servicios son del contenedor y un cierre con operaciones pendientes
    /// no debe hacerlas fallar con <see cref="ObjectDisposedException"/>.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _catalog.ErrorOccurred -= _catalogErrorHandler;
        _playback.StatusChanged -= _playbackStatusHandler;
        _playback.ErrorOccurred -= _playbackErrorHandler;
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
