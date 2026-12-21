#if ANDROID
using System.Collections.Concurrent;
using Android.Content;
using Android.OS;
using Android.Speech.Tts;
using Lector.Core.Abstractions;
using Lector.Core.Audio;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using TextToSpeech = Android.Speech.Tts.TextToSpeech;

namespace Lector.App.Speech;

/// <summary>
/// Sintetizador local de Android basado en <c>Android.Speech.Tts.TextToSpeech</c>.
/// Android no expone un búfer de audio, por lo que se sintetiza a un archivo WAV en
/// la carpeta de caché de la app, se lee en memoria y se elimina inmediatamente.
/// Requiere API 21+ (voice, language tag y SynthesizeToFile). El objeto nativo es
/// stateful: todas las operaciones se serializan con un semáforo y la cancelación
/// detiene la síntesis nativa antes de liberarlo.
/// </summary>
public sealed class AndroidSpeechSynthesizer : IPlatformAudioSynthesizer, IAsyncDisposable, ISpeechEngineStateKeeper
{
    public const string EngineId = "android-local";
    private const string TempPrefix = "lector-tts-";
    private static readonly TimeSpan InitTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan NativeStopGrace = TimeSpan.FromMilliseconds(750);
    // Tope por utterance: el callback nativo puede no llegar nunca (TTS colgado).
    private static readonly TimeSpan UtteranceTimeout = TimeSpan.FromSeconds(30);
    // Espera acotada por la operación en curso al cerrar el motor.
    private static readonly TimeSpan DisposeGateTimeout = TimeSpan.FromSeconds(2);

    private readonly Context _context;
    private readonly SemaphoreSlim _gate = new(1, 1);
    // UtteranceProgressListener llama desde hilos nativos: todo debe ser concurrente.
    private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _pending = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource> _nativeDone = new();
    private readonly ConcurrentDictionary<string, string> _orphanPaths = new();
    private readonly ProgressListener _progressListener;
    private InitListener? _initListener;
    private TextToSpeech? _tts;
    private Task<bool>? _initTask;
    private volatile string? _voiceId;
    private double _rate = 1.0;
    private double _volume = 1.0;
    private double _pitch = 1.0;
    private int _disposed;

    /// <summary>
    /// El motor funciona sin red, pero cada voz declara por separado si necesita
    /// conexión; esas voces se excluyen de la selección offline.
    /// </summary>
    public bool RequiresInternet => false;

    public string Platform => "Android";

    /// <summary>La voz real del TTS cuando ya está inicializado; si no, la última seleccionada.</summary>
    public string? CurrentVoiceId
    {
        get
        {
            try { return _tts?.Voice?.Name ?? _voiceId; }
            catch (ObjectDisposedException) { return _voiceId; }
            catch (Java.Lang.Exception) { return _voiceId; }
        }
    }

    /// <summary>Volumen leído por la salida de audio; lo escribe <see cref="SetVolume"/>.</summary>
    public double Volume => Math.Clamp(_volume, 0.0, 1.0);

    public AndroidSpeechSynthesizer(Context context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        if (context.CacheDir is not null)
        {
            var cache = context.CacheDir.AbsolutePath;
            TempAudioFileStream.CleanupStale(cache, TempPrefix, TimeSpan.FromHours(1));
            // La salida de respaldo (Android < 23) usa otro prefijo en el mismo
            // directorio temporal: también se barre al arrancar.
            TempAudioFileStream.CleanupStale(cache, AndroidAudioOutput.FallbackTempPrefix,
                TimeSpan.FromHours(1));
        }
        TempAudioFileStream.CleanupStale(Path.GetTempPath(),
            AndroidAudioOutput.FallbackTempPrefix, TimeSpan.FromHours(1));

        _progressListener = new ProgressListener(
            id => Complete(id, true),
            id => Complete(id, false));
    }

    /// <summary>
    /// Inicialización con un listener nuevo por intento y tiempo límite. Reutilizar el
    /// TCS de un intento fallido hacía que todos los reintentos fallaran al instante.
    /// </summary>
    private async Task<TextToSpeech> EnsureInitializedAsync(CancellationToken ct)
    {
        if (_tts is not null && _initTask is not null)
        {
            var ok = await AwaitInitAsync(_initTask, ct).ConfigureAwait(false);
            if (ok && _tts is not null)
                return _tts;

            DiscardFailedEngine();
        }

        if (_tts is null)
        {
            var listener = new InitListener();
            var tts = new TextToSpeech(_context, listener);
            _initListener = listener;
            _tts = tts;
            _initTask = listener.Completion.Task;
            tts.SetOnUtteranceProgressListener(_progressListener);
        }

        if (!await AwaitInitAsync(_initTask!, ct).ConfigureAwait(false))
        {
            DiscardFailedEngine();
            throw new InvalidOperationException(
                "El motor de voz de Android no se pudo inicializar (OnInit no devolvió éxito).");
        }

        return _tts ?? throw new InvalidOperationException("El motor de voz de Android no está disponible.");
    }

