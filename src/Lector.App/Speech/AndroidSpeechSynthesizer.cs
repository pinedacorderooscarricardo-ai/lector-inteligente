#if ANDROID
using System.Collections.Concurrent;
using Android.Content;
using Android.OS;
using Android.Speech.Tts;
using Lector.Core.Audio;
using Lector.Core.Abstractions;
using Lector.Shared.Enums;
using Lector.Shared.Models;

namespace Lector.App.Speech;

/// <summary>
/// Sintetizador local de Android basado en <c>Android.Speech.Tts.TextToSpeech</c>.
/// Android no expone un búfer de audio, por lo que se sintetiza a un archivo WAV en
/// la carpeta de caché de la app, se lee en memoria y se elimina inmediatamente.
/// Solo existe un archivo por petición y los huérfanos se barren al iniciar, de modo
/// que el uso de temporales está acotado. Las voces que requieren red no se presentan
/// como locales.
/// </summary>
public sealed class AndroidSpeechSynthesizer : IPlatformAudioSynthesizer
{
    public const string EngineId = "android-local";
    private const string TempPrefix = "lector-tts-";

    private readonly Context _context;
    private readonly SemaphoreSlim _gate = new(1, 1);
    // UtteranceProgressListener llama desde hilos nativos: el diccionario debe ser seguro.
    private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _pending = new();
    private readonly InitListener _initListener = new();
    private readonly ProgressListener _progressListener;
    private TextToSpeech? _tts;
    private Task<bool>? _initTask;
    private volatile string? _voiceId;
    private double _rate = 1.0;
    private double _volume = 1.0;
    private double _pitch = 1.0;
    private bool _disposed;

    /// <summary>
    /// El motor Android funciona sin red, pero cada voz declara por separado si
    /// necesita conexión; esas voces se excluyen de la selección offline.
    /// </summary>
    public bool RequiresInternet => false;

    public string? CurrentVoiceId => _voiceId;

    public double Volume => VolumeHint;

    public AndroidSpeechSynthesizer(Context context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        if (context.CacheDir is not null)
            TempAudioFileStream.CleanupStale(context.CacheDir.AbsolutePath, TempPrefix, TimeSpan.FromHours(1));

        _progressListener = new ProgressListener(
            id => Complete(id, true),
            id => Complete(id, false));
    }

    private async Task<TextToSpeech> EnsureInitializedAsync(CancellationToken ct)
    {
        if (_tts is not null && _initTask is not null)
        {
            if (await _initTask.ConfigureAwait(false))
                return _tts;

            // Una inicialización fallida no debe dejar el motor inutilizable para
            // siempre: se descarta y se permite un nuevo intento.
            try { _tts.Dispose(); } catch (ObjectDisposedException) { }
            _tts = null;
            _initTask = null;
        }

        if (_initTask is null)
        {
            _tts = new TextToSpeech(_context, _initListener);
            _tts.SetOnUtteranceProgressListener(_progressListener);
            _initTask = _initListener.Completion.Task;
        }

        if (!await _initTask.WaitAsync(ct).ConfigureAwait(false))
            throw new InvalidOperationException("El motor de voz de Android no se pudo inicializar.");

        return _tts;
    }

    public async Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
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

