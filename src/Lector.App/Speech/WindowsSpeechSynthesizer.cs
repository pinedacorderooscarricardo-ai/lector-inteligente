#if WINDOWS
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
public sealed class WindowsSpeechSynthesizer : IPlatformAudioSynthesizer
{
    public const string EngineId = "windows-local";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private SpeechSynthesizer _synthesizer = new();
    private volatile string? _voiceId;
    private double _rate = 1.0;
    private double _volume = 1.0;
    private double _pitch = 1.0;

    /// <summary>
    /// Windows sintetiza con voces instaladas, sin servicios remotos. La prueba de
    /// síntesis de VoiceManager sigue siendo obligatoria para marcar una voz local.
    /// </summary>
    public bool RequiresInternet => false;

    public string? CurrentVoiceId => _voiceId;

    public double Volume => _volume;

    public Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var voices = _synthesizer.AllVoices
            .Select(v => new SpeechVoice(
                Id: v.Id,
                Name: v.DisplayName,
                Culture: v.Language,
                DisplayName: v.DisplayName,
                // Toda voz devuelta por AllVoices está instalada; la verificación
                // definitiva la hace VoiceManager mediante una síntesis de prueba.
                IsOffline: true,
                Gender: v.Gender == Windows.Media.SpeechSynthesis.VoiceGender.Male ? VoiceGender.Male
                    : v.Gender == Windows.Media.SpeechSynthesis.VoiceGender.Female ? VoiceGender.Female
                    : VoiceGender.Neutral,
                IsNeural: v.Description?.Contains("neural", StringComparison.OrdinalIgnoreCase) == true,
                EngineId: EngineId))
            .ToArray();
        return Task.FromResult<IReadOnlyList<SpeechVoice>>(voices);
    }

    public Task SelectVoiceAsync(string voiceId, CancellationToken ct = default)
    {
        _voiceId = voiceId;
        ApplyVoice();
        return Task.CompletedTask;
    }

    public async Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ApplyVoice(request.VoiceId, request.Culture);
            ConfigureOptions();

            var stream = await _synthesizer
                .SynthesizeTextToStreamAsync(request.Text)
                .AsTask(ct)
                .ConfigureAwait(false);

            // El stream WinRT se adapta a System.IO.Stream sin copiar el búfer.
            return stream.AsStream();
        }
        finally
        {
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

    public void Stop() { /* la síntesis se cancela con el CancellationToken del pipeline */ }

    private void ConfigureOptions()
    {
        var options = _synthesizer.Options;
        options.SpeakingRate = _rate;
        options.AudioPitch = _pitch;
        options.AudioVolume = _volume;

        // Clave para la continuidad: el motor no añade silencios entre fragmentos.
        options.AppendedSilence = TimeSpan.Zero;
        options.PunctuationSilence = TimeSpan.Zero;
    }

    private void ApplyVoice(string? requestVoiceId = null, string? culture = null)
    {
        var id = requestVoiceId ?? _voiceId;
        VoiceInformation? selected = null;

        if (!string.IsNullOrWhiteSpace(id))
            selected = _synthesizer.AllVoices.FirstOrDefault(v => v.Id == id);

        if (selected is null && !string.IsNullOrWhiteSpace(culture))
        {
            var prefix = culture.Split('-')[0];
            selected = _synthesizer.AllVoices.FirstOrDefault(v =>
                string.Equals(v.Language, culture, StringComparison.OrdinalIgnoreCase) ||
                v.Language.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }

        if (selected is not null)
            _synthesizer.Voice = selected;
    }

    public async ValueTask DisposeAsync()
    {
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
    }
}
#endif
