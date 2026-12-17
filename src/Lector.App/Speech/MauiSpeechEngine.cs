using Lector.Core.Abstractions;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Microsoft.Maui.Media;

namespace Lector.App.Speech;

/// <summary>
/// Adaptador de voz de la aplicación. Delega la síntesis con búfer al adaptador
/// nativo de la plataforma (Windows/Android) cuando está disponible, de modo que
/// <see cref="SynthesizeAsync"/> funciona realmente y la selección de voz, la
/// velocidad, el tono y el volumen tienen efecto. Si no hay adaptador nativo,
/// conserva la reproducción directa de MAUI como fallback documentado.
/// </summary>
public sealed class MauiSpeechEngine : ISpeechEngine, ISpeechEngineStateKeeper
{
    private readonly ITextToSpeech _textToSpeech;
    private readonly IPlatformAudioSynthesizer? _native;
    // Rotación del token de parada del fallback con lease por operación: ver
    // RotatingStopTokenSource. Antes Stop() liberaba la fuente anterior mientras
    // una lectura directa podía capturar su token, y esta fallaba con
    // ObjectDisposedException en vez de cancelarse.
    private readonly RotatingStopTokenSource _fallbackStop = new();
    private int _disposed;
    private readonly Dictionary<string, Locale> _locales = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _localesGate = new(1, 1);
    private volatile bool _localesLoaded;
    private string? _voiceId;
    private double _rate = 1.0;
    private double _volume = 1.0;
    private double _pitch = 1.0;

    public MauiSpeechEngine(ITextToSpeech textToSpeech, IPlatformAudioSynthesizer? native = null)
    {
        _textToSpeech = textToSpeech ?? throw new ArgumentNullException(nameof(textToSpeech));
        _native = native;
    }

    public string Id => _native is null ? "maui-local" : "platform-local";
    public string DisplayName => _native is null
        ? "Voces locales del dispositivo (reproducción directa)"
        : "Voces locales del dispositivo";
    public string Platform => _native?.Platform ?? "MAUI";

    /// <summary>
    /// No se fija a un valor constante: refleja la capacidad real del adaptador nativo.
    /// Aun así, una voz solo se presenta como local cuando VoiceManager verifica su
    /// síntesis, de modo que la afirmación del motor nunca basta por sí sola.
    /// </summary>
    public bool RequiresInternet => _native?.RequiresInternet ?? false;

    public string? CurrentVoiceId => _native?.CurrentVoiceId ?? _voiceId;

    public async Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (_native is not null)
            return await _native.GetAvailableVoicesAsync(ct).ConfigureAwait(false);

        await EnsureLocalesAsync(ct).ConfigureAwait(false);

