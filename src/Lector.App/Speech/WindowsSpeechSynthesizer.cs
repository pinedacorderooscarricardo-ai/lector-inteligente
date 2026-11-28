#if WINDOWS
using System.Globalization;
using Lector.Core.Abstractions;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Windows.Media.SpeechSynthesis;

namespace Lector.App.Speech;

/// <summary>
/// Sintetizador local de Windows basado en <c>Windows.Media.SpeechSynthesis</c>.
/// Genera el audio en un stream en memoria: no crea archivos temporales y no
/// necesita servicios remotos. Solo se usan voces instaladas en el sistema.
/// </summary>
public sealed class WindowsSpeechSynthesizer : IPlatformAudioSynthesizer, IAsyncDisposable, ISpeechEngineStateKeeper
{
    public const string EngineId = "windows-local";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _stopSync = new();
    private readonly List<CancellationTokenSource> _retiredStopSources = new();
    private SpeechSynthesizer _synthesizer = new();
    private CancellationTokenSource _stopCts = new();
    private int _synthesisActive;
    private volatile string? _voiceId;
    private double _rate = 1.0;
    private double _volume = 1.0;
    private double _pitch = 1.0;
    private int _disposed;

    /// <summary>
    /// Windows sintetiza con voces instaladas, sin servicios remotos. La prueba de
    /// síntesis de VoiceManager sigue siendo obligatoria para marcar una voz local.
    /// </summary>
    public bool RequiresInternet => false;

    public string Platform => "Windows";

    public string? CurrentVoiceId
    {
        get
        {
            try { return _synthesizer.Voice?.Id ?? _voiceId; }
            catch (ObjectDisposedException) { return _voiceId; }
            catch (Exception) { return _voiceId; }
        }
    }

    public double Volume => _volume;

    public async Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return SpeechSynthesizer.AllVoices
                .Select(v => new SpeechVoice(
                    Id: v.Id,
                    Name: v.DisplayName,
                    Culture: v.Language,
                    DisplayName: v.DisplayName,
                    // Instalada, pero la verificación definitiva la hace VoiceManager.
                    IsOffline: true,
                    Gender: v.Gender == Windows.Media.SpeechSynthesis.VoiceGender.Male
                        ? Lector.Shared.Enums.VoiceGender.Male
                        : v.Gender == Windows.Media.SpeechSynthesis.VoiceGender.Female
                            ? Lector.Shared.Enums.VoiceGender.Female
                            : Lector.Shared.Enums.VoiceGender.Neutral,
                    IsNeural: v.Description?.Contains("neural", StringComparison.OrdinalIgnoreCase) == true,
                    EngineId: EngineId,
                    Language: DisplayLanguage(v.Language),
                    Platform: Platform,
                    IsInstalled: true,
                    IsDownloaded: true,
                    RequiresInternet: false))
                .ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SelectVoiceAsync(string voiceId, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var selected = SpeechSynthesizer.AllVoices.FirstOrDefault(v =>
                string.Equals(v.Id, voiceId, StringComparison.OrdinalIgnoreCase));
            if (selected is null)
                throw new InvalidOperationException(
                    $"La voz '{voiceId}' no está instalada en este dispositivo.");

            _synthesizer.Voice = selected;
            _voiceId = selected.Id;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        lock (_stopSync) _synthesisActive++;
        CancellationTokenSource? linked = null;
        try
        {
            ApplyVoice(request.VoiceId, request.Culture);
            ConfigureOptions();

            linked = CancellationTokenSource.CreateLinkedTokenSource(ct, StopToken);
            var stream = await _synthesizer
                .SynthesizeTextToStreamAsync(request.Text)
                .AsTask(linked.Token)
                .ConfigureAwait(false);

            // El stream WinRT se adapta a System.IO.Stream sin copiar el búfer.
            return stream.AsStream();
        }
        finally
        {
            linked?.Dispose();

            // Los CTS retirados solo se pueden liberar cuando ya no queda ninguna
            // síntesis que pueda estar usando sus tokens.
            CancellationTokenSource[]? retired = null;
            lock (_stopSync)
            {
                _synthesisActive--;
                if (_synthesisActive == 0 && _retiredStopSources.Count > 0)
                {
                    retired = _retiredStopSources.ToArray();
                    _retiredStopSources.Clear();
                }
            }
            if (retired is not null)
            {
                foreach (var source in retired)
                    source.Dispose();
            }

            _gate.Release();
        }
    }