    private static async Task<bool> AwaitInitAsync(Task<bool> initTask, CancellationToken ct)
    {
        try { return await initTask.WaitAsync(InitTimeout, ct).ConfigureAwait(false); }
        catch (TimeoutException) { return false; }
    }

    private void DiscardFailedEngine()
    {
        var tts = _tts;
        _tts = null;
        _initTask = null;
        if (tts is not null)
        {
            try { tts.Stop(); } catch (Java.Lang.Exception) { }
            try { tts.Shutdown(); } catch (Java.Lang.Exception) { }
            tts.Dispose();
        }
        _initListener?.Dispose();
        _initListener = null;
    }

    public async Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var tts = await EnsureInitializedAsync(ct).ConfigureAwait(false);
            ApplyVoice(tts, request.VoiceId, request.Culture);
            tts.SetSpeechRate((float)Math.Clamp(request.Rate, 0.1f, 5f));
            tts.SetPitch((float)Math.Clamp(request.Pitch, 0f, 2f));
            ApplyVolume(request.Volume);

            var cacheDir = _context.CacheDir ?? throw new InvalidOperationException("La app no tiene directorio de caché.");
            var path = Path.Combine(cacheDir.AbsolutePath, $"{TempPrefix}{Guid.NewGuid():N}.wav");
            var utteranceId = Guid.NewGuid().ToString("N");
            var completion = Register(utteranceId);
            var nativeDone = RegisterNativeDone(utteranceId);

