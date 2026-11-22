using System.Text;
using Lector.Core.Audio;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// El probe no es un decodificador, pero sí debe distinguir "hubo respuesta de API"
/// de "se generaron datos de audio plausibles".
/// </summary>
public class AudioProbeTests
{
    [Fact]
    public async Task NullOrUnreadableStream_IsRejected()
    {
        Assert.False(await AudioProbe.IsPlausibleAudioAsync(null));
        using var writeOnly = new MemoryStream();
        writeOnly.Dispose();
        Assert.False(await AudioProbe.IsPlausibleAudioAsync(writeOnly));
    }

    [Fact]
    public async Task EmptyStream_IsRejected()
    {
        using var audio = new MemoryStream(Array.Empty<byte>());
        Assert.False(await AudioProbe.IsPlausibleAudioAsync(audio));
    }

    [Fact]
    public async Task ZeroFilledStream_IsRejected()
    {
        using var audio = new MemoryStream(new byte[64]);
        Assert.False(await AudioProbe.IsPlausibleAudioAsync(audio));
    }

    [Fact]
    public async Task NonEmptyNonWavStream_IsAccepted()
    {
        using var audio = new MemoryStream(new byte[] { 1, 2, 3 });
        Assert.True(await AudioProbe.IsPlausibleAudioAsync(audio));
    }

    [Fact]
    public async Task ValidWav_IsAccepted()
    {
        using var audio = new MemoryStream(ValidWav());
        Assert.True(await AudioProbe.IsPlausibleAudioAsync(audio));
        Assert.Equal(0, audio.Position); // el rewind deja el stream listo para el llamador
    }

    [Theory]
    [InlineData("RIFF----WAVEfmt ")] // tamaño RIFF no numérico y sin bloque data
    [InlineData("RIFF\0\0\0\0WAVEfmt ")] // tamaño RIFF inválido
    public async Task CorruptWavHeader_IsRejected(string header)
    {
        var bytes = Encoding.ASCII.GetBytes(header).Concat(new byte[32]).ToArray();
        using var audio = new MemoryStream(bytes);
        Assert.False(await AudioProbe.IsPlausibleAudioAsync(audio));
    }

    [Fact]
    public async Task WavWithoutDataChunk_IsRejected()
    {
        var bytes = Encoding.ASCII.GetBytes("RIFF\x24\x00\x00\x00WAVEfmt \x10\x00\x00\x00")
            .Concat(new byte[32]).ToArray();
        using var audio = new MemoryStream(bytes);
        Assert.False(await AudioProbe.IsPlausibleAudioAsync(audio));
    }

    [Fact]
    public async Task CallerCancellation_IsPropagated()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var audio = new MemoryStream(ValidWav());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => AudioProbe.IsPlausibleAudioAsync(audio, cts.Token));
    }

    private static byte[] ValidWav(int samples = 8)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        var dataSize = samples * 2;
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataSize);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(8000);
        writer.Write(8000 * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataSize);
        for (var i = 0; i < samples; i++)
            writer.Write((short)(i % 2 == 0 ? 500 : -500));
        writer.Flush();
        return stream.ToArray();
    }
}
