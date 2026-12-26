#if WINDOWS
using System.Globalization;
using System.Speech.Synthesis;
using Lector.Core.Abstractions;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Windows.Media.SpeechSynthesis;
using SapiSynthesizer = System.Speech.Synthesis.SpeechSynthesizer;
using WinRtSynthesizer = Windows.Media.SpeechSynthesis.SpeechSynthesizer;

namespace Lector.App.Speech;

/// <summary>
/// Sintetizador local de Windows. Usa la API WinRT
/// (<c>Windows.Media.SpeechSynthesis</c>) cuando está disponible y, si la
/// activación falla (p. ej. LTSC 2019 sin voces OneCore, error 0x800455A0),
/// cae a SAPI 5 (<c>System.Speech</c>), que conserva las voces clásicas
/// instaladas. El respaldo se crea de forma perezosa: un equipo sin motor de
/// voz ya no tumba la aplicación al arrancar; el catálogo informa del error.
/// </summary>
public sealed class WindowsSpeechSynthesizer : IPlatformAudioSynthesizer, IAsyncDisposable, ISpeechEngineStateKeeper
{
    public const string EngineId = "windows-local";

    private static readonly TimeSpan DisposeGateTimeout = TimeSpan.FromSeconds(2);
    private readonly SemaphoreSlim _gate = new(1, 1);
    // Misma rotación de token de parada que el fallback de MAUI
    // (RotatingStopTokenSource): este adaptador la aplicaba a mano con una lista
    // de fuentes retiradas; ahora comparte la única implementación probada.
    private readonly RotatingStopTokenSource _stopTokens = new();
    private WinRtSynthesizer? _winrt;
    private SapiSynthesizer? _sapi;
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
            try
            {
                if (_winrt is not null)
                    return _winrt.Voice?.Id ?? _voiceId;
                if (_sapi is not null)
                    return _sapi.Voice?.Name ?? _voiceId;
            }
            catch (ObjectDisposedException) { return _voiceId; }
            catch (Exception) { return _voiceId; }
            return _voiceId;
        }
    }

    public double Volume => _volume;

    public async Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureBackend();
            if (_winrt is not null)
                return WinRtSynthesizer.AllVoices.Select(MapWinRtVoice).ToArray();

            return _sapi!.GetInstalledVoices()
                .Where(v => v.Enabled)
                .Select(v => MapSapiVoice(v.VoiceInfo))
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
            EnsureBackend();
            if (_winrt is not null)
            {
                var selected = WinRtSynthesizer.AllVoices.FirstOrDefault(v =>
                    string.Equals(v.Id, voiceId, StringComparison.OrdinalIgnoreCase));
                if (selected is null)
                    throw new NotSupportedException(
                        $"La voz '{voiceId}' no está instalada en este dispositivo.");

                _winrt.Voice = selected;
                _voiceId = selected.Id;
                return;
            }

            var sapiVoice = FindSapiVoice(voiceId);
            if (sapiVoice is null)
                throw new NotSupportedException(
                    $"La voz '{voiceId}' no está instalada en este dispositivo.");

            _sapi!.SelectVoice(sapiVoice.VoiceInfo.Name);
            _voiceId = sapiVoice.VoiceInfo.Name;
        }
        finally
        {
            PlatformGate.ReleaseQuietly(_gate);
        }
    }

    public async Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        CancellationTokenSource? linked = null;
        RotatingStopTokenSource.Lease? stopLease = null;
        try
        {
            EnsureBackend();
            stopLease = _stopTokens.Acquire();
            linked = CancellationTokenSource.CreateLinkedTokenSource(ct, stopLease.Token);

            if (_winrt is not null)
            {
                ApplyWinRtVoice(request.VoiceId, request.Culture);
                ConfigureWinRtOptions();

                var stream = await _winrt
                    .SynthesizeTextToStreamAsync(request.Text)
                    .AsTask(linked.Token)
                    .ConfigureAwait(false);

                // El stream WinRT se adapta a System.IO.Stream sin copiar el búfer.
                return stream.AsStream();
            }

            ApplySapiVoice(request.VoiceId, request.Culture);
            ConfigureSapiOptions();
            return await SynthesizeWithSapiAsync(request.Text, linked.Token).ConfigureAwait(false);
        }
        finally
        {
            linked?.Dispose();
            // Al liberar la lease se liberan las fuentes retiradas si ya no
            // queda ninguna síntesis usando sus tokens (RotatingStopTokenSource).
            stopLease?.Dispose();
            PlatformGate.ReleaseQuietly(_gate);
        }
    }

    public async Task SpeakAsync(SpeechRequest request, CancellationToken ct = default)
    {
        await using var output = new WindowsAudioOutput();
        await using var audio = await SynthesizeAsync(request, ct).ConfigureAwait(false);
        await output.PlayAsync(audio, ct).ConfigureAwait(false);
    }

    // Ignora valores no finitos (NaN/infinito) en vez de almacenarlos: Math.Clamp
    // deja pasar NaN y lo propagaba a las opciones nativas y al estado capturado.
    public void SetRate(double rate)
    {
        if (double.IsFinite(rate))
            _rate = Math.Clamp(rate, 0.1, 5.0);
    }

    public void SetVolume(double volume)
    {
        if (double.IsFinite(volume))
            _volume = Math.Clamp(volume, 0.0, 1.0);
    }

    public void SetPitch(double pitch)
    {
        if (double.IsFinite(pitch))
            _pitch = Math.Clamp(pitch, 0.0, 2.0);
    }

    /// <summary>Cancela la síntesis en curso sin recrear el sintetizador.</summary>
    public void Stop()
    {
        _stopTokens.Stop();

        // SAPI no observa el token: se le pide cancelar explícitamente.
        if (_sapi is not null)
        {
            try { _sapi.SpeakAsyncCancelAll(); }
            catch (Exception) { /* el motor pudo liberarse en paralelo */ }
        }
    }

    public SpeechEngineState CaptureState() =>
        new(CurrentVoiceId, _rate, _volume, _pitch);

    public async Task RestoreStateAsync(SpeechEngineState state, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Revalidación dentro de la sección crítica: una espera que despierta
            // justo cuando el motor se libera o la cancelación llega no debe tocar
            // un sintetizador ya liberado ni aplicar un estado parcial.
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            ct.ThrowIfCancellationRequested();
            // Los parámetros se asignan ya bajo la compuerta: fuera, una síntesis
            // en curso podría leerlos a medias vía Configure*Options. Si ct se
            // cancela esperando, el estado anterior queda intacto (restauración
            // atómica en vez de aplicada a medias). Los no finitos vuelven al
            // valor neutro del contrato en vez de llegar a WinRT/SAPI como NaN.
            _rate = Sanitize(state.Rate, 0.1, 5.0);
            _volume = Sanitize(state.Volume, 0.0, 1.0);
            _pitch = Sanitize(state.Pitch, 0.0, 2.0);
            EnsureBackend();
            if (!string.IsNullOrWhiteSpace(state.VoiceId))
            {
                if (_winrt is not null)
                {
                    var selected = WinRtSynthesizer.AllVoices.FirstOrDefault(v =>
                        string.Equals(v.Id, state.VoiceId, StringComparison.OrdinalIgnoreCase));
                    if (selected is not null)
                    {
                        _winrt.Voice = selected;
                        _voiceId = selected.Id;
                    }
                }
                else
                {
                    var selected = FindSapiVoice(state.VoiceId);
                    if (selected is not null)
                    {
                        _sapi!.SelectVoice(selected.VoiceInfo.Name);
                        _voiceId = selected.VoiceInfo.Name;
                    }
                }
            }

            if (_winrt is not null)
                ConfigureWinRtOptions();
            else
                ConfigureSapiOptions();
        }
        finally
        {
            PlatformGate.ReleaseQuietly(_gate);
        }
    }

    /// <summary>Valor finito acotado al rango del contrato; no finito → neutro (1.0).</summary>
    private static double Sanitize(double value, double min, double max) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : 1.0;

    /// <summary>
    /// Crea el motor en el primer uso, nunca en el constructor: en equipos sin
    /// voces OneCore la activación WinRT lanza 0x800455A0 y antes eso ocurría
    /// dentro de la resolución de dependencias, tumbando el arranque de WinUI.
    /// </summary>
    private void EnsureBackend()
    {
        if (_winrt is not null || _sapi is not null)
            return;

        try
        {
            _winrt = new WinRtSynthesizer();
            return;
        }
        catch (Exception winrtError)
        {
            try
            {
                _sapi = new SapiSynthesizer();
            }
            catch (Exception sapiError)
            {
                throw new NotSupportedException(
                    "Este equipo no tiene un motor de síntesis de voz utilizable. " +
                    "Instala las voces de Windows en Configuración > Hora e idioma > Voz.",
                    new AggregateException(winrtError, sapiError));
            }
        }
    }

    private void ConfigureWinRtOptions()
    {
        var options = _winrt!.Options;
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

    private void ConfigureSapiOptions()
    {
        // SAPI usa Rate -10..10 (0 = normal) y Volume 0..100. La escala de la app
        // es 0.1..5 con 1.0 neutral, así que 1.0 -> 0 y 5.0 -> 10.
        _sapi!.Rate = (int)Math.Clamp(Math.Round((_rate - 1.0) * 10.0), -10, 10);
        _sapi.Volume = (int)Math.Clamp(Math.Round(_volume * 100.0), 0, 100);
        // SAPI no expone tono; se conserva en el estado para capturarlo/restaurarlo.
    }

    private void ApplyWinRtVoice(string? requestVoiceId = null, string? culture = null)
    {
        var id = requestVoiceId ?? _voiceId;
        VoiceInformation? selected = null;

        if (!string.IsNullOrWhiteSpace(id))
            selected = WinRtSynthesizer.AllVoices.FirstOrDefault(v =>
                string.Equals(v.Id, id, StringComparison.OrdinalIgnoreCase));

        if (selected is null && !string.IsNullOrWhiteSpace(culture))
        {
            var prefix = culture.Split('-')[0];
            selected = WinRtSynthesizer.AllVoices.FirstOrDefault(v =>
                string.Equals(v.Language, culture, StringComparison.OrdinalIgnoreCase) ||
                v.Language.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }

        if (selected is not null)
            _winrt!.Voice = selected;
    }

    private void ApplySapiVoice(string? requestVoiceId, string? culture)
    {
        var id = requestVoiceId ?? _voiceId;
        InstalledVoice? selected = null;

        if (!string.IsNullOrWhiteSpace(id))
            selected = FindSapiVoice(id);

        if (selected is null && !string.IsNullOrWhiteSpace(culture))
        {
            var prefix = culture.Split('-')[0];
            selected = _sapi!.GetInstalledVoices().FirstOrDefault(v =>
                v.Enabled &&
                (string.Equals(v.VoiceInfo.Culture?.Name, culture, StringComparison.OrdinalIgnoreCase) ||
                 (v.VoiceInfo.Culture?.Name?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ?? false)));
        }

        if (selected is not null)
            _sapi!.SelectVoice(selected.VoiceInfo.Name);
    }

    private InstalledVoice? FindSapiVoice(string voiceId) =>
        _sapi!.GetInstalledVoices().FirstOrDefault(v =>
            v.Enabled && string.Equals(v.VoiceInfo.Name, voiceId, StringComparison.OrdinalIgnoreCase));

    private async Task<Stream> SynthesizeWithSapiAsync(string text, CancellationToken ct)
    {
        var sapi = _sapi!;
        var memory = new MemoryStream();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        void OnSpeakCompleted(object? sender, SpeakCompletedEventArgs e)
        {
            if (e.Error is not null && !e.Cancelled)
                completion.TrySetException(e.Error);
            else if (e.Cancelled)
                completion.TrySetCanceled();
            else
                completion.TrySetResult();
        }

        sapi.SpeakCompleted += OnSpeakCompleted;
        try
        {
            sapi.SetOutputToWaveStream(memory);
            sapi.SpeakAsync(text);

            using var registration = ct.Register(() =>
            {
                // Solo se pide a SAPI que cancele; la tarea la completa
                // SpeakCompleted (con e.Cancelled). Completarla aquí devolvía el
                // control antes de que SAPI terminara su prompt y la síntesis
                // siguiente sobre el sintetizador compartido se cancelaba.
                try { sapi.SpeakAsyncCancelAll(); }
                catch (ObjectDisposedException) { }
            });

            await completion.Task.ConfigureAwait(false);
            memory.Position = 0;
            return memory;
        }
        catch
        {
            memory.Dispose();
            throw;
        }
        finally
        {
            sapi.SpeakCompleted -= OnSpeakCompleted;
            try { sapi.SetOutputToNull(); }
            catch (Exception) { /* el sintetizador pudo liberarse en paralelo */ }
        }
    }

    private SpeechVoice MapWinRtVoice(VoiceInformation v) =>
        new(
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
            RequiresInternet: false);

    private SpeechVoice MapSapiVoice(VoiceInfo v)
    {
        var culture = v.Culture?.Name ?? string.Empty;
        return new SpeechVoice(
            Id: v.Name,
            Name: v.Name,
            Culture: culture,
            DisplayName: v.Name,
            IsOffline: !v.Name.Contains("Online", StringComparison.OrdinalIgnoreCase),
            Gender: v.Gender switch
            {
                System.Speech.Synthesis.VoiceGender.Male => Lector.Shared.Enums.VoiceGender.Male,
                System.Speech.Synthesis.VoiceGender.Female => Lector.Shared.Enums.VoiceGender.Female,
                _ => Lector.Shared.Enums.VoiceGender.Neutral
            },
            IsNeural: false,
            EngineId: EngineId,
            Language: string.IsNullOrWhiteSpace(culture) ? string.Empty : DisplayLanguage(culture),
            Platform: Platform,
            IsInstalled: true,
            IsDownloaded: true,
            // El nombre «Online» de SAPI es solo una pista para excluirla del modo
            // sin conexión; la certificación como local siempre exige la síntesis
            // de prueba real de VoiceManager.
            NameIndicatesOnline: v.Name.Contains("Online", StringComparison.OrdinalIgnoreCase));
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

        // Espera acotada, como en Android: una síntesis colgada en el nativo no
        // debe eternizar el cierre. Agotado el plazo se liberan los sintetizadores
        // igualmente; la operación en curso falla con ObjectDisposedException en
        // vez de colgar el proceso, y su liberación de la compuerta es segura
        // (PlatformGate.ReleaseQuietly).
        bool acquired;
        try { acquired = await _gate.WaitAsync(DisposeGateTimeout).ConfigureAwait(false); }
        catch (ObjectDisposedException) { acquired = false; }
        try
        {
            // No se recrea el sintetizador: eso dejaría una instancia viva sin Liberar
            // justo al disponer del motor.
            _winrt?.Dispose();
            _sapi?.Dispose();
        }
        finally
        {
            if (acquired)
                PlatformGate.ReleaseQuietly(_gate);
            _gate.Dispose();
        }

        _stopTokens.Dispose();
    }
}
#endif
