using System.Runtime.Versioning;
using System.Speech.Synthesis;
using Lector.Core.Abstractions;
using Lector.Shared.Enums;
using Lector.Shared.Models;

namespace Lector.Cli;

/// <summary>
/// Adaptador de escritorio para <see cref="ISpeechEngine"/> basado en SAPI 5
/// (System.Speech). Todas las voces que expone son locales: no se usa ningún
/// servicio de red. Es el equivalente de consola de los adaptadores nativos
/// de la aplicación MAUI (WindowsSpeech* / AndroidSpeech*).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SapiSpeechEngine : ISpeechEngine, ISpeechEngineStateKeeper
{
    private readonly SpeechSynthesizer _synthesizer;
    // Candado compartido: selección de voz, síntesis y lectura no pueden solaparse.
    // Así verificar/cambiar una voz nunca altera una lectura en curso.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _disposed;
    private int _rate;
    private double _volume;
    private double _pitch;

    public SapiSpeechEngine()
    {
        _synthesizer = new SpeechSynthesizer();
        _synthesizer.SetOutputToDefaultAudioDevice();
        CurrentVoiceId = _synthesizer.Voice?.Name;
    }

    public string Id => "sapi-windows";
    public string DisplayName => "SAPI de Windows (voces locales)";
    public string Platform => "Windows";
    public bool RequiresInternet => false;
    public string? CurrentVoiceId { get; private set; }

#pragma warning disable CS0067 // eventos del contrato: SAPI informa del estado Through Prompt
    public event EventHandler<SpeechProgress>? ProgressChanged;
    public event EventHandler<SpeechError>? ErrorOccurred;
#pragma warning restore CS0067

    public Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var voices = new List<SpeechVoice>();
        foreach (var installed in _synthesizer.GetInstalledVoices())
        {
            ct.ThrowIfCancellationRequested();
            if (!installed.Enabled)
                continue;

            var info = installed.VoiceInfo;
            // SAPI distingue las voces "Online" (nube) de las locales. Solo las
            // locales se presentan como compatibles con el modo sin conexión.
            var requiresInternet = info.Name.Contains("Online", StringComparison.OrdinalIgnoreCase);
            voices.Add(new SpeechVoice(
                Id: info.Name,
                Name: info.Name,
                Culture: info.Culture?.Name ?? string.Empty,
                DisplayName: $"{info.Name} ({info.Culture?.Name ?? "?"}) [{(requiresInternet ? "nube" : "local")}]",
                IsOffline: !requiresInternet,
                Gender: MapGender(info.Gender),
                IsNeural: false,
                EngineId: Id,
                Language: info.Culture?.TwoLetterISOLanguageName,
                Platform: Platform,
                IsInstalled: true,
                IsDownloaded: !requiresInternet,
                RequiresInternet: requiresInternet));
        }
        return Task.FromResult<IReadOnlyList<SpeechVoice>>(voices);
    }

    private static Lector.Shared.Enums.VoiceGender MapGender(System.Speech.Synthesis.VoiceGender gender) => gender switch
    {
        System.Speech.Synthesis.VoiceGender.Male => Lector.Shared.Enums.VoiceGender.Male,
        System.Speech.Synthesis.VoiceGender.Female => Lector.Shared.Enums.VoiceGender.Female,
        _ => Lector.Shared.Enums.VoiceGender.Neutral
    };

    public async Task SelectVoiceAsync(string voiceId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _synthesizer.SelectVoice(voiceId);
            CurrentVoiceId = _synthesizer.Voice?.Name ?? voiceId;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            using var buffer = new MemoryStream();
            _synthesizer.SetOutputToWaveStream(buffer);

            var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnDone(object? sender, SpeakCompletedEventArgs e)
            {
                if (e.Cancelled)
                {
                    if (ct.IsCancellationRequested)
                        completed.TrySetCanceled(ct);
                    else
                        completed.TrySetCanceled();
                }
                else if (e.Error is not null)
                    completed.TrySetException(e.Error);
                else
                    completed.TrySetResult();
            }

            _synthesizer.SpeakCompleted += OnDone;
            using var registration = ct.Register(() =>
            {
                try { _synthesizer.SpeakAsyncCancelAll(); }
                catch (InvalidOperationException) { /* no había síntesis asíncrona en curso */ }
            });

            try
            {
                _synthesizer.SpeakAsync(request.Text);
                // Si la cancelación llegó entre la comprobación y SpeakAsync, el
                // callback de Register ya se ejecutó y no había nada que cancelar.
                if (ct.IsCancellationRequested)
                    _synthesizer.SpeakAsyncCancelAll();
                await completed.Task.ConfigureAwait(false);
            }
            finally
            {
                _synthesizer.SpeakCompleted -= OnDone;
                _synthesizer.SetOutputToNull();
                _synthesizer.SetOutputToDefaultAudioDevice();
            }

            return new MemoryStream(buffer.ToArray(), writable: false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SpeakAsync(SpeechRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        await _gate.WaitAsync(ct).ConfigureAwait(false);

        // Una sola limpieza en finally: si ct.Register lanzara (fuente ya
        // liberada), la versión anterior dejaba el gate tomado para siempre.
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = default(CancellationTokenRegistration);

        void OnDone(object? sender, SpeakCompletedEventArgs e)
        {
            if (e.Cancelled)
                tcs.TrySetCanceled();
            else if (e.Error is not null)
                tcs.TrySetException(e.Error);
            else
                tcs.TrySetResult();
        }

        _synthesizer.SpeakCompleted += OnDone;
        try
        {
            ct.ThrowIfCancellationRequested();
            registration = ct.Register(() =>
            {
                try { _synthesizer.SpeakAsyncCancelAll(); }
                catch (InvalidOperationException) { /* el motor ya se detuvo */ }
            });
            _synthesizer.SpeakAsync(request.Text);
            // Carrera cancelación/arranque: si el token se canceló después de la
            // comprobación previa pero antes de SpeakAsync, el callback ya se ejecutó
            // sin síntesis que cancelar. Se cancela ahora y se aborta la lectura.
            if (ct.IsCancellationRequested)
            {
                try { _synthesizer.SpeakAsyncCancelAll(); }
                catch (InvalidOperationException) { /* ya terminó */ }
                throw new OperationCanceledException(ct);
            }
            await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            // Una sola limpieza: OnDone ya no libera el gate para no liberarlo dos
            // veces cuando la cancelación llegó en la carrera anterior.
            _synthesizer.SpeakCompleted -= OnDone;
            registration.Dispose();
            try { _gate.Release(); }
            catch (ObjectDisposedException) { /* Dispose ya liberó la compuerta */ }
        }
    }

    public void SetRate(double rate)
    {
        if (rate is < 0.1 or > 5.0)
            return;
        // PlaybackRequest usa 1.0 como velocidad normal; SAPI usa una escala -10..10.
        _rate = Math.Clamp((int)Math.Round((rate - 1.0) * 10), -10, 10);
        try { _synthesizer.Rate = _rate; }
        catch (InvalidOperationException) { /* motor ocupado: se aplicará en el próximo fragmento */ }
    }

    public void SetVolume(double volume)
    {
        if (volume is < 0.0 or > 1.0)
            return;
        _volume = volume;
        try { _synthesizer.Volume = (int)Math.Round(volume * 100); }
        catch (InvalidOperationException) { /* motor ocupado */ }
    }

    public void SetPitch(double pitch)
    {
        // SAPI 5 no expone control de tono en SpeechSynthesizer: se conserva el valor
        // para no perderlo al capturar/restaurar el estado, pero no se aplica.
        if (pitch is >= 0.0 and <= 2.0)
            _pitch = pitch;
    }

    public void Stop()
    {
        try { _synthesizer.SpeakAsyncCancelAll(); }
        catch (InvalidOperationException) { /* no había síntesis en curso */ }
    }

    public SpeechEngineState CaptureState() => new(CurrentVoiceId, NormalizedRate(), _volume, _pitch);

    public async Task RestoreStateAsync(SpeechEngineState state, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        ct.ThrowIfCancellationRequested();

        if (!string.IsNullOrWhiteSpace(state.VoiceId))
            await SelectVoiceAsync(state.VoiceId, ct).ConfigureAwait(false);

        SetRate(Math.Clamp(state.Rate, 0.1, 5.0));
        SetVolume(Math.Clamp(state.Volume, 0.0, 1.0));
        SetPitch(Math.Clamp(state.Pitch, 0.0, 2.0));
    }

    private double NormalizedRate() => 1.0 + _rate / 10.0;

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return ValueTask.CompletedTask;

        Stop();
        _synthesizer.Dispose();
        _gate.Dispose();
        return ValueTask.CompletedTask;
    }
}