            try
            {
                tts.SynthesizeToFile(request.Text, new Bundle(), new Java.IO.File(path), utteranceId);
                using var registration = ct.Register(() => completion.TrySetCanceled());
                await completion.Task.WaitAsync(ct).ConfigureAwait(false);

                // El archivo se elimina cuando el reproductor libera el stream.
                // Como la cola está acotada, existen como mucho PrefetchFragments+1
                // archivos simultáneos; nunca una cantidad ilimitada.
                return new TempAudioFileStream(path);
            }
            catch
            {
                TryDelete(path);
                throw;
            }
            finally
            {
                _pending.TryRemove(utteranceId, out _);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SpeakAsync(SpeechRequest request, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var tts = await EnsureInitializedAsync(ct).ConfigureAwait(false);
            ApplyVoice(tts, request.VoiceId, request.Culture);
            tts.SetSpeechRate((float)Math.Clamp(request.Rate, 0.1f, 5f));
            tts.SetPitch((float)Math.Clamp(request.Pitch, 0f, 2f));

            var utteranceId = Guid.NewGuid().ToString("N");
            var completion = Register(utteranceId);
            try
            {
                tts.Speak(request.Text, QueueMode.Flush, new Bundle(), utteranceId);
                using var registration = ct.Register(() =>
                {
                    completion.TrySetCanceled();
                    tts.Stop();
                });
                await completion.Task.WaitAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                _pending.TryRemove(utteranceId, out _);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default)
    {
        var tts = await EnsureInitializedAsync(ct).ConfigureAwait(false);
        var voices = tts.Voices;
        if (voices is null)
            return Array.Empty<SpeechVoice>();

        return voices.Select(v => new SpeechVoice(
                Id: v.Name ?? string.Empty,
                Name: v.Name ?? string.Empty,
                Culture: v.Locale?.ToLanguageTag() ?? string.Empty,
                DisplayName: v.Name ?? string.Empty,
                // Una voz instalada no es lo mismo que una voz verificada local:
                // las que requieren red se listan como no offline y nunca se proponen.
                IsOffline: !v.IsNetworkConnectionRequired,
                Gender: VoiceGender.Neutral,
                IsNeural: false,
                EngineId: EngineId))
            .Where(v => v.Id.Length > 0)
            .DistinctBy(v => v.Id, StringComparer.Ordinal)
            .ToArray();
    }

    public async Task SelectVoiceAsync(string voiceId, CancellationToken ct = default)
    {
        var tts = await EnsureInitializedAsync(ct).ConfigureAwait(false);
        var selected = tts.Voices?.FirstOrDefault(v => v.Name == voiceId);

        if (selected is null || selected.IsNetworkConnectionRequired)
            throw new InvalidOperationException(
                $"La voz '{voiceId}' no está disponible localmente. " +
                "Selecciona una voz local verificada; la aplicación no usa voces de red.");

        _voiceId = voiceId;
        ApplyVoice(tts, voiceId, null);
    }

    public void SetRate(double rate) => _rate = Math.Clamp(rate, 0.1, 5.0);
    public void SetVolume(double volume) => _volume = Math.Clamp(volume, 0.0, 1.0);
    public void SetPitch(double pitch) => _pitch = Math.Clamp(pitch, 0.0, 2.0);

    public void Stop()
    {
        try { _tts?.Stop(); }
        catch (ObjectDisposedException) { }
    }

    private void ApplyVolume(double volume)
    {
        // Android no expone volumen por voz en TextToSpeech; se aplica al flujo de
        // salida (AndroidAudioOutput) para que el control tenga efecto real.
        VolumeHint = Math.Clamp(volume, 0.0, 1.0);
    }

    /// <summary>Volumen aplicado por la salida de audio nativa.</summary>
    public double VolumeHint { get; private set; } = 1.0;

    private static void ApplyVoice(TextToSpeech tts, string? voiceId, string? culture)
    {
        var id = voiceId ?? string.Empty;
        // Solo se consideran voces que pueden sintetizar sin conexión. Si no hay
        // ninguna compatible se conserva la voz del sistema: nunca se selecciona
        // silenciosamente una voz de red.
        var localVoices = tts.Voices?.Where(v => !v.IsNetworkConnectionRequired).ToArray()
                          ?? Array.Empty<Android.Speech.Tts.Voice>();

        Android.Speech.Tts.Voice? selected = null;

        if (!string.IsNullOrWhiteSpace(id))
            selected = localVoices.FirstOrDefault(v => v.Name == id);

        if (selected is null && !string.IsNullOrWhiteSpace(culture))
        {
            var locale = Java.Util.Locale.ForLanguageTag(culture);
            selected = localVoices.FirstOrDefault(v =>
                v.Locale?.Language?.Equals(locale.Language, StringComparison.OrdinalIgnoreCase) == true);
        }

        if (selected is not null)
            tts.SetVoice(selected);
    }

    private TaskCompletionSource<bool> Register(string id)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        return tcs;
    }

    private void Complete(string id, bool success)
    {
        if (_pending.TryGetValue(id, out var tcs))
        {
            if (success) tcs.TrySetResult(true);
            else tcs.TrySetException(new InvalidOperationException("Falló la síntesis de voz en Android."));
        }
    }

    private static void TryDelete(string path)
    {
        try { if (System.IO.File.Exists(path)) System.IO.File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        try { _tts?.Shutdown(); } catch (ObjectDisposedException) { }
        _tts?.Dispose();
        _gate.Dispose();
        await Task.CompletedTask.ConfigureAwait(false);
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

        public override void OnDone(string utteranceId) => _done(utteranceId);
        public override void OnError(string utteranceId) => _error(utteranceId);
        public override void OnStart(string utteranceId) { }
    }
}
#endif
