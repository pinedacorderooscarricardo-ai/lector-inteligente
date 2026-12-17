using Lector.Shared.Enums;
using Lector.Shared.Models;

namespace Lector.Core.Abstractions;

/// <summary>Contrato independiente de plataforma para sintetizar voz.</summary>
/// <remarks>Las implementaciones pueden sustituirse sin tocar TextProcessor ni CodeReadingEngine.</remarks>
public interface ISpeechEngine : IAsyncDisposable
{
    string Id { get; }
    string DisplayName { get; }

    /// <summary>Plataforma real declarada por el motor (por ejemplo, "Android" o "Windows").</summary>
    string Platform { get; }

    /// <summary>
    /// Indica si el motor depende de la red para sintetizar. No sustituye a la
    /// verificación real de cada voz: una voz solo se considera local tras una
    /// síntesis de prueba correcta (FASE 1).
    /// </summary>
    bool RequiresInternet { get; }

    /// <summary>Voz actualmente aplicada al motor; se usa para restaurarla tras una prueba.</summary>
    string? CurrentVoiceId { get; }

    Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default);
    Task SelectVoiceAsync(string voiceId, CancellationToken ct = default);

    /// <summary>
    /// Longitud máxima (en caracteres) que el proveedor acepta en una sola
    /// síntesis. Los motores de reproducción segmentan el texto en
    /// <c>min(MaxFragmentLength, MaxUtteranceLength)</c>, siempre en límites de
    /// palabra. El valor por defecto no impone límite adicional: las
    /// implementaciones que conozcan el límite real de su proveedor deben
    /// declararlo aquí en lugar de fallar o truncar al sintetizar.
    /// </summary>
    int MaxUtteranceLength => int.MaxValue;

    /// <summary>Genera audio para un fragmento. Se usa para la reproducción continua.</summary>
    /// <remarks>
    /// Contrato de cancelación: <paramref name="ct"/> debe ser honrado también sobre
    /// la síntesis nativa —cancelar el token debe abortar el trabajo del proveedor,
    /// no esperar a que termine para descartar el resultado— y la cancelación se
    /// propaga como <see cref="OperationCanceledException"/>, nunca como éxito ni
    /// como error recuperable. Los motores de reproducción cancelan la sesión al
    /// detener o al cambiar de sesión y dependen de que la síntesis en curso se
    /// libere pronto.
    /// </remarks>
    Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default);

    /// <summary>Reproduce directamente un fragmento corto (usado por adaptadores nativos).</summary>
    Task SpeakAsync(SpeechRequest request, CancellationToken ct = default);

    void SetRate(double rate);
    void SetVolume(double volume);
    void SetPitch(double pitch);

    /// <summary>
    /// Detiene cualquier síntesis o locución en curso. Debe ser idempotente y
    /// seguro de llamar repetidamente, en orden cualquiera frente a
    /// <see cref="SynthesizeAsync"/>/<see cref="SpeakAsync"/> (incluido antes de
    /// la primera llamada y tras liberar fuentes internas): el coordinador lo
    /// invoca como limpieza sin poseer el ciclo de vida del motor.
    /// </summary>
    void Stop();

    event EventHandler<SpeechProgress>? ProgressChanged;
    event EventHandler<SpeechError>? ErrorOccurred;
}

/// <summary>
/// Capacidad opcional de un motor para capturar y restaurar su configuración de síntesis.
/// La usa <c>VoiceManager</c> alrededor de la prueba offline: verificar una voz no debe
/// cambiar la voz, velocidad, tono ni volumen que el usuario estaba usando.
/// No es obligatoria; los motores que no la implementan conservan el contrato anterior.
/// </summary>
public interface ISpeechEngineStateKeeper
{
    SpeechEngineState CaptureState();

    Task RestoreStateAsync(SpeechEngineState state, CancellationToken ct = default);
}

/// <summary>Configuración observable de un motor antes de una operación temporal.</summary>
public sealed record SpeechEngineState(
    string? VoiceId,
    double Rate,
    double Volume,
    double Pitch);

/// <summary>Reproductor continuo con cola, pregeneración y sincronización de texto.</summary>
public interface ISpeechPlaybackEngine : IAsyncDisposable
{
    PlaybackState State { get; }
    PlaybackStatus CurrentStatus { get; }