            var nativeStopped = false;
            try
            {
                var result = tts.SynthesizeToFile(request.Text, new Bundle(), new Java.IO.File(path), utteranceId);
                if (result != OperationResult.Success)
                    throw new InvalidOperationException(
                        $"Android no pudo sintetizar el texto (resultado: {result}).");

                using var registration = ct.Register(() =>
                {
                    completion.TrySetCanceled();
                    TryStop(tts);
                    // El archivo puede terminarse después del borrado: se registra
                    // para volver a intentarlo cuando llegue el callback nativo.
                    _orphanPaths[utteranceId] = path;
                });
                try
                {
                    await completion.Task.WaitAsync(UtteranceTimeout, ct).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    // Igual que la cancelación: detener el nativo y dejar el archivo
                    // registrado para que el callback tardío lo borre.
                    nativeStopped = true;
                    _orphanPaths[utteranceId] = path;
                    TryStop(tts);
                    throw;
                }
                _orphanPaths.TryRemove(utteranceId, out _);

                // El archivo se elimina cuando el reproductor libera el stream. La
                // cola de pregeneración acota el número de temporales simultáneos.
                return new TempAudioFileStream(path);
            }
            catch
            {
                TryDelete(path);
                throw;
            }
            finally
            {
                // No liberar el semáforo mientras el TTS nativo siga escribiendo:
                // la siguiente operación podría mezclar voz/velocidad/audio.
                var nativeFinished = true;
                if (ct.IsCancellationRequested || nativeStopped)
                {
                    try { await nativeDone.Task.WaitAsync(NativeStopGrace).ConfigureAwait(false); }
                    catch (TimeoutException)
                    {
                        // El nativo puede seguir escribiendo tras la gracia: el
                        // huérfano queda registrado para que el callback tardío
                        // (Complete) borre el archivo cuando termine de verdad.
                        nativeFinished = false;
                    }
                }
                _pending.TryRemove(utteranceId, out _);
                _nativeDone.TryRemove(utteranceId, out _);
                if (nativeFinished)
                    _orphanPaths.TryRemove(utteranceId, out _);
            }
        }
        finally
        {
            PlatformGate.ReleaseQuietly(_gate);
        }
    }

    public async Task SpeakAsync(SpeechRequest request, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var tts = await EnsureInitializedAsync(ct).ConfigureAwait(false);
            ApplyVoice(tts, request.VoiceId, request.Culture);
            tts.SetSpeechRate((float)Math.Clamp(request.Rate, 0.1f, 5f));
            tts.SetPitch((float)Math.Clamp(request.Pitch, 0f, 2f));
            ApplyVolume(request.Volume);

            var utteranceId = Guid.NewGuid().ToString("N");
            var completion = Register(utteranceId);
            var nativeDone = RegisterNativeDone(utteranceId);
            var nativeStopped = false;
            try
            {
                var result = tts.Speak(request.Text, QueueMode.Flush, new Bundle(), utteranceId);
                if (result != OperationResult.Success)
                    throw new InvalidOperationException(
                        $"Android no pudo reproducir el texto (resultado: {result}).");

                using var registration = ct.Register(() =>
                {
                    completion.TrySetCanceled();
                    TryStop(tts);
                });
                try
                {
                    await completion.Task.WaitAsync(UtteranceTimeout, ct).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    nativeStopped = true;
                    TryStop(tts);
                    throw;
                }
            }
            finally
            {
                if (ct.IsCancellationRequested || nativeStopped)
                {
                    try { await nativeDone.Task.WaitAsync(NativeStopGrace).ConfigureAwait(false); }
                    catch (TimeoutException) { }
                }
                _pending.TryRemove(utteranceId, out _);
                _nativeDone.TryRemove(utteranceId, out _);
            }
        }
        finally
        {
            PlatformGate.ReleaseQuietly(_gate);
        }
    }

    public async Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var tts = await EnsureInitializedAsync(ct).ConfigureAwait(false);
            var voices = tts.Voices;
            if (voices is null)
                return Array.Empty<SpeechVoice>();

            return voices.Select(v =>
            {
                var requiresInternet = v.IsNetworkConnectionRequired;
                return new SpeechVoice(
                    Id: VoiceKey(v),
                    Name: v.Name ?? string.Empty,
                    Culture: v.Locale?.ToLanguageTag() ?? string.Empty,
                    DisplayName: v.Name ?? string.Empty,
                    // Instalada no es sinónimo de verificada: VoiceManager exige síntesis real.
                    IsOffline: !requiresInternet,
                    Gender: VoiceGender.Neutral,
                    IsNeural: false,
                    EngineId: EngineId,
                    Language: v.Locale?.DisplayLanguage,
                    Platform: Platform,
                    IsInstalled: true,
                    IsDownloaded: !requiresInternet,
                    RequiresInternet: requiresInternet);
            })
            .Where(v => v.Name.Length > 0)
            .DistinctBy(v => v.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        }
        finally
        {
            PlatformGate.ReleaseQuietly(_gate);
        }
    }

    public async Task SelectVoiceAsync(string voiceId, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var tts = await EnsureInitializedAsync(ct).ConfigureAwait(false);
            var selected = FindVoice(tts, voiceId, null);

            if (selected is null || selected.IsNetworkConnectionRequired)
                throw new NotSupportedException(
                    $"La voz '{voiceId}' no está disponible localmente. " +
                    "Selecciona una voz local verificada; la aplicación no usa voces de red.");

            _voiceId = VoiceKey(selected);
            tts.SetVoice(selected);
        }
        finally
        {
            PlatformGate.ReleaseQuietly(_gate);
        }
    }

    public SpeechEngineState CaptureState() =>
        new(CurrentVoiceId, _rate, Volume, _pitch);

    public async Task RestoreStateAsync(SpeechEngineState state, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();
        // Valores saneados antes de tomar la compuerta: los no finitos vuelven al
        // neutro del contrato (1.0) y Math.Clamp no deja pasar NaN a los nativos.
        var rate = Sanitize(state.Rate, 0.1, 5.0);
        var pitch = Sanitize(state.Pitch, 0.0, 2.0);
        var volume = Sanitize(state.Volume, 0.0, 1.0);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Revalidación dentro de la sección crítica: una espera que despierta
            // justo cuando el motor se libera o la cancelación llega no debe tocar
            // un TTS ya liberado ni aplicar un estado parcial.
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            ct.ThrowIfCancellationRequested();
            _rate = rate;
            _pitch = pitch;
            _volume = volume;

            var tts = await EnsureInitializedAsync(ct).ConfigureAwait(false);
            var selected = FindVoice(tts, state.VoiceId, null);
            if (selected is not null && !selected.IsNetworkConnectionRequired)
            {
                _voiceId = VoiceKey(selected);
                tts.SetVoice(selected);
            }
            tts.SetSpeechRate((float)_rate);
            tts.SetPitch((float)_pitch);
        }
        finally
        {
            PlatformGate.ReleaseQuietly(_gate);
        }
    }

    public void SetRate(double rate)
    {
        if (double.IsFinite(rate))
            _rate = Math.Clamp(rate, 0.1, 5.0);
    }

    public void SetVolume(double volume) => ApplyVolume(volume);

    public void SetPitch(double pitch)
    {
        if (double.IsFinite(pitch))
            _pitch = Math.Clamp(pitch, 0.0, 2.0);
    }

    public void Stop()
    {
        var tts = _tts;
        if (tts is null)
            return;
        try { tts.Stop(); }
        catch (Java.Lang.Exception) { }
        catch (ObjectDisposedException) { }
    }

    private void ApplyVolume(double volume)
    {
        if (double.IsFinite(volume))
            _volume = Math.Clamp(volume, 0.0, 1.0);
    }

    /// <summary>Valor finito acotado al rango del contrato; no finito → neutro (1.0).</summary>
    private static double Sanitize(double value, double min, double max) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : 1.0;

    private static void TryStop(TextToSpeech tts)
    {
        try { tts.Stop(); }
        catch (Java.Lang.Exception) { }
        catch (ObjectDisposedException) { }
    }

    /// <summary>Aplica la voz pedida; si no existe, conserva la voz actual del motor.</summary>
    private static void ApplyVoice(TextToSpeech tts, string? voiceId, string? culture)
    {
        var selected = FindVoice(tts, voiceId, culture);
        if (selected is not null)
            tts.SetVoice(selected);
    }

    /// <summary>Identificador estable: el nombre es localizable; el par nombre+locale no.</summary>
    private static string VoiceKey(Android.Speech.Tts.Voice voice) =>
        $"{voice.Name}|{voice.Locale?.ToLanguageTag()}";

    private static Android.Speech.Tts.Voice? FindVoice(TextToSpeech tts, string? voiceId, string? culture)
    {
        var ttsVoices = tts.Voices;
        if (ttsVoices is null)
            return null;

        var local = ttsVoices.Where(v => !v.IsNetworkConnectionRequired).ToArray();
        if (!string.IsNullOrWhiteSpace(voiceId))
        {
            // Se acepta el formato antiguo (solo Name) para no perder preferencias ya guardadas.
            var match = local.FirstOrDefault(v =>
                string.Equals(VoiceKey(v), voiceId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(v.Name, voiceId, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                return match;
        }

        if (!string.IsNullOrWhiteSpace(culture))
        {
            try
            {
                var locale = Java.Util.Locale.ForLanguageTag(culture);
                return local.FirstOrDefault(v =>
                    v.Locale?.Language?.Equals(locale.Language, StringComparison.OrdinalIgnoreCase) == true);
            }
            catch (Java.Lang.Exception)
            {
                // Culture mal formada: se conserva la voz del sistema sin cambio silencioso.
                return null;
            }
        }

        return null;
    }

    private TaskCompletionSource<bool> Register(string id)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        return tcs;
    }

    private TaskCompletionSource RegisterNativeDone(string id)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _nativeDone[id] = tcs;
        return tcs;
    }

    private void Complete(string id, bool success)
    {
        if (_orphanPaths.TryRemove(id, out var path))
            TryDelete(path);
        if (_nativeDone.TryRemove(id, out var done))
            done.TrySetResult();
        if (_pending.TryGetValue(id, out var tcs))
        {
            if (success) tcs.TrySetResult(true);
            else tcs.TrySetException(new InvalidOperationException("Falló la síntesis de voz en Android."));
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        // Compuerta: una operación nativa en curso (síntesis/escucha) debe terminar
        // antes de apagar el TTS. Tras marcar _disposed no entran operaciones
        // nuevas; la espera es acotada para que un cuelgue nativo no eternice el
        // cierre. El semáforo se dispone sin liberar: cualquier espera restante
        // falla rápido en vez de usar un motor ya apagado.
        try { await _gate.WaitAsync(DisposeGateTimeout).ConfigureAwait(false); }
        catch (ObjectDisposedException) { }
        try
        {
            foreach (var tcs in _pending.Values)
                tcs.TrySetCanceled();
            foreach (var tcs in _nativeDone.Values)
                tcs.TrySetResult();
            foreach (var path in _orphanPaths.Values)
                TryDelete(path);
            _pending.Clear();
            _nativeDone.Clear();
            _orphanPaths.Clear();

            Stop();
            try { _tts?.Shutdown(); } catch (Java.Lang.Exception) { }
            _tts?.Dispose();
            _tts = null;
            _initListener?.Dispose();
            _progressListener.Dispose();
        }
        finally
        {
            _gate.Dispose();
        }
    }

    private sealed class InitListener : Java.Lang.Object, TextToSpeech.IOnInitListener
    {
        public TaskCompletionSource<bool> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void OnInit(OperationResult status) =>
            Completion.TrySetResult(status == OperationResult.Success);
    }

    private sealed class ProgressListener : UtteranceProgressListener
    {
        private readonly Action<string> _done;
        private readonly Action<string> _error;

        public ProgressListener(Action<string> done, Action<string> error)
        {
            _done = done;
            _error = error;
        }

        public override void OnDone(string? utteranceId) => _done(utteranceId ?? string.Empty);
        [Obsolete("Android usa OnError(string, ErrorCode); la sobrecarga de un argumento sigue recibiendo el callback.")]
        public override void OnError(string? utteranceId) => _error(utteranceId ?? string.Empty);
        public override void OnStart(string? utteranceId) { }
    }
}
#endif