    public async Task SpeakAsync(SpeechRequest request, CancellationToken ct = default)
    {
        await using var output = new WindowsAudioOutput();
        await using var audio = await SynthesizeAsync(request, ct).ConfigureAwait(false);
        await output.PlayAsync(audio, ct).ConfigureAwait(false);
    }

    public void SetRate(double rate) => _rate = Math.Clamp(rate, 0.1, 5.0);
    public void SetVolume(double volume) => _volume = Math.Clamp(volume, 0.0, 1.0);
    public void SetPitch(double pitch) => _pitch = Math.Clamp(pitch, 0.0, 2.0);

    /// <summary>Cancela la síntesis en curso sin recrear el SpeechSynthesizer.</summary>
    public void Stop()
    {
        CancellationTokenSource previous;
        bool disposeNow;
        lock (_stopSync)
        {
            previous = _stopCts;
            _stopCts = new CancellationTokenSource();
            // Sin síntesis activa nadie puede estar usando el token anterior.
            disposeNow = _synthesisActive == 0;
            if (!disposeNow)
                _retiredStopSources.Add(previous);
        }
        try { previous.Cancel(); }
        catch (ObjectDisposedException) { }
        if (disposeNow)
            previous.Dispose();
    }

    private CancellationToken StopToken
    {
        get { lock (_stopSync) return _stopCts.Token; }
    }

    public SpeechEngineState CaptureState() =>
        new(CurrentVoiceId, _rate, _volume, _pitch);

    public async Task RestoreStateAsync(SpeechEngineState state, CancellationToken ct = default)
    {
        _rate = Math.Clamp(state.Rate, 0.1, 5.0);
        _volume = Math.Clamp(state.Volume, 0.0, 1.0);
        _pitch = Math.Clamp(state.Pitch, 0.0, 2.0);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!string.IsNullOrWhiteSpace(state.VoiceId))
            {
                var selected = SpeechSynthesizer.AllVoices.FirstOrDefault(v =>
                    string.Equals(v.Id, state.VoiceId, StringComparison.OrdinalIgnoreCase));
                if (selected is not null)
                {
                    _synthesizer.Voice = selected;
                    _voiceId = selected.Id;
                }
            }
            ConfigureOptions();
        }
        finally
        {
            _gate.Release();
        }
    }

    private void ConfigureOptions()
    {
        var options = _synthesizer.Options;
        options.SpeakingRate = _rate;
        options.AudioPitch = _pitch;
        options.AudioVolume = _volume;

        // AppendedSilence es un silencio artificial AÑADIDO tras cada síntesis: se
        // reduce al mínimo porque provoca un hueco entre fragmentos. La API de WinRT
        // expone un enum (Default/Min), no un TimeSpan.
        options.AppendedSilence = SpeechAppendedSilence.Min;

        // PunctuationSilence NO se toca: es pausa lingüística (la puntuación del
        // texto debe seguir sonando natural). Anularla aceleraba la lectura y
        // eliminaba pausas exigidas por la estructura del contenido.
    }

    private void ApplyVoice(string? requestVoiceId = null, string? culture = null)
    {
        var id = requestVoiceId ?? _voiceId;
        VoiceInformation? selected = null;

        if (!string.IsNullOrWhiteSpace(id))
            selected = SpeechSynthesizer.AllVoices.FirstOrDefault(v =>
                string.Equals(v.Id, id, StringComparison.OrdinalIgnoreCase));

        if (selected is null && !string.IsNullOrWhiteSpace(culture))
        {
            var prefix = culture.Split('-')[0];
            selected = SpeechSynthesizer.AllVoices.FirstOrDefault(v =>
                string.Equals(v.Language, culture, StringComparison.OrdinalIgnoreCase) ||
                v.Language.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }

        if (selected is not null)
            _synthesizer.Voice = selected;
    }

    private static string DisplayLanguage(string language)
    {
        if (string.IsNullOrWhiteSpace(language))
            return language;
        try { return CultureInfo.GetCultureInfo(language).DisplayName; }
        catch (CultureNotFoundException) { return language; }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        Stop();
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // No se recrea el sintetizador: eso dejaría una instancia viva sin Liberar
            // justo al disponer del motor.
            _synthesizer.Dispose();
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }

        CancellationTokenSource[] sources;
        lock (_stopSync)
        {
            sources = _retiredStopSources.Append(_stopCts).Distinct().ToArray();
        }
        foreach (var source in sources)
        {
            try { source.Cancel(); } catch (ObjectDisposedException) { }
            source.Dispose();
        }
    }
}
#endif