    Task PlayAsync(PlaybackRequest request, CancellationToken ct = default);
    Task PauseAsync(CancellationToken ct = default);
    Task ResumeAsync(CancellationToken ct = default);
    Task StopAsync(CancellationToken ct = default);

    /// <summary>
    /// Salta <paramref name="fragmentDelta"/> fragmentos desde el actual (positivo:
    /// hacia adelante; negativo: hacia atrás), conservando voz y parámetros de la
    /// sesión, y continúa la lectura desde el fragmento destino. El destino se
    /// recorta al rango válido <c>[0, totalFragmentos - 1]</c>: un salto anterior al
    /// primer fragmento se detiene en el primero y uno posterior al último se detiene
    /// en el último (la aritmética usa enteros anchos para que deltas extremos como
    /// <see cref="int.MaxValue"/> no desborden). No tiene efecto si no hay sesión
    /// activa o si la sesión ya terminó, si <paramref name="fragmentDelta"/> es cero,
    /// o si el destino recortado coincide con el fragmento actual. Las solicitudes
    /// concurrentes se serializan: la última solicitud válida que llega a la compuerta
    /// de sesión determina el destino final y las anteriores no reactivan su sesión.
    /// Es un método por defecto (sin efecto) para no romper implementaciones
    /// existentes: los motores reales lo sobrescriben.
    /// </summary>
    Task SkipAsync(int fragmentDelta, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>
    /// Salta <paramref name="paragraphDelta"/> párrafos desde el fragmento vigente
    /// (positivo: hacia adelante; negativo: hacia atrás) y continúa desde el primer
    /// fragmento del párrafo destino. Hacia adelante, si no existe un párrafo
    /// posterior, no tiene efecto. Hacia atrás, si el fragmento vigente no es el
    /// primero de su párrafo, primero se coloca en el inicio de ese párrafo y los
    /// pasos restantes retroceden párrafos completos (con tope en el primero del
    /// documento). Los párrafos vacíos no son destinos y los saltos que exceden el
    /// documento se recortan sin producir índices fuera de rango. Si el segmentador
    /// no aporta metadatos de párrafo, cada fragmento actúa como un párrafo. No tiene
    /// efecto sin sesión activa, en estado terminal, con <paramref name="paragraphDelta"/>
    /// igual a cero o si no hay destino distinto del actual (incluidos metadatos
    /// incoherentes).
    /// </summary>
    Task SkipParagraphAsync(int paragraphDelta, CancellationToken ct = default) => Task.CompletedTask;

    event EventHandler<PlaybackStatus>? StatusChanged;
    event EventHandler<SpeechError>? ErrorOccurred;
}

/// <summary>
/// Capacidad opcional de un reproductor para exponer mediciones de su última sesión.
/// No se añade a <see cref="ISpeechPlaybackEngine"/> para no romper implementaciones
/// existentes: los consumidores que quieran métricas consultan esta interfaz.
/// </summary>
public interface IPlaybackMetricsProvider
{
    PlaybackMetrics CurrentMetrics { get; }
}

/// <summary>Solicitud de reproducción continua.</summary>
public sealed record PlaybackRequest(
    string SpokenText,
    string? VoiceId = null,
    double Rate = 1.0,
    double Volume = 1.0,
    double Pitch = 1.0,
    string? Culture = null,
    int MaxFragmentLength = 900,
    int PrefetchFragments = 2);

/// <summary>Segmentador lingüístico: nunca divide palabras ni frases arbitrariamente.</summary>
public interface ITextSegmenter
{
    IReadOnlyList<TextSegment> Segment(string text, int maxLength);
}

/// <summary>
/// Fragmento de texto con posición de origen para sincronización.
/// <paramref name="StartIndex"/> y <paramref name="Length"/> son la posición de
/// carácter y la longitud del fragmento en el texto original recibido por el
/// segmentador; <paramref name="ParagraphIndex"/> (0-based) y
/// <paramref name="ParagraphCount"/> describen el párrafo lógico al que pertenece.
/// Los segmentadores externos que no calculen párrafos pueden dejar los valores
/// por defecto (0): el motor trata entonces cada fragmento como un párrafo.
/// </summary>
public sealed record TextSegment(
    string Text,
    int StartIndex,
    int Length,
    int FragmentIndex,
    int FragmentCount,
    int ParagraphIndex = 0,
    int ParagraphCount = 0);
