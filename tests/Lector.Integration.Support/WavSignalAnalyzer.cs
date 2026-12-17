using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Lector.Integration.Support;

/// <summary>
/// Métricas objetivas de una señal PCM ya decodificada a mono en coma flotante
/// (rango nominal [-1, 1]). No evalúa calidad perceptual ni inteligibilidad:
/// solo existencia de señal, duración, silencios y proporción de voz/tono.
/// </summary>
public sealed record SignalMetrics(
    TimeSpan Duration,
    double Peak,
    double Rms,
    double NonSilentRatio,
    TimeSpan LeadingSilence,
    TimeSpan TrailingSilence,
    TimeSpan MaxInternalSilence,
    int ActiveRegions)
{
    /// <summary>Hay señal si el pico supera -40 dBFS y existe al menos un tramo activo.</summary>
    public bool HasSignal => Peak >= 0.01 && ActiveRegions > 0;
}

/// <summary>Resultado del análisis de un WAV: formato, PCM decodificado y métricas.</summary>
public sealed record WavAudio(
    int FormatTag,
    int Channels,
    int SampleRate,
    int BitsPerSample,
    int DataBytes,
    int Frames,
    TimeSpan Duration,
    string PcmSha256,
    float[] MonoSamples,
    SignalMetrics Metrics,
    byte[] Data)
{
    public int BytesPerSample => BitsPerSample / 8;
}

/// <summary>
/// Analizador WAV/PCM propio de las pruebas de integración (sin depender de códecs
/// externos para el análisis): lee RIFF/WAVE, extrae las muestras PCM (8/16/24/32
/// enteros o float32) y calcula métricas objetivas sobre ventanas de 20 ms.
/// Los umbrales de silencio son configurables; el valor por defecto (-46 dBFS
/// aproximados, RMS de ventana &lt; 0.005) separa silencio digital de voz real.
/// </summary>
public static class WavSignalAnalyzer
{
    public const double DefaultSilenceThreshold = 0.005;
    public const int DefaultWindowMs = 20;

    /// <summary>Analiza un WAV completo. Lanza <see cref="InvalidDataException"/> si no es PCM soportado.</summary>
    public static WavAudio Analyze(byte[] wav, double silenceThreshold = DefaultSilenceThreshold,
        int windowMs = DefaultWindowMs)
    {
        ArgumentNullException.ThrowIfNull(wav);
        if (!TryParse(wav, out var audio, out var error))
            throw new InvalidDataException(error);
        return AnalyzeParsed(audio!, silenceThreshold, windowMs);
    }

