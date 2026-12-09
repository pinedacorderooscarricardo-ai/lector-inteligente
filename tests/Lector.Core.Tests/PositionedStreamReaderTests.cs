using Lector.Core.Audio;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// Contrato de <see cref="PositionedStreamReader"/> (el que consume el
/// ReadAt de Android): relleno de lecturas parciales, EOF = -1, streams no
/// buscables sin datos inventados y seek+read atómico ante concurrencia.
/// </summary>
public class PositionedStreamReaderTests
{
    private static byte[] Data => "ABCDEFGHIJ"u8.ToArray();

    [Fact]
    public void Seekable_ReadAtReturnsSliceAtPosition()
    {
        using var reader = new PositionedStreamReader(new MemoryStream(Data));
        var buffer = new byte[4];

        Assert.Equal(4, reader.ReadAt(2, buffer, 0, 4));
        Assert.Equal("CDEF"u8.ToArray(), buffer);
        Assert.Equal(10, reader.Size);
    }

    [Fact]
    public void Seekable_PartialReadsAreFilledUntilRequestOrEof()
    {
        // Un stream que solo entrega 1 byte por Read: ReadAt debe seguir
        // leyendo hasta llenar la petición (o agotar el stream).
        using var reader = new PositionedStreamReader(new PartialReadStream(Data, maxChunk: 1));
        var buffer = new byte[16];

        Assert.Equal(5, reader.ReadAt(3, buffer, 0, 5));
        Assert.Equal("DEFGH"u8.ToArray(), buffer[..5]);

        Assert.Equal(2, reader.ReadAt(8, buffer, 0, 5));
        Assert.Equal("IJ"u8.ToArray(), buffer[..2]);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(1000)]
    public void Seekable_PositionAtOrBeyondEofReturnsMinusOne(long position)
    {
        using var reader = new PositionedStreamReader(new MemoryStream(Data));
        Assert.Equal(-1, reader.ReadAt(position, new byte[4], 0, 4));
    }

    [Fact]
    public void NegativePositionReturnsMinusOneAndZeroSizeReturnsZero()
    {
        using var reader = new PositionedStreamReader(new MemoryStream(Data));
        Assert.Equal(-1, reader.ReadAt(-1, new byte[4], 0, 4));
        Assert.Equal(0, reader.ReadAt(0, new byte[4], 0, 0));
    }

    [Fact]
    public void InvalidRangesThrowInsteadOfReadingOutOfBounds()
    {
        using var reader = new PositionedStreamReader(new MemoryStream(Data));
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.ReadAt(0, new byte[4], -1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.ReadAt(0, new byte[4], 0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.ReadAt(0, new byte[4], 3, 2));
        Assert.Throws<ArgumentNullException>(() => reader.ReadAt(0, null!, 0, 1));
    }

    [Fact]
    public void ReadAtHonoursBufferOffset()
    {
        using var reader = new PositionedStreamReader(new MemoryStream(Data));
        var buffer = new byte[8];
        Assert.Equal(3, reader.ReadAt(0, buffer, 5, 3));
        Assert.Equal("ABC"u8.ToArray(), buffer[5..]);
    }

    [Fact]
    public void NonSeekable_SequentialReadsAdvancePosition()
    {
        using var reader = new PositionedStreamReader(new NonSeekableStream(Data));
        Assert.Equal(-1, reader.Size);

        var buffer = new byte[4];
        Assert.Equal(4, reader.ReadAt(0, buffer, 0, 4));
        Assert.Equal("ABCD"u8.ToArray(), buffer);
        Assert.Equal(4, reader.ReadAt(4, buffer, 0, 4));
        Assert.Equal("EFGH"u8.ToArray(), buffer);
        Assert.Equal(2, reader.ReadAt(8, buffer, 0, 4));
        Assert.Equal(-1, reader.ReadAt(10, buffer, 0, 4));
    }

    [Fact]
    public void NonSeekable_WrongPositionReturnsMinusOneWithoutConsuming()
    {
        using var reader = new PositionedStreamReader(new NonSeekableStream(Data));
        var buffer = new byte[4];

        // Pedir el byte 5 sin haber leído nada: no es atendible sin buscar.
        Assert.Equal(-1, reader.ReadAt(5, buffer, 0, 4));
        // La petición rechazada no consumió nada: la posición 0 sigue valiendo.
        Assert.Equal(4, reader.ReadAt(0, buffer, 0, 4));
        Assert.Equal("ABCD"u8.ToArray(), buffer);
        // Y retroceder tampoco: ya no se puede volver al principio.
        Assert.Equal(-1, reader.ReadAt(0, buffer, 0, 4));
        Assert.Equal(4, reader.ReadAt(4, buffer, 0, 4));
    }

    [Fact]
    public void ConcurrentReadAt_SeekableThreadsGetTheirOwnSlices()
    {
        using var reader = new PositionedStreamReader(new MemoryStream(Data));
        var failures = new System.Collections.Concurrent.ConcurrentQueue<string>();

        Parallel.For(0, 7, start =>
        {
            var buffer = new byte[3];
            var read = reader.ReadAt(start, buffer, 0, 3);
            var expected = Data[start..(start + 3)];
            if (read != 3 || !buffer.SequenceEqual(expected))
                failures.Enqueue($"pos {start}: read={read} bytes={Convert.ToHexString(buffer)}");
        });

        Assert.Empty(failures);
    }

    [Fact]
    public void Dispose_OnlyDisposesInnerWhenItOwnsIt()
    {
        var ownedInner = new MemoryStream(Data);
        new PositionedStreamReader(ownedInner, ownsStream: true).Dispose();
        Assert.False(ownedInner.CanRead);

        var borrowedInner = new MemoryStream(Data);
        new PositionedStreamReader(borrowedInner, ownsStream: false).Dispose();
        Assert.True(borrowedInner.CanRead);
        Assert.Equal(10, borrowedInner.Read(new byte[16], 0, 16));
    }

    [Fact]
    public void ReadAtAfterDisposeThrows()
    {
        var reader = new PositionedStreamReader(new MemoryStream(Data));
        reader.Dispose();
        Assert.Throws<ObjectDisposedException>(() => reader.ReadAt(0, new byte[1], 0, 1));
    }

    /// <summary>Stream buscable que nunca entrega más de <paramref name="maxChunk"/> bytes por Read.</summary>
    private sealed class PartialReadStream(byte[] data, int maxChunk) : MemoryStream(data)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            return base.Read(buffer, offset, Math.Min(count, maxChunk));
        }

        public override int Read(Span<byte> buffer)
        {
            return base.Read(buffer[..Math.Min(buffer.Length, maxChunk)]);
        }
    }

    /// <summary>Stream secuencial: sin búsqueda ni longitud, como un pipe.</summary>
    private sealed class NonSeekableStream(byte[] data) : Stream
    {
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var remaining = data.Length - _position;
            if (remaining <= 0)
                return 0;
            var read = Math.Min(Math.Min(count, 2), remaining);
            Array.Copy(data, _position, buffer, offset, read);
            _position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