        // Sin adaptador nativo no hay forma de comprobar que la voz genera audio
        // localmente: no se marca ninguna como offline "por defecto".
        return _locales.Select(pair => new SpeechVoice(
                Id: pair.Key,
                Name: pair.Value.Name ?? pair.Value.Language,
                Culture: pair.Value.Language,
                DisplayName: pair.Value.Name ?? pair.Value.Language,
                IsOffline: false,
                Gender: VoiceGender.Neutral,
                IsNeural: false,
                EngineId: Id,
                Language: pair.Value.Name,
                Platform: Platform,
                IsInstalled: true,
                IsDownloaded: null,
                RequiresInternet: null))
            .ToArray();
    }

    public async Task SelectVoiceAsync(string voiceId, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (_native is not null)
        {
            // El adaptador nativo valida contra sus propias voces: no se consulta la
            // API de MAUI, que en Windows sin voces OneCore lanza 0x800455A0 y antes
            // hacía fallar en bucle cada intento de seleccionar/restaurar voz.
            await _native.SelectVoiceAsync(voiceId, ct).ConfigureAwait(false);
        }
        else
        {
            await EnsureLocalesAsync(ct).ConfigureAwait(false);
            if (!_locales.ContainsKey(voiceId))
            {
                // Sin adaptador nativo no hay validación posterior: un id
                // inexistente se aceptaba y persistía como voz por defecto.
                throw new InvalidOperationException($"La voz '{voiceId}' no está disponible en este dispositivo.");
            }
        }

        _voiceId = voiceId;
    }

    /// <summary>
    /// Genera un búfer de audio reproducible. Requiere el adaptador nativo; la API
    /// de MAUI no expone búfer y por eso nunca se simulaba esta operación.
    /// </summary>
    public async Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (_native is null)
            throw new PlatformNotSupportedException(
                "Este dispositivo no dispone de un adaptador de síntesis con búfer de audio. " +
                "La lectura continua requiere Windows o Android.");

        try
        {
            return await _native.SynthesizeAsync(request, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ReportError("No se pudo sintetizar el audio del fragmento.", ex);
            throw;
        }
    }

    public async Task SpeakAsync(SpeechRequest request, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (_native is not null)
        {
            try
            {
                await _native.SpeakAsync(request, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                ReportError("No se pudo reproducir el fragmento con la voz nativa.", ex);
                throw;
            }
            return;
        }

        var locale = await ResolveLocaleAsync(request, ct).ConfigureAwait(false);
        var options = new SpeechOptions
        {
            Locale = locale,
            Volume = (float)Math.Clamp(request.Volume, 0f, 1f),
            Pitch = (float)Math.Clamp(request.Pitch, 0f, 2f),
            Rate = (float)Math.Clamp(request.Rate, 0.1f, 5f)
        };
        // ITextToSpeech no expone Cancel(): la cancelación se controla con el token.
        // La lease captura el token de parada y mantiene viva su fuente hasta que
        // esta lectura termina: un Stop() concurrente cancela en vez de liberar
        // la fuente bajo la creación del token enlazado.
        using var lease = _fallbackStop.Acquire();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lease.Token);
        await _textToSpeech.SpeakAsync(request.Text, options, linked.Token).ConfigureAwait(false);
    }

    public void SetRate(double rate)
    {
        if (!double.IsFinite(rate))
            return;
        _rate = Math.Clamp(rate, 0.1, 5.0);
        _native?.SetRate(_rate);
    }

    public void SetVolume(double volume)
    {
        if (!double.IsFinite(volume))
            return;
        _volume = Math.Clamp(volume, 0.0, 1.0);
        _native?.SetVolume(_volume);
    }

    public void SetPitch(double pitch)
    {
        if (!double.IsFinite(pitch))
            return;
        _pitch = Math.Clamp(pitch, 0.0, 2.0);
        _native?.SetPitch(_pitch);
    }

    public void Stop()
    {
        try
        {
            _native?.Stop();
        }
        catch (Exception ex)
        {
            // Se informa, pero la limpieza del fallback debe completarse igualmente.
            ReportError("No se pudo detener la voz nativa.", ex);
        }

        // Rota el token del fallback sin liberar la fuente de las lecturas en
        // curso (ver RotatingStopTokenSource): el dueño de cada fuente retirada
        // es la última lease que la capturó.
        _fallbackStop.Stop();
    }

    public SpeechEngineState CaptureState()
    {
        var nativeState = (_native as ISpeechEngineStateKeeper)?.CaptureState();
        return new SpeechEngineState(
            nativeState?.VoiceId ?? CurrentVoiceId,
            nativeState?.Rate ?? _rate,
            nativeState?.Volume ?? _volume,
            nativeState?.Pitch ?? _pitch);
    }

    public async Task RestoreStateAsync(SpeechEngineState state, CancellationToken ct = default)
    {
        if (_native is ISpeechEngineStateKeeper nativeKeeper)
        {
            // El adaptador ya seleccionó la voz (o conservó la suya si la pedida
            // ya no existe, como hace Android): repetir la selección aquí la
            // volvía a validar con otra política y lanzaba sobre una voz que el
            // propio adaptador había aceptado ignorar, dejando la restauración
            // a medias. La voz real tras restaurar es la del adaptador.
            await nativeKeeper.RestoreStateAsync(state, ct).ConfigureAwait(false);
            _voiceId = _native.CurrentVoiceId;
        }
        else if (!string.IsNullOrWhiteSpace(state.VoiceId))
        {
            await SelectVoiceAsync(state.VoiceId, ct).ConfigureAwait(false);
        }
        else
        {
            _voiceId = null;
            if (_native is null)
                await EnsureLocalesAsync(ct).ConfigureAwait(false);
        }

        // Estos valores deben restaurarse también cuando había voz: el retorno
        // anticipado anterior dejaba velocidad/volumen/tono del usuario sin restaurar.
        // Los no finitos (NaN/infinito) vuelven al neutro del contrato en vez de
        // quedar almacenados y propagarse al motor nativo.
        _rate = Sanitize(state.Rate, 0.1, 5.0);
        _volume = Sanitize(state.Volume, 0.0, 1.0);
        _pitch = Sanitize(state.Pitch, 0.0, 2.0);
    }

    private static double Sanitize(double value, double min, double max) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : 1.0;

    // El progreso con posición lo publica ISpeechPlaybackEngine y la API de MAUI no
    // expone ninguno: se conserva el contrato sin emisión para no fingir progreso.
    public event EventHandler<SpeechProgress>? ProgressChanged
    {
        add { }
        remove { }
    }

    // Los errores sí se reenvían a quien escuche, además de propagarse al llamador.
    public event EventHandler<SpeechError>? ErrorOccurred;

    private void ReportError(string message, Exception exception)
    {
        try { ErrorOccurred?.Invoke(this, new SpeechError(Id, message, true, exception)); }
        catch { /* un suscriptor no rompe el motor */ }
    }

    private async Task EnsureLocalesAsync(CancellationToken ct)
    {
        if (_localesLoaded)
            return;

        // Una sola carga: dos primeras llamadas concurrentes poblarían el
        // Dictionary en paralelo y otra podría leerlo a medias.
        await _localesGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_localesLoaded)
                return;

            var locales = await _textToSpeech.GetLocalesAsync().ConfigureAwait(false);
            var index = 0;
            foreach (var locale in locales)
                _locales[$"{locale.Language}-{index++}"] = locale;
            _localesLoaded = true;
        }
        finally
        {
            _localesGate.Release();
        }
    }

    private async Task<Locale?> ResolveLocaleAsync(SpeechRequest request, CancellationToken ct)
    {
        await EnsureLocalesAsync(ct).ConfigureAwait(false);

        var voiceId = request.VoiceId ?? _voiceId;
        if (!string.IsNullOrWhiteSpace(voiceId) && _locales.TryGetValue(voiceId, out var byId))
            return byId;

        var culture = request.Culture;
        if (string.IsNullOrWhiteSpace(culture))
            return null;

        var prefix = culture.Split('-')[0];
        return _locales.Values.FirstOrDefault(l =>
            string.Equals(l.Language, culture, StringComparison.OrdinalIgnoreCase) ||
            l.Language.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return ValueTask.CompletedTask;

        Stop();

        // El adaptador nativo se inyecta y está registrado como singleton del
        // contenedor: lo libera el composition root, no este motor (evita el doble
        // Dispose). Aquí solo se libera lo propio. La fuente del fallback en uso
        // se libera cuando termina su última lectura; un Stop() posterior ya no
        // resucita una fuente nueva.
        _fallbackStop.Dispose();
        return ValueTask.CompletedTask;
    }
}
