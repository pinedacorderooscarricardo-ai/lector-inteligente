using System.Diagnostics;
using System.Threading.Channels;
using Lector.Core.Abstractions;
using Lector.Core.Audio;
using Lector.Shared.Enums;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.Core.Speech;

/// <summary>
/// Reproductor continuo basado en un único productor (síntesis) y un único consumidor
/// (salida de audio) comunicados por un canal acotado. Nunca compiten varios procesos
/// por el dispositivo, la pregeneración se limita con la capacidad del canal y con un
/// objetivo adaptativo, los streams se liberan siempre y la detención es totalmente
/// asíncrona. Una generación impide que eventos de una lectura anterior alteren la
/// lectura vigente.
/// </summary>
public sealed partial class SpeechPlaybackEngine : ISpeechPlaybackEngine, IPlaybackMetricsProvider
{

    private const int MaxSynthesisRetries = 2;

    private readonly ISpeechEngine _engine;
    private readonly IAudioOutput _output;
    private readonly ITextSegmenter _segmenter;
    private readonly ISpeechEngineCoordinator _coordinator;
    private readonly object _sync = new();
    private readonly PlaybackCursor _cursor = new();
    private readonly PlaybackMetricsRecorder _metrics = new();
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly PlaybackStateMachine _states = new();
    private readonly AdaptivePrefetchController _prefetch = new(2, 1, 8);
    private readonly PauseGate _pauseGate = new();

    // Identidad de la sesión vigente: posee su CTS enlazado y la reserva del
    // sintetizador durante toda la lectura (mientras dure, el catálogo de voces
    // no puede enumerar, probar ni cambiar la voz del motor). El intercambio es
    // atómico y la liberación exactamente una vez vive en el handle, no repartida
    // entre Play/Stop/finally: una sesión antigua que termina tarde solo puede
    // liberar lo suyo (ver PlaybackSessionHandle).
    private volatile PlaybackSessionHandle? _session;
    private Task? _worker;
    // Worker que no terminó dentro del plazo de parada: se retiene para no
    // solapar dos sesiones sobre el mismo sintetizador y se rechazan lecturas
    // nuevas hasta que termine.
    private Task? _abandonedWorker;
    private TimeSpan _workerStopTimeout = TimeSpan.FromSeconds(15);
    private long _generation;
    private volatile bool _producerCompleted;
    private int _played;
    // Fragmentos que deben sonar para declarar Completed: en un reinicio por
    // salto (SkipAsync) la sesión arranca a mitad y solo cuentan los restantes.
    private int _expectedPlayed;
    // Petición y token del llamador de la sesión vigente (bajo _sync): el salto
    // los reutiliza para reanudar desde el fragmento destino con la misma voz.
    private PlaybackRequest? _activeRequest;
    private CancellationToken _activeCallerToken;
    // Segmentación de la sesión vigente (bajo _sync): el salto por párrafo resuelve
    // el destino sobre los mismos fragmentos que está reproduciendo.
    private IReadOnlyList<TextSegment>? _activeSegments;
    private bool _playbackFailed;
    private readonly SynthesisRetry _synthesisRetry;
    private readonly IDiagnosticsSink _diagnostics;

    public SpeechPlaybackEngine(ISpeechEngine engine, IAudioOutput output, ITextSegmenter? segmenter = null,
        ISpeechEngineCoordinator? coordinator = null, IDiagnosticsSink? diagnostics = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _output = output ?? throw new ArgumentNullException(nameof(output));
        _segmenter = segmenter ?? new LinguisticSegmenter();
        _coordinator = coordinator ?? new SpeechEngineCoordinator();
        _diagnostics = diagnostics ?? NullDiagnosticsSink.Instance;
        _synthesisRetry = new SynthesisRetry(_engine, MaxSynthesisRetries,
            error => ReportError(error));
    }

    public PlaybackState State => _states.State;

    public PlaybackMetrics CurrentMetrics => _metrics.Snapshot();

    public PlaybackStatus CurrentStatus
    {
        get
        {
            var state = _states.State;
            var (position, duration) = OutputPosition(state);
            var cursor = _cursor.Take();
            return new PlaybackStatus(state, cursor.Current, cursor.Total,
                PlaybackProgress.Fraction(cursor.Current, cursor.Total),
                cursor.Text, null, position, duration,
                Interlocked.Read(ref _generation),
                cursor.ParagraphIndex, cursor.TotalParagraphs,
                cursor.StartIndex, cursor.Length);
        }
    }

    public event EventHandler<PlaybackStatus>? StatusChanged;

    public event EventHandler<SpeechError>? ErrorOccurred;

    /// <summary>
    /// Plazo máximo de espera al worker al detener. Las pruebas lo acortan; en
    /// producción es holgado para no cortar una detención normal.
    /// </summary>
    internal TimeSpan WorkerStopTimeout
    {
        get => _workerStopTimeout;
        set => _workerStopTimeout = value;
    }

    public async Task PlayAsync(PlaybackRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        await _sessionGate.WaitAsync(ct).ConfigureAwait(false);
        try { await PlayCoreAsync(request, ct, 0).ConfigureAwait(false); }
        finally { _sessionGate.Release(); }
    }

    private int _disposed;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        await StopAsync(CancellationToken.None).ConfigureAwait(false);

        // En el cierre no se puede abandonar al worker: la raíz de composición
        // libera la salida y el sintetizador justo después y podría seguirlos
        // usando. Si la parada lo dejó en cuarentena, se espera aquí sin plazo
        // (el proceso está terminando).
        Task? abandoned;
        lock (_sync)
            abandoned = _abandonedWorker;
        if (abandoned is not null)
        {
            try { await abandoned.ConfigureAwait(false); }
            catch { /* el pipeline ya reportó el fallo */ }
        }

        Log(DiagnosticLevel.Debug, Interlocked.Read(ref _generation), "Motor liberado.");

        // El motor de voz y la salida de audio se inyectan: pertenecen al composition
        // root que los creó (el contenedor de MAUI o Program en la CLI) y ese único
        // dueño es quien los libera. Liberarlos aquí los dejaría doblemente liberados
        // cuando el contenedor cierre sus singletons.
        _sessionGate.Dispose();
    }
}