    /// <summary>Intenta interpretar el búfer como WAV PCM; no lanza por datos inválidos.</summary>
    public static bool TryParse(byte[]? bytes, out WavAudio? audio, out string error)
    {
        audio = null;
        error = string.Empty;
        if (bytes is null)
        {
            error = "Búfer nulo.";
            return false;
        }

        if (bytes.Length < 12 || !HasTag(bytes, 0, "RIFF") || !HasTag(bytes, 8, "WAVE"))
        {
            error = $"No es RIFF/WAVE (cabecera: {Preview(bytes)}).";
            return false;
        }

        int formatTag = 0, channels = 0, sampleRate = 0, bitsPerSample = 0, blockAlign = 0;
        var hasFormat = false;
        var dataOffset = -1;
        var dataLength = 0;

        var position = 12;
        while (position + 8 <= bytes.Length)
        {
            var size = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(position + 4, 4));
            var body = position + 8;
            var available = bytes.Length - body;
            if (size > int.MaxValue || (int)size > available)
            {
                // Un bloque truncado se rechaza salvo que sea el data final incompleto;
                // para análisis objetivo preferimos fallar de forma explícita.
                error = $"Bloque '{Preview(bytes, position, 4)}' truncado (declara {size} bytes, quedan {available}).";
                return false;
            }

            if (HasTag(bytes, position, "fmt "))
            {
                if (size < 16)
                {
                    error = "Bloque fmt demasiado corto.";
                    return false;
                }

                formatTag = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(body, 2));
                channels = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(body + 2, 2));
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(body + 4, 4));
                blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(body + 12, 2));
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(body + 14, 2));
                if (formatTag == 0xFFFE && size >= 40)
                {
                    // WAVE_FORMAT_EXTENSIBLE: el subformato real está en los dos
                    // primeros bytes del GUID SubFormat.
                    formatTag = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(body + 24, 2));
                }

                hasFormat = true;
            }
            else if (HasTag(bytes, position, "data"))
            {
                dataOffset = body;
                dataLength = (int)size;
            }

            var advance = (long)body + size + (size & 1);
            if (advance > bytes.Length)
                break;
            position = (int)advance;
        }

        if (!hasFormat)
        {
            error = "Falta el bloque fmt.";
            return false;
        }

        if (dataOffset < 0)
        {
            error = "Falta el bloque data.";
            return false;
        }

        if (channels <= 0 || sampleRate <= 0 || bitsPerSample <= 0)
        {
            error = $"Formato inválido: canales={channels}, rate={sampleRate}, bits={bitsPerSample}.";
            return false;
        }

        var bytesPerSample = bitsPerSample / 8;
        if (bitsPerSample % 8 != 0 || bytesPerSample == 0)
        {
            error = $"Anchura de muestra no soportada: {bitsPerSample} bits.";
            return false;
        }

        var frameBytes = channels * bytesPerSample;
        if (blockAlign != 0 && blockAlign != frameBytes)
            frameBytes = blockAlign;
        if (frameBytes <= 0)
        {
            error = "blockAlign inválido.";
            return false;
        }

        if (formatTag != 1 && formatTag != 3)
        {
            error = $"Formato WAV no PCM soportado: tag={formatTag}.";
            return false;
        }

        if (formatTag == 3 && bitsPerSample != 32)
        {
            error = $"Float WAV de {bitsPerSample} bits no soportado.";
            return false;
        }

        if (formatTag == 1 && bitsPerSample is not (8 or 16 or 24 or 32))
        {
            error = $"PCM entero de {bitsPerSample} bits no soportado.";
            return false;
        }

        var frames = dataLength / frameBytes;
        if (frames <= 0)
        {
            error = "El bloque data no contiene muestras completas.";
            return false;
        }

        var data = new byte[dataLength];
        Buffer.BlockCopy(bytes, dataOffset, data, 0, dataLength);
        var samples = new float[frames];
        var sampleBytes = frameBytes / channels;

        for (var frame = 0; frame < frames; frame++)
        {
            var frameStart = frame * frameBytes;
            double sum = 0;
            for (var channel = 0; channel < channels; channel++)
            {
                var offset = frameStart + channel * sampleBytes;
                sum += DecodeSample(data.AsSpan(offset, sampleBytes), formatTag, bitsPerSample);
            }

            samples[frame] = (float)(sum / channels);
        }

        var duration = TimeSpan.FromSeconds(frames / (double)sampleRate);
        var hash = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        var emptyMetrics = new SignalMetrics(duration, 0, 0, 0, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, 0);
        audio = new WavAudio(formatTag, channels, sampleRate, bitsPerSample, dataLength, frames,
            duration, hash, samples, emptyMetrics, data);
        return true;
    }

    /// <summary>Analiza una lista de WAV ya parseados y calcula las métricas sobre la señal.</summary>
    public static WavAudio AnalyzeParsed(WavAudio audio, double silenceThreshold = DefaultSilenceThreshold,
        int windowMs = DefaultWindowMs)
    {
        ArgumentNullException.ThrowIfNull(audio);
        var metrics = PcmSignalAnalyzer.Analyze(audio.MonoSamples, audio.SampleRate, silenceThreshold, windowMs);
        return audio with { Metrics = metrics };
    }

    /// <summary>Concatena el PCM mono de varios WAV que deben compartir formato y frecuencia.</summary>
    public static float[] ConcatenateMono(IReadOnlyList<WavAudio> parts, out int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Count == 0)
            throw new ArgumentException("Se requiere al menos un WAV.", nameof(parts));

        sampleRate = parts[0].SampleRate;
        var total = 0;
        foreach (var part in parts)
        {
            if (part.SampleRate != sampleRate || part.Channels != parts[0].Channels ||
                part.BitsPerSample != parts[0].BitsPerSample || part.FormatTag != parts[0].FormatTag)
            {
                throw new InvalidDataException(
                    $"Los fragmentos no comparten formato WAV: {parts[0].FormatTag}/{parts[0].Channels}ch/" +
                    $"{parts[0].SampleRate}Hz/{parts[0].BitsPerSample}b frente a " +
                    $"{part.FormatTag}/{part.Channels}ch/{part.SampleRate}Hz/{part.BitsPerSample}b.");
            }

            total += part.MonoSamples.Length;
        }

        var result = new float[total];
        var cursor = 0;
        foreach (var part in parts)
        {
            Array.Copy(part.MonoSamples, 0, result, cursor, part.MonoSamples.Length);
            cursor += part.MonoSamples.Length;
        }

        return result;
    }

    private static double DecodeSample(ReadOnlySpan<byte> bytes, int formatTag, int bitsPerSample)
    {
        if (formatTag == 3)
            return BinaryPrimitives.ReadSingleLittleEndian(bytes);

        switch (bitsPerSample)
        {
            case 8:
                return (bytes[0] - 128) / 128.0;
            case 16:
                return BinaryPrimitives.ReadInt16LittleEndian(bytes) / 32768.0;
            case 24:
            {
                var value = bytes[0] | (bytes[1] << 8) | (bytes[2] << 16);
                if ((value & 0x800000) != 0)
                    value |= unchecked((int)0xFF000000);
                return value / 8388608.0;
            }
            case 32:
                return BinaryPrimitives.ReadInt32LittleEndian(bytes) / 2147483648.0;
            default:
                throw new InvalidDataException($"Anchura PCM no soportada: {bitsPerSample} bits.");
        }
    }

    private static bool HasTag(byte[] bytes, int offset, string tag)
    {
        if (offset < 0 || offset + 4 > bytes.Length || tag.Length != 4)
            return false;
        return bytes[offset] == (byte)tag[0] && bytes[offset + 1] == (byte)tag[1] &&
               bytes[offset + 2] == (byte)tag[2] && bytes[offset + 3] == (byte)tag[3];
    }

    private static string Preview(byte[] bytes, int offset = 0, int count = 12)
    {
        var length = Math.Min(count, Math.Max(0, bytes.Length - offset));
        if (length <= 0)
            return string.Empty;
        var builder = new StringBuilder(length);
        for (var i = 0; i < length; i++)
        {
            var value = bytes[offset + i];
            builder.Append(value is >= 32 and < 127 ? (char)value : '.');
        }

        return builder.ToString();
    }
}

