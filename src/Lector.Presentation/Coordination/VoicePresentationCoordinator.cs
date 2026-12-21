using Lector.Core.Abstractions;
using Lector.Shared.Enums;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.Presentation.Coordination;

public enum VoiceLoadOutcome
{
    /// <summary>Ya estaba cargado y no se pidió refresco: no se tocó nada.</summary>
    Skipped,
    /// <summary>Había una lectura activa: se rechazó con explicación.</summary>
    Blocked,
    /// <summary>El catálogo falló; el mensaje ya se reportó.</summary>
    Failed,
    Loaded
}

public enum VoiceSelectionOutcome
{
    /// <summary>Otra selección más reciente ganó la compuerta: no hay nada que revertir.</summary>
    Superseded,
    Applied,
    RejectedWhilePlaying,
    Failed
}

public enum VoiceApplyOutcome
{
    NotNeeded,
    Applied,
    RejectedWhilePlaying,
    Failed
}

public sealed record VoiceSelectionResult(VoiceSelectionOutcome Outcome, string? Status);

public sealed record VoiceApplyResult(VoiceApplyOutcome Outcome, string? Status);

/// <summary>Datos de una carga de catálogo ya filtrada y reconciliada.</summary>
public sealed class VoiceLoadResult
{
    public VoiceLoadOutcome Outcome { get; private init; }
    public IReadOnlyList<VoiceOption> Options { get; private init; } = Array.Empty<VoiceOption>();
    public VoiceOption? Chosen { get; private init; }
    public bool PersistChosen { get; private init; }

    public static VoiceLoadResult Skipped() => new() { Outcome = VoiceLoadOutcome.Skipped };

    public static VoiceLoadResult Blocked() => new() { Outcome = VoiceLoadOutcome.Blocked };

    public static VoiceLoadResult Failed() => new() { Outcome = VoiceLoadOutcome.Failed };

    public static VoiceLoadResult Loaded(IReadOnlyList<VoiceOption> options, VoiceOption? chosen,
        bool persistChosen) => new()
    {
        Outcome = VoiceLoadOutcome.Loaded,
        Options = options,
        Chosen = chosen,
        PersistChosen = persistChosen
    };
}

/// <summary>
/// Carga el catálogo con una sola consulta concurrente, filtra por modo offline,
/// reconcilia la voz guardada y aplica la voz restaurada. También arbitra los
/// cambios de selección para que dos elecciones rápidas no se pisen.
/// </summary>
public sealed class VoicePresentationCoordinator
{
    private readonly IVoiceCatalog _catalog;
    private readonly ISpeechPlaybackEngine _playback;
    // Compuertas sin Dispose a propósito: solo se usan con WaitAsync y estos
    // coordinadores viven lo mismo que el ViewModel singleton; liberar una
    // compuerta con operaciones en vuelo las haría fallar con ObjectDisposed.
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private readonly SemaphoreSlim _selectionGate = new(1, 1);
    private volatile bool _voicesLoaded;
    private bool _voiceWasReconciled;
    private int _completedLoads;
    private volatile bool _completedLoadOfflineOnly;

