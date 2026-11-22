using System.Buffers.Binary;

namespace Lector.Core.Audio;

/// <summary>
/// Comprobación mínima de que un búfer generado contiene audio plausible.
/// No sustituye a un decodificador: distingue entre "la API devolvió un stream" y
/// "se generaron datos de audio no vacíos", que es lo que puede verificarse sin
/// depender de códecs externos. Cuando el formato es WAV se valida su cabecera.
/// La comprobación no destruye la posición del stream.
/// </summary>
public static class AudioProbe
{
    private const int HeaderLength = 16;
    private const int MaxScanLength = 4096;

    /// <summary>
    /// Devuelve <c>true</c> solo si el stream se puede leer y contiene datos de audio
    /// plausibles: longitud positiva cuando se conoce, cabecera RIFF/WAVE coherente
    /// cuando el formato es WAV, y al menos un byte distinto de cero.
    /// </summary>
    public static async Task<bool> IsPlausibleAudioAsync(Stream? audio, CancellationToken ct = default)
    {
        if (audio is null || !audio.CanRead)
            return false;

        long originalPosition = 0;
        var canRestore = false;
        if (audio.CanSeek)
        {
            if (audio.Length <= 0)
                return false;
            try
            {
                originalPosition = audio.Position;
                audio.Position = 0;
                canRestore = true;
            }
            catch (NotSupportedException) { /* stream especial: se lee desde la posición actual */ }
        }

        try
        {
            var buffer = new byte[HeaderLength];
            var read = await audio.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            if (read <= 0)
                return false;

            if (IsRiffWave(buffer, read))
            {
                if (read < HeaderLength)
                    return false;

                var riffSize = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(4, 4));
                if (riffSize < 4)
                    return false;

                var total = new byte[MaxScanLength];
                buffer.CopyTo(total, 0);
                var length = read;
                while (length < MaxScanLength)
                {
                    var more = await audio.ReadAsync(total.AsMemory(length, MaxScanLength - length), ct)
                        .ConfigureAwait(false);
                    if (more == 0)
                        break;
                    length += more;
                }

                return HasNonEmptyDataChunk(total.AsSpan(0, length));
            }

            // Formatos no WAV: solo podemos afirmar que hay datos no vacíos.
            return buffer.AsSpan(0, read).IndexOfAnyExcept((byte)0) >= 0;
        }
        finally
        {
            if (canRestore)
            {
                try { audio.Position = originalPosition; }
                catch (NotSupportedException) { }
                catch (ObjectDisposedException) { }
            }
        }
    }

    private static bool IsRiffWave(byte[] buffer, int read) =>
        read >= 12 &&
        buffer[0] == (byte)'R' && buffer[1] == (byte)'I' && buffer[2] == (byte)'F' && buffer[3] == (byte)'F' &&
        buffer[8] == (byte)'W' && buffer[9] == (byte)'A' && buffer[10] == (byte)'V' && buffer[11] == (byte)'E';

    private static bool HasNonEmptyDataChunk(ReadOnlySpan<byte> bytes)
    {
        for (var i = 0; i + 8 <= bytes.Length; i++)
        {
            if (bytes[i] != (byte)'d' || bytes[i + 1] != (byte)'a' ||
                bytes[i + 2] != (byte)'t' || bytes[i + 3] != (byte)'a')
                continue;

            var size = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(i + 4, 4));
            return size > 0;
        }

        // Cabecera WAV sin bloque de datos reconocible en el prefijo leído.
        return false;
    }
}
