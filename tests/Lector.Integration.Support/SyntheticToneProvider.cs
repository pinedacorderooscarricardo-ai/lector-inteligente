using System.Buffers.Binary;
using System.Collections.Concurrent;
using Lector.Core.Abstractions;
using Lector.Core.Audio;
using Lector.Shared.Enums;
using Lector.Shared.Models;

namespace Lector.Integration.Support;

/// <summary>
/// Proveedor de señal sintética para las pruebas de integración de clase A
/// (cualquier máquina, sin TTS del sistema). NO es un proveedor TTS real ni se
/// presenta como tal: genera un tono PCM WAV determinista por texto/voz para
/// poder validar de forma objetiva el pipeline real del motor (segmentación,
/// cola, pausa, saltos, cancelación y ausencia de pérdidas/duplicaciones).
/// Los proveedores reales se prueban en los proyectos Windows (SAPI/WinRT) y
/// Android (TextToSpeech), nunca con esta clase.
/// </summary>
public sealed class SyntheticToneProvider : ISpeechEngine
{
    private const int FadeMs = 5;
    private readonly int _sampleRate;
    private readonly double _millisecondsPerCharacter;
    private readonly int _minDurationMs;
    private readonly int _maxDurationMs;
    private readonly object _sync = new();
    private readonly List<SpeechRequest> _synthesized = new();
    private readonly List<SpeechRequest> _spoken = new();
    private readonly List<CancellationTokenSource> _stopSources = new();
    private readonly SpeechVoice[] _voices;
    private CancellationTokenSource _stopSource = new();
    private string? _voiceId;
    private double _rate = 1.0;
    private double _volume = 1.0;
    private double _pitch = 1.0;
    private int _disposed;

    public SyntheticToneProvider(int sampleRate = 16_000, double millisecondsPerCharacter = 18,
        int minDurationMs = 100, int maxDurationMs = 4_000, int maxUtteranceLength = int.MaxValue)
    {
        if (sampleRate < 8_000)
            throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (millisecondsPerCharacter <= 0)
            throw new ArgumentOutOfRangeException(nameof(millisecondsPerCharacter));
        if (minDurationMs <= 0 || maxDurationMs < minDurationMs)
            throw new ArgumentOutOfRangeException(nameof(minDurationMs));

        _sampleRate = sampleRate;
        _millisecondsPerCharacter = millisecondsPerCharacter;
        _minDurationMs = minDurationMs;
        _maxDurationMs = maxDurationMs;
        MaxUtteranceLength = maxUtteranceLength;
        _voices =
        [
            new SpeechVoice("synthetic-es", "Voz sintética ES", "es-ES", "Sintética ES",
                IsOffline: true, EngineId: Id, Platform: "Prueba", IsInstalled: true,
                IsDownloaded: true, RequiresInternet: false),
            new SpeechVoice("synthetic-en", "Voz sintética EN", "en-US", "Sintética EN",
                IsOffline: true, EngineId: Id, Platform: "Prueba", IsInstalled: true,
                IsDownloaded: true, RequiresInternet: false)
        ];
        _voiceId = _voices[0].Id;
    }

    public string Id => "synthetic-tone";
    public string DisplayName => "Proveedor sintético de prueba (no TTS real)";
    public string Platform => "Prueba (clase A)";
    public bool RequiresInternet => false;
    public string? CurrentVoiceId => Volatile.Read(ref _voiceId);
    public int MaxUtteranceLength { get; }
    public int SampleRate => _sampleRate;
    public double CurrentRate => Volatile.Read(ref _rate);
    public double CurrentVolume => Volatile.Read(ref _volume);
    public double CurrentPitch => Volatile.Read(ref _pitch);

    /// <summary>
    /// Si se asigna un directorio, la síntesis entrega <see cref="TempAudioFileStream"/>
    /// sobre un WAV temporal (igual que el adaptador Android) para validar la
    /// liberación de temporales a través del motor real.
    /// </summary>
    public string? TempDirectory { get; set; }

    public Func<SpeechRequest, CancellationToken, Task>? SynthesizeHook { get; set; }
    public Func<SpeechRequest, CancellationToken, Task>? SpeakHook { get; set; }
    public int StopCalls => Volatile.Read(ref _stopCalls);
    private int _stopCalls;

    public IReadOnlyList<SpeechRequest> SynthesizedRequests
    {
        get { lock (_sync) return _synthesized.ToArray(); }
    }

    public IReadOnlyList<SpeechRequest> SpokenRequests
    {
        get { lock (_sync) return _spoken.ToArray(); }
    }

