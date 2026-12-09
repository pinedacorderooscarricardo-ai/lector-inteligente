namespace Lector.Core.Audio;

/// <summary>Características básicas de un flujo WAV (canales, frecuencia y anchura de muestra).</summary>
public readonly record struct WavFormatInfo(int Channels, int SampleRate, int BitsPerSample, int FormatTag);

/// <summary>
/// Lee la cabecera <c>fmt </c> de un WAV sin alterar la posición del stream. Se usa para
/// detectar fragmentos con formatos incompatibles. El motor no concatena audio en crudo:
/// cada fragmento lo decodifica el reproductor nativo, de modo que una diferencia de
/// formato no provoca clics, pero sí debe quedar registrada y documentada.
/// </summary>
public static class WavFormatInspector
{
    /// <summary>
    /// Devuelve <c>true</c> solo si el stream es seekable y contiene una cabecera
    /// RIFF/WAVE con un bloque <c>fmt </c> coherente.
    /// </summary>
    public static bool TryRead(Stream? stream, out WavFormatInfo info)
    {
        info = default;
        if (stream is null || !stream.CanRead || !stream.CanSeek)
            return false;

        long original = 0;
        var captured = false;
        try
        {
            // La captura de la posición inicial también va dentro del try
            // principal: un stream cerrado al entrar no debe lanzar fuera.
            original = stream.Position;
            captured = true;
            var header = new byte[44];
            stream.Position = 0;
            var read = 0;
            while (read < header.Length)
            {
                var n = stream.Read(header, read, header.Length - read);
                if (n == 0)
                    return false;
                read += n;
            }

            if (read < 44 ||
                header[0] != (byte)'R' || header[1] != (byte)'I' ||
                header[2] != (byte)'F' || header[3] != (byte)'F' ||
                header[8] != (byte)'W' || header[9] != (byte)'A' ||
                header[10] != (byte)'V' || header[11] != (byte)'E' ||
                header[12] != (byte)'f' || header[13] != (byte)'m' ||
                header[14] != (byte)'t' || header[15] != (byte)' ')
                return false;

            var formatTag = ReadUInt16(header, 20);
            var channels = ReadUInt16(header, 22);
            var sampleRate = ReadInt32(header, 24);
            var bits = ReadUInt16(header, 34);

            if (channels is < 1 or > 32 || sampleRate is < 1000 or > 384000 || bits is < 8 or > 64)
                return false;

            info = new WavFormatInfo(channels, sampleRate, bits, formatTag);
            return true;
        }
        catch (NotSupportedException)
        {
            return false;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
        catch (IOException)
        {
            // Diagnóstico opcional: un error de E/S al inspeccionar la cabecera
            // nunca debe abortar la reproducción del fragmento.
            return false;
        }
        finally
        {
            if (captured)
            {
                try { stream.Position = original; }
                catch (NotSupportedException) { }
                catch (ObjectDisposedException) { }
                catch (IOException) { }
            }
        }
    }

    private static int ReadUInt16(byte[] bytes, int offset) =>
        bytes[offset] | (bytes[offset + 1] << 8);

    private static int ReadInt32(byte[] bytes, int offset) =>
        bytes[offset] | (bytes[offset + 1] << 8) | (bytes[offset + 2] << 16) | (bytes[offset + 3] << 24);
}
