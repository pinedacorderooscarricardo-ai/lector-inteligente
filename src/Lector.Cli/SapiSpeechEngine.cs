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
    // Espera acotada al liberar: una síntesis SAPI colgada no eterniza el cierre
    // (misma cota que los adaptadores de la app).
    private static readonly TimeSpan DisposeGateTimeout = TimeSpan.FromSeconds(2);
    private readonly SpeechSynthesizer _synthesizer;
    // Candado compartido: selección de voz, síntesis y lectura no pueden solaparse.
    // Así verificar/cambiar una voz nunca altera una lectura en curso.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _disposed;
    // Valores deseados del contrato SpeechRequest: velocidad 1.0 (SAPI 0),
    // volumen 1.0 (SAPI 100) y tono 1.0. Son la fuente de verdad del adaptador:
    // el sintetizador se configura con ellos bajo la compuerta en cada
    // operación (mismo patrón que WindowsSpeechSynthesizer de la app). Antes
    // los setters escribían en SpeechSynthesizer fuera de la compuerta, que no
    // es seguro para uso concurrente.
    private int _rate;
    private double _volume = 1.0;
    private double _pitch = 1.0;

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

    public async Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();
        // SpeechSynthesizer no es seguro para uso concurrente: enumerar voces
        // comparte la misma compuerta que seleccionar/sintetizar.
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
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
            return voices;
        }
        finally
        {
            ReleaseGateQuietly();
        }
    }

    private static Lector.Shared.Enums.VoiceGender MapGender(System.Speech.Synthesis.VoiceGender gender) => gender switch
    {
        System.Speech.Synthesis.VoiceGender.Male => Lector.Shared.Enums.VoiceGender.Male,
        System.Speech.Synthesis.VoiceGender.Female => Lector.Shared.Enums.VoiceGender.Female,
        _ => Lector.Shared.Enums.VoiceGender.Neutral
    };

    public async Task SelectVoiceAsync(string voiceId, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // La compuerta pudo liberarse justo antes de Dispose: repetir la
            // comprobación evita operar sobre el sintetizador ya liberado.
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            _synthesizer.SelectVoice(voiceId);
            CurrentVoiceId = _synthesizer.Voice?.Name ?? voiceId;
        }
        finally
        {
            ReleaseGateQuietly();
        }
    }

    public async Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            ct.ThrowIfCancellationRequested();
            // Los ajustes deseados (velocidad/volumen) se vuelcan bajo la
            // compuerta: los setters ya no tocan el sintetizador.
            ApplySettingsCore();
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
                        // Cancelación ajena al token del llamador (p. ej. el motor
                        // canceló por su cuenta): no se asocia un token cancelado.
                        completed.TrySetCanceled(CancellationToken.None);
                }
                else if (e.Error is not null)
                    completed.TrySetException(e.Error);
                else
                    completed.TrySetResult();
            }

            _synthesizer.SpeakCompleted += OnDone;
            // El registro se crea dentro del try: si el token pertenece a una
            // fuente ya liberada, el finally restaura igualmente la salida y
            // desuscribe el manejador (antes quedaban ambos a medias).
            var registration = default(CancellationTokenRegistration);
            try
            {
                registration = ct.Register(() =>
                {
                    try { _synthesizer.SpeakAsyncCancelAll(); }
                    catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
                    { /* no había síntesis asíncrona en curso o el motor ya se liberó */ }
                });
                _synthesizer.SpeakAsync(request.Text);
                // Si la cancelación llegó entre la comprobación y SpeakAsync, el
                // callback de Register ya se ejecutó y no había nada que cancelar.
                if (ct.IsCancellationRequested)
                    _synthesizer.SpeakAsyncCancelAll();
                await completed.Task.ConfigureAwait(false);
            }
            finally
            {
                registration.Dispose();
                _synthesizer.SpeakCompleted -= OnDone;
                // Si Dispose liberó el sintetizador en paralelo, restablecer la
                // salida no debe sustituir el resultado ya obtenido.
                try
                {
                    _synthesizer.SetOutputToNull();
                    _synthesizer.SetOutputToDefaultAudioDevice();
                }
                catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException) { }
            }

            return new MemoryStream(buffer.ToArray(), writable: false);
        }
        finally
        {
            ReleaseGateQuietly();
        }
    }

    public async Task SpeakAsync(SpeechRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();
        await _gate.WaitAsync(ct).ConfigureAwait(false);

        // Una sola limpieza en finally: si ct.Register lanzara (fuente ya
        // liberada), la versión anterior dejaba el gate tomado para siempre.
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = default(CancellationTokenRegistration);

        void OnDone(object? sender, SpeakCompletedEventArgs e)
        {
            if (e.Cancelled)
                // Se conserva exactamente la semántica anterior: la cancelación
                // externa de ct se observa en el await/registro, no en el token
                // expuesto por la tarea interna.
                tcs.TrySetCanceled(CancellationToken.None);
            else if (e.Error is not null)
                tcs.TrySetException(e.Error);
            else
                tcs.TrySetResult();
        }

        _synthesizer.SpeakCompleted += OnDone;
        try
        {
            // La compuerta pudo liberarse justo antes de Dispose: comprobar de
            // nuevo tras adquirirla evita operar sobre el motor liberado.
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            ct.ThrowIfCancellationRequested();
            ApplySettingsCore();
            registration = ct.Register(() =>
            {
                try { _synthesizer.SpeakAsyncCancelAll(); }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
                { /* el motor ya se detuvo o se liberó */ }
            });
            _synthesizer.SpeakAsync(request.Text);
            // Carrera cancelación/arranque: si el token se canceló después de la
            // comprobación previa pero antes de SpeakAsync, el callback ya se ejecutó
            // sin síntesis que cancelar. Se cancela ahora y se aborta la lectura.
            if (ct.IsCancellationRequested)
            {
                try { _synthesizer.SpeakAsyncCancelAll(); }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
                { /* ya terminó o el motor se liberó */ }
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
            ReleaseGateQuietly();
        }
    }

    public void SetRate(double rate)
    {
        // La forma negada también rechaza NaN/infinito, que superarían en falso
        // las comparaciones de rango y romperían la conversión a entero.
        if (!double.IsFinite(rate) || rate is < 0.1 or > 5.0)
            return;
        // Solo se guarda el valor deseado: el sintetizador no es seguro para uso
        // concurrente y se configura bajo la compuerta en la siguiente operación.
        _rate = ToSapiRate(rate);
    }

    public void SetVolume(double volume)
    {
        if (!double.IsFinite(volume) || volume is < 0.0 or > 1.0)
            return;
        _volume = volume;
    }

    public void SetPitch(double pitch)
    {
        // SAPI 5 no expone control de tono en SpeechSynthesizer: se conserva el valor
        // para no perderlo al capturar/restaurar el estado, pero no se aplica.
        if (double.IsFinite(pitch) && pitch is >= 0.0 and <= 2.0)
            _pitch = pitch;
    }

    // PlaybackRequest usa 1.0 como velocidad normal; SAPI usa una escala -10..10.
    private static int ToSapiRate(double rate) =>
        Math.Clamp((int)Math.Round((rate - 1.0) * 10), -10, 10);

    /// <summary>
    /// Vuelca velocidad y volumen deseados al sintetizador. Debe llamarse con la
    /// compuerta tomada: SpeechSynthesizer no soporta uso concurrente.
    /// </summary>
    private void ApplySettingsCore()
    {
        try
        {
            _synthesizer.Rate = _rate;
            _synthesizer.Volume = (int)Math.Round(_volume * 100);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        { /* motor liberado: los valores se reintentan en la próxima operación */ }
    }

    public void Stop()
    {
        try { _synthesizer.SpeakAsyncCancelAll(); }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        { /* no había síntesis en curso o el motor ya se liberó */ }
    }

    public SpeechEngineState CaptureState() => new(CurrentVoiceId, NormalizedRate(), _volume, _pitch);

    public async Task RestoreStateAsync(SpeechEngineState state, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();

        // Restauración atómica: voz y parámetros se aplican bajo una sola toma
        // de la compuerta. Antes la voz se seleccionaba y soltaba la compuerta,
        // y los parámetros se escribían después fuera de ella (una síntesis
        // concurrente podía observar un estado a medias). Si la espera se
        // cancela o el motor está liberado, no se modifica nada.
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            ct.ThrowIfCancellationRequested();

            if (!string.IsNullOrWhiteSpace(state.VoiceId))
            {
                _synthesizer.SelectVoice(state.VoiceId);
                CurrentVoiceId = _synthesizer.Voice?.Name ?? state.VoiceId;
            }

            var rate = double.IsFinite(state.Rate) ? Math.Clamp(state.Rate, 0.1, 5.0) : 1.0;
            var volume = double.IsFinite(state.Volume) ? Math.Clamp(state.Volume, 0.0, 1.0) : 1.0;
            var pitch = double.IsFinite(state.Pitch) ? Math.Clamp(state.Pitch, 0.0, 2.0) : 1.0;
            _rate = ToSapiRate(rate);
            _volume = volume;
            _pitch = pitch;
            ApplySettingsCore();
        }
        finally
        {
            ReleaseGateQuietly();
        }
    }

    private double NormalizedRate() => 1.0 + _rate / 10.0;

    /// <summary>
    /// Misma disciplina que los adaptadores de la app (no se comparte código por
    /// estar en otro ensamblado): libera sin enmascarar una operación en curso
    /// con <see cref="ObjectDisposedException"/> de la compuerta.
    /// </summary>
    private void ReleaseGateQuietly()
    {
        try { _gate.Release(); }
        catch (ObjectDisposedException) { /* Dispose ya liberó la compuerta */ }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        Stop();

        // Espera acotada a la operación en curso: antes el sintetizador se
        // liberaba sin compuerta y una lectura en curso podía operar sobre un
        // motor liberado (o enmascarar su error al liberar la compuerta).
        // Agotado el plazo se libera igualmente; la operación falla en vez de
        // colgar el cierre.
        bool acquired;
        try { acquired = await _gate.WaitAsync(DisposeGateTimeout).ConfigureAwait(false); }
        catch (ObjectDisposedException) { acquired = false; }
        try
        {
            _synthesizer.Dispose();
        }
        finally
        {
            if (acquired)
                ReleaseGateQuietly();
            _gate.Dispose();
        }
    }
}
