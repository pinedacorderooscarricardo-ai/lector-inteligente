using System.Buffers.Binary;

namespace Lector.Integration.Support;

/// <summary>
/// Utilidades para convertir capturas PCM (por ejemplo loopback WASAPI en float32
/// intercalado) a mono y para guardar evidencias WAV PCM16 pequeñas.
/// </summary>
public static class PcmCapture
{
    /// <summary>Mezcla a mono una captura float32 little-endian intercalada por canales.</summary>
    public static float[] FromFloat32Interleaved(ReadOnlySpan<byte> bytes, int channels)
    {
        if (channels <= 0)
            throw new ArgumentOutOfRangeException(nameof(channels));
        var frames = bytes.Length / (4 * channels);
        var mono = new float[frames];
        for (var frame = 0; frame < frames; frame++)
        {
            double sum = 0;
            for (var channel = 0; channel < channels; channel++)
            {
                var offset = (frame * channels + channel) * 4;
                var value = BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(offset, 4));
                sum += float.IsFinite(value) ? value : 0;
            }

            mono[frame] = (float)(sum / channels);
        }

        return mono;
    }

    /// <summary>Codifica muestras mono en un WAV PCM16 (para evidencia acotada).</summary>
    public static byte[] ToPcm16Wav(float[] monoSamples, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(monoSamples);
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate));

        var dataBytes = monoSamples.Length * 2;
        var wav = new byte[44 + dataBytes];
        "RIFF"u8.CopyTo(wav.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4, 4), 36 + dataBytes);
        "WAVE"u8.CopyTo(wav.AsSpan(8, 4));
        "fmt "u8.CopyTo(wav.AsSpan(12, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(20, 2), 1);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22, 2), 1);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28, 4), sampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(32, 2), 2);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34, 2), 16);
        "data"u8.CopyTo(wav.AsSpan(36, 4));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40, 4), dataBytes);
        for (var i = 0; i < monoSamples.Length; i++)
        {
            var sample = float.IsFinite(monoSamples[i]) ? Math.Clamp(monoSamples[i], -1f, 1f) : 0f;
            var value = (short)Math.Round(sample * short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(44 + i * 2, 2), value);
        }

        return wav;
    }

    /// <summary>
    /// Recorta una captura a la región con señal (con margen) para no almacenar
    /// silencios largos ajenos a la prueba en la evidencia de audio.
    /// </summary>
    public static float[] TrimActiveRegion(float[] samples, int sampleRate, double threshold = 0.002,
        int marginMs = 150)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var first = -1;
        var last = -1;
        for (var i = 0; i < samples.Length; i++)
        {
            if (Math.Abs(samples[i]) >= threshold)
            {
                if (first < 0) first = i;
                last = i;
            }
        }

        if (first < 0 || last < first)
            return samples;
        var margin = sampleRate * marginMs / 1000;
        var start = Math.Max(0, first - margin);
        var end = Math.Min(samples.Length, last + margin + 1);
        var result = new float[end - start];
        Array.Copy(samples, start, result, 0, result.Length);
        return result;
    }
}
