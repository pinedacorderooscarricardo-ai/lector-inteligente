using System.Diagnostics;
using Lector.Core.Abstractions;
using Lector.Shared.Enums;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.Core.Speech;

/// <summary>
/// Reproductor para motores que reproducen directamente cada fragmento (por ejemplo,
/// la API de voz de MAUI cuando no hay búfer de audio disponible). La pausa es
/// <em>diferida</em>: no cancela el fragmento en curso, sino que espera a que termine
/// antes de detenerse en el límite natural del fragmento. Así la reanudación nunca
/// reinicia una frase a mitad. Se mantiene como fallback documentado; el motor
/// preferido es <see cref="SpeechPlaybackEngine"/> con salida de audio real.
/// </summary>
public sealed partial class DirectSpeechPlaybackEngine : ISpeechPlaybackEngine
{

    private readonly ISpeechEngine _engine;
    private readonly ITextSegmenter _segmenter;
    private readonly ISpeechEngineCoordinator _coordinator;
    private readonly IDiagnosticsSink _diagnostics;
    private readonly object _sync = new();
    // UNA compuerta para Play y Stop: con dos, un Stop externo podía colarse
    // entre el arranque de Play y la asignación del worker, no ver nada que
    // detener y dejar sonando una lectura que el usuario acababa de parar.
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly PauseGate _pauseGate = new();
    // La misma máquina acotada por generación que usa el motor con búfer: evita
    // que un evento tardío (o un Resume concurrente con un Stop) publique Playing
    // después de Stopped/Failed.
    private readonly PlaybackStateMachine _states = new();

    // Identidad de la sesión vigente (CTS + reserva del motor, como en el motor
    // con búfer): liberar la sesión vieja solo toca lo suyo, nunca lo nuevo.
    private volatile PlaybackSessionHandle? _session;
    private Task? _worker;
    private readonly object _publishSync = new();
    // Generación de la sesión vigente; se escribe junto a _session bajo _sync y
    // se publica en cada PlaybackStatus (ver CurrentStatus/Publish).
    private long _generation;
    private long _pauseGateVersion;
    private int _disposed;
    // Petición y token del llamador de la sesión vigente (bajo _sync): el salto
    // los reutiliza para reanudar desde el fragmento destino con la misma voz.
    private PlaybackRequest? _activeRequest;
    private CancellationToken _activeCallerToken;
    private IReadOnlyList<TextSegment>? _activeSegments;
    private string _currentText = string.Empty;
    private int _currentFragment;
    private int _totalFragments;

    public DirectSpeechPlaybackEngine(ISpeechEngine engine, ITextSegmenter? segmenter = null,
        ISpeechEngineCoordinator? coordinator = null, IDiagnosticsSink? diagnostics = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _segmenter = segmenter ?? new LinguisticSegmenter();
        _coordinator = coordinator ?? new SpeechEngineCoordinator();
        _diagnostics = diagnostics ?? NullDiagnosticsSink.Instance;
    }

    public PlaybackState State => _states.State;

    public PlaybackStatus CurrentStatus
    {
        get
        {
            var state = _states.State;
            lock (_sync)
            {
                var (paragraph, paragraphs, start, length) =
                    PositionLocked(_currentFragment, _totalFragments);
                return new PlaybackStatus(state, _currentFragment, _totalFragments,
                    PlaybackProgress.Fraction(_currentFragment, _totalFragments),
                    _currentText, SessionGeneration: _generation,
                    CurrentParagraph: paragraph, TotalParagraphs: paragraphs,
                    FragmentStartIndex: start, FragmentLength: length);
            }
        }
    }

    public event EventHandler<PlaybackStatus>? StatusChanged;

    public event EventHandler<SpeechError>? ErrorOccurred;

    public async Task PlayAsync(PlaybackRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Sin este gate, dos llamadas concurrentes podían sobrescribir la sesión y
        // el worker: el primer worker quedaba sin token cancelable ni referencia.
        await _sessionGate.WaitAsync(ct).ConfigureAwait(false);
        try { await PlayCoreAsync(request, ct, 0).ConfigureAwait(false); }
        finally { _sessionGate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        Log(DiagnosticLevel.Debug, _states.Generation, "Motor liberado.");

        // El motor inyectado pertenece al composition root (contenedor MAUI o CLI):
        // el reproductor solo libera lo que creó él mismo.
        _sessionGate.Dispose();
    }
}