    public async Task<IReadOnlyList<SpeechVoice>> GetAvailableVoicesAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        await Task.Yield();
        ct.ThrowIfCancellationRequested();
        return _voices;
    }

    public async Task SelectVoiceAsync(string voiceId, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        await Task.Yield();
        ct.ThrowIfCancellationRequested();
        if (!_voices.Any(v => string.Equals(v.Id, voiceId, StringComparison.OrdinalIgnoreCase)))
            throw new NotSupportedException($"La voz '{voiceId}' no está instalada en este proveedor sintético.");
        Volatile.Write(ref _voiceId, voiceId);
    }

    public async Task<Stream> SynthesizeAsync(SpeechRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ThrowIfDisposed();
        request.Validate();
        using var linked = CreateLinked(ct);
        linked.Token.ThrowIfCancellationRequested();

        if (SynthesizeHook is { } hook)
            await hook(request, linked.Token).ConfigureAwait(false);
        linked.Token.ThrowIfCancellationRequested();

        var bytes = Render(request, linked.Token);
        lock (_sync)
            _synthesized.Add(request);
        if (TempDirectory is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"lector-tts-{Guid.NewGuid():N}.wav");
            File.WriteAllBytes(path, bytes);
            try
            {
                return new TempAudioFileStream(path);
            }
            catch
            {
                try { File.Delete(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                throw;
            }
        }

        return new MemoryStream(bytes, writable: false);
    }

    public async Task SpeakAsync(SpeechRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ThrowIfDisposed();
        request.Validate();
        using var linked = CreateLinked(ct);
        linked.Token.ThrowIfCancellationRequested();

        if (SpeakHook is { } hook)
            await hook(request, linked.Token).ConfigureAwait(false);
        linked.Token.ThrowIfCancellationRequested();
        lock (_sync)
            _spoken.Add(request);
    }

    public void SetRate(double rate)
    {
        if (double.IsFinite(rate))
            Volatile.Write(ref _rate, Math.Clamp(rate, 0.1, 5.0));
    }

    public void SetVolume(double volume)
    {
        if (double.IsFinite(volume))
            Volatile.Write(ref _volume, Math.Clamp(volume, 0.0, 1.0));
    }

    public void SetPitch(double pitch)
    {
        if (double.IsFinite(pitch))
            Volatile.Write(ref _pitch, Math.Clamp(pitch, 0.0, 2.0));
    }

    /// <summary>
    /// Señal determinista por (texto, voz, pitch): frecuencia y duración derivadas
    /// del contenido. Dos textos distintos producen PCM distinto (hash distinto),
    /// lo que permite detectar duplicaciones o pérdidas en la secuencia reproducida.
    /// </summary>
    public byte[] Render(SpeechRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        var voice = request.VoiceId ?? CurrentVoiceId ?? _voices[0].Id;
        var durationMs = Math.Clamp(
            (int)Math.Round(request.Text.Length * _millisecondsPerCharacter / request.Rate),
            _minDurationMs, _maxDurationMs);
        var frames = (int)((long)_sampleRate * durationMs / 1000);
        var frequency = 180.0 + StableHash(request.Text) % 700;
        if (string.Equals(voice, "synthetic-en", StringComparison.OrdinalIgnoreCase))
            frequency *= 1.3;
        frequency *= 0.5 + 0.5 * request.Pitch;
        var amplitude = Math.Clamp(request.Volume, 0.0, 1.0) * 0.45;
        var fadeFrames = Math.Min(frames / 2, _sampleRate * FadeMs / 1000);

        var dataBytes = frames * 2;
        var wav = new byte[44 + dataBytes];
        WriteWavHeader(wav, _sampleRate, channels: 1, bitsPerSample: 16, dataBytes);
        for (var frame = 0; frame < frames; frame++)
        {
            ct.ThrowIfCancellationRequested();
            var envelope = 1.0;
            if (fadeFrames > 0)
            {
                if (frame < fadeFrames)
                    envelope = frame / (double)fadeFrames;
                else if (frame >= frames - fadeFrames)
                    envelope = (frames - 1 - frame) / (double)fadeFrames;
            }

            var sample = amplitude * envelope * Math.Sin(2 * Math.PI * frequency * frame / _sampleRate);
            var value = (short)Math.Round(Math.Clamp(sample, -1.0, 1.0) * short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(44 + frame * 2, 2), value);
        }

        return wav;
    }

    private CancellationTokenSource CreateLinked(CancellationToken ct)
    {
        lock (_sync)
            return CancellationTokenSource.CreateLinkedTokenSource(ct, _stopSource.Token);
    }

    public void Stop()
    {
        Interlocked.Increment(ref _stopCalls);
        CancellationTokenSource? toCancel;
        lock (_sync)
        {
            if (_disposed != 0)
                return;
            toCancel = _stopSource;
            _stopSource = new CancellationTokenSource();
            _stopSources.Add(_stopSource);
        }

        try { toCancel.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    public event EventHandler<SpeechProgress>? ProgressChanged
    {
        add { }
        remove { }
    }

    public event EventHandler<SpeechError>? ErrorOccurred
    {
        add { }
        remove { }
    }

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return ValueTask.CompletedTask;

        List<CancellationTokenSource> sources;
        lock (_sync)
        {
            sources = new List<CancellationTokenSource>(_stopSources) { _stopSource };
            _stopSources.Clear();
        }

        foreach (var source in sources)
        {
            try { source.Cancel(); }
            catch (ObjectDisposedException) { }
            source.Dispose();
        }

        return ValueTask.CompletedTask;
    }

    private static int StableHash(string text)
    {
        unchecked
        {
            uint hash = 2166136261;
            foreach (var ch in text)
            {
                hash ^= ch;
                hash *= 16777619;
            }

            return (int)(hash & 0x7FFFFFFF);
        }
    }

    private static void WriteWavHeader(byte[] buffer, int sampleRate, int channels, int bitsPerSample, int dataBytes)
    {
        "RIFF"u8.CopyTo(buffer.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(4, 4), 36 + dataBytes);
        "WAVE"u8.CopyTo(buffer.AsSpan(8, 4));
        "fmt "u8.CopyTo(buffer.AsSpan(12, 4));
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(20, 2), 1);
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(22, 2), (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(24, 4), sampleRate);
        var byteRate = sampleRate * channels * bitsPerSample / 8;
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(28, 4), byteRate);
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(32, 2), (short)(channels * bitsPerSample / 8));
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(34, 2), (short)bitsPerSample);
        "data"u8.CopyTo(buffer.AsSpan(36, 4));
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(40, 4), dataBytes);
    }
}