/// <summary>Métricas sobre muestras PCM flotantes (también usadas para captura loopback).</summary>
public static class PcmSignalAnalyzer
{
    public static SignalMetrics Analyze(float[] monoSamples, int sampleRate,
        double silenceThreshold = WavSignalAnalyzer.DefaultSilenceThreshold,
        int windowMs = WavSignalAnalyzer.DefaultWindowMs)
    {
        ArgumentNullException.ThrowIfNull(monoSamples);
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (windowMs <= 0)
            throw new ArgumentOutOfRangeException(nameof(windowMs));
        if (silenceThreshold < 0)
            throw new ArgumentOutOfRangeException(nameof(silenceThreshold));

        if (monoSamples.Length == 0)
            return new SignalMetrics(TimeSpan.Zero, 0, 0, 0, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, 0);

        double peak = 0;
        double squareSum = 0;
        foreach (var sample in monoSamples)
        {
            var finite = float.IsFinite(sample) ? sample : 0f;
            var magnitude = Math.Abs(finite);
            if (magnitude > peak)
                peak = magnitude;
            squareSum += (double)finite * finite;
        }

        var rms = Math.Sqrt(squareSum / monoSamples.Length);
        var windowFrames = Math.Max(1, sampleRate * windowMs / 1000);
        var windowCount = (monoSamples.Length + windowFrames - 1) / windowFrames;
        var silent = new bool[windowCount];
        var silentCount = 0;
        for (var window = 0; window < windowCount; window++)
        {
            var start = window * windowFrames;
            var end = Math.Min(monoSamples.Length, start + windowFrames);
            var frames = end - start;
            double windowSquares = 0;
            for (var i = start; i < end; i++)
            {
                var value = float.IsFinite(monoSamples[i]) ? monoSamples[i] : 0f;
                windowSquares += (double)value * value;
            }

            var windowRms = Math.Sqrt(windowSquares / frames);
            var isSilent = windowRms < silenceThreshold;
            silent[window] = isSilent;
            if (isSilent)
                silentCount++;
        }

        var firstActive = Array.IndexOf(silent, false);
        var windowDuration = TimeSpan.FromSeconds(windowFrames / (double)sampleRate);
        if (firstActive < 0)
        {
            return new SignalMetrics(
                TimeSpan.FromSeconds(monoSamples.Length / (double)sampleRate),
                peak, rms, 0,
                TimeSpan.FromSeconds(monoSamples.Length / (double)sampleRate),
                TimeSpan.Zero, TimeSpan.Zero, 0);
        }

        var lastActive = Array.LastIndexOf(silent, false);
        var leading = TimeSpan.FromTicks(windowDuration.Ticks * firstActive);
        var trailingWindows = windowCount - 1 - lastActive;
        var trailing = TimeSpan.FromTicks(windowDuration.Ticks * trailingWindows);

        var maxInternalRun = 0;
        var currentRun = 0;
        var activeRegions = 0;
        var previousActive = false;
        for (var i = firstActive; i <= lastActive; i++)
        {
            if (silent[i])
            {
                currentRun++;
                if (currentRun > maxInternalRun)
                    maxInternalRun = currentRun;
            }
            else
            {
                currentRun = 0;
                if (!previousActive)
                    activeRegions++;
                previousActive = true;
            }
        }

        var activeWindows = windowCount - silentCount;
        return new SignalMetrics(
            TimeSpan.FromSeconds(monoSamples.Length / (double)sampleRate),
            peak,
            rms,
            activeWindows / (double)windowCount,
            leading,
            trailing,
            TimeSpan.FromTicks(windowDuration.Ticks * maxInternalRun),
            activeRegions);
    }
}