    public VoicePresentationCoordinator(IVoiceCatalog catalog, ISpeechPlaybackEngine playback)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _playback = playback ?? throw new ArgumentNullException(nameof(playback));
    }

    /// <summary>
    /// Compuerta compartida con la aplicación de perfiles: voz manual y perfil no
    /// pueden persistirse en orden distinto al aplicado.
    /// </summary>
    internal SemaphoreSlim SelectionGate => _selectionGate;

    /// <summary>El filtro «solo locales» cambió: la próxima carga debe rehacerse.</summary>
    public void MarkVoicesDirty() => _voicesLoaded = false;

    // El criterio de estados vive en PlaybackPresentationCoordinator: aquí solo
    // se consulta, para que «sonando» signifique lo mismo en toda la pantalla.
    private bool PlaybackActive() => PlaybackPresentationCoordinator.IsActiveState(_playback.State);

    /// <summary>
    /// Verifica y enumera las voces. El estado visible se reporta mediante
    /// <paramref name="reportStatus"/> para conservar los mensajes exactos de la UI
    /// (incluido «Verificando voces…» mientras la consulta está en curso).
    /// </summary>
    public async Task<VoiceLoadResult> LoadAsync(bool forceRefresh, bool offlineOnly,
        Action<string> reportStatus, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(reportStatus);

        // El filtro también forma parte de lo cacheado: con otro «solo locales»
        // el resultado anterior no sirve aunque el catálogo ya esté cargado.
        if (_voicesLoaded && !forceRefresh && _completedLoadOfflineOnly == offlineOnly)
            return VoiceLoadResult.Skipped();

        // Si otra carga termina mientras esta espera la compuerta, su resultado
        // sirve también para esta llamada (aunque pidiera refresco y con el mismo
        // filtro): la consulta ya es nueva y duplicarla solo gastaría síntesis de
        // verificación. Con otro filtro «solo locales» no sirve: se repite.
        var completedAtEntry = Volatile.Read(ref _completedLoads);
        var gateTaken = false;
        try
        {
            await _loadGate.WaitAsync(ct);
            gateTaken = true;

            if (_voicesLoaded && !forceRefresh && _completedLoadOfflineOnly == offlineOnly)
                return VoiceLoadResult.Skipped();

            if (Volatile.Read(ref _completedLoads) != completedAtEntry
                && _completedLoadOfflineOnly == offlineOnly)
                return VoiceLoadResult.Skipped();

            // La verificación prueba cada voz sintetizando audio y cambiando la voz
            // del motor: hacerlo con una lectura viva (incluido Initializing) la
            // interrumpiría.
            if (PlaybackActive())
            {
                reportStatus("Detén la lectura para actualizar las voces.");
                return VoiceLoadResult.Blocked();
            }

            var status = "Verificando voces…";
            reportStatus(status);
            _voiceWasReconciled = false;
            if (forceRefresh)
                _catalog.InvalidateVerification();

            var available = await _catalog.GetVoicesAsync(ct);

            // La lectura pudo empezar mientras el catálogo (y sus pruebas de
            // síntesis) estaba en curso: en ese caso no se toca la selección
            // ni la lista a mitad de reproducción.
            if (PlaybackActive())
            {
                reportStatus("Detén la lectura para actualizar las voces.");
                return VoiceLoadResult.Blocked();
            }

            var options = available
                .Where(v => !offlineOnly || v.IsAvailableOffline)
                .Select(v => new VoiceOption(VoicePresentation.KeyOf(v),
                    VoicePresentation.LabelOf(v), v))
                .OrderBy(v => v.Label, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();

            var persisted = _catalog.DefaultVoiceId;
            var persistedEngine = _catalog.DefaultEngineId;
            var restored = persisted is null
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
                status = ReconcileMissingVoice(available, persisted, offlineOnly) ?? status;

            // El filtro se publica antes que la marca de «cargado»: un lector
            // nunca debe ver «cargado» con un filtro de una carga anterior.
            _completedLoadOfflineOnly = offlineOnly;
            _voicesLoaded = true;
            Volatile.Write(ref _completedLoads, Volatile.Read(ref _completedLoads) + 1);
            reportStatus(VoicePresentation.BuildStatus(available, options, restored is not null,
                status, _voiceWasReconciled));

            // La alternativa reconciliada se persiste para no repetir el aviso en
            // cada arranque; una voz restaurada de un perfil activo no se reescribe.
            var chosen = restored ?? options.FirstOrDefault();
            return VoiceLoadResult.Loaded(options, chosen,
                persistChosen: _voiceWasReconciled && restored is null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            reportStatus($"No se pudieron enumerar las voces: {UserFacingErrors.Describe(ex)}");
            return VoiceLoadResult.Failed();
        }
        finally
        {
            if (gateTaken) _loadGate.Release();
        }
    }

    private string? ReconcileMissingVoice(IReadOnlyList<VoiceAvailability> available,
        string persisted, bool offlineOnly)
    {
        var known = available.FirstOrDefault(v =>
            string.Equals(v.Voice.Id, persisted, StringComparison.OrdinalIgnoreCase));

        _voiceWasReconciled = true;
        if (known is null)
        {
            _catalog.ClearDefaultVoice();
            return "La voz guardada ya no está instalada. Se propone una alternativa.";
        }

        return !known.IsAvailableOffline && offlineOnly
            ? "La voz guardada no funciona sin conexión. Se propone una alternativa local."
            : null;
    }

    /// <summary>
    /// Deja aplicada en el motor la voz que muestra el selector al arrancar. Si la
    /// voz no se puede aplicar, el selector ya muestra la elegida y se informa del
    /// fallo sin romper el arranque.
    /// </summary>
    public async Task<VoiceApplyResult> ApplyRestoredAsync(VoiceOption? chosen, bool offlineOnly,
        bool persist, CancellationToken ct = default)
    {
        if (chosen is null || PlaybackActive())
            return new VoiceApplyResult(VoiceApplyOutcome.NotNeeded, null);

        try
        {
            await _catalog.SelectAvailableAsync(chosen.Availability, offlineOnly, persist, ct);
            return new VoiceApplyResult(VoiceApplyOutcome.Applied, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SpeechEngineBusyException)
        {
            return new VoiceApplyResult(VoiceApplyOutcome.RejectedWhilePlaying,
                "Detén la lectura para cambiar la voz.");
        }
        catch (Exception ex)
        {
            return new VoiceApplyResult(VoiceApplyOutcome.Failed,
                $"No se pudo aplicar la voz seleccionada: {UserFacingErrors.Describe(ex)}");
        }
    }

    /// <summary>
    /// Aplica una selección manual. La compuerta, el estado visible y la reversión
    /// ocurren en el mismo orden que en el flujo original: el estado de éxito se
    /// escribe antes de soltar la compuerta para que una selección anterior que
    /// termina tarde no pise el resultado de la última.
    /// </summary>
    public async Task<VoiceSelectionResult> SelectAsync(VoiceOption option, bool offlineOnly,
        Func<bool> isCurrentSelection, Func<bool> playbackActive,
        Action<string> reportStatus, Action revertSelection, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(option);
        ArgumentNullException.ThrowIfNull(isCurrentSelection);
        ArgumentNullException.ThrowIfNull(playbackActive);
        ArgumentNullException.ThrowIfNull(reportStatus);
        ArgumentNullException.ThrowIfNull(revertSelection);

        var gateTaken = false;
        try
        {
            await _selectionGate.WaitAsync(ct);
            gateTaken = true;
            try
            {
                // Dos cambios rápidos en el Picker: solo se aplica el último.
                if (!isCurrentSelection())
                    return new VoiceSelectionResult(VoiceSelectionOutcome.Superseded, null);

                // La petición en curso capturó voz y parámetros al empezar:
                // cambiar el motor ahora solo surtiría efecto en fragmentos
                // sueltos y la UI mentiría.
                if (playbackActive())
                {
                    const string busy = "Detén la lectura para cambiar la voz.";
                    reportStatus(busy);
                    revertSelection();
                    return new VoiceSelectionResult(VoiceSelectionOutcome.RejectedWhilePlaying, busy);
                }

                await _catalog.SelectAvailableAsync(option.Availability, offlineOnly, persist: true, ct);

                // Mientras se aplicaba pudo llegar una selección más nueva: esta
                // ya no es la elegida y no debe anunciar un éxito obsoleto (la
                // siguiente en la compuerta aplicará y anunciará la suya).
                if (!isCurrentSelection())
                    return new VoiceSelectionResult(VoiceSelectionOutcome.Superseded, null);

                var applied = $"Voz aplicada: {option.Label}";
                reportStatus(applied);
                return new VoiceSelectionResult(VoiceSelectionOutcome.Applied, applied);
            }
            finally
            {
                if (gateTaken) _selectionGate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SpeechEngineBusyException)
        {
            // La lectura pudo empezar entre la comprobación de la interfaz y la
            // reserva del coordinador: se aplica la misma política visible.
            const string busy = "Detén la lectura para cambiar la voz.";
            reportStatus(busy);
            revertSelection();
            return new VoiceSelectionResult(VoiceSelectionOutcome.RejectedWhilePlaying, busy);
        }
        catch (Exception ex)
        {
            var message = $"No se pudo aplicar la voz seleccionada: {UserFacingErrors.Describe(ex)}";
            reportStatus(message);
            revertSelection();
            return new VoiceSelectionResult(VoiceSelectionOutcome.Failed, message);
        }
    }
}
