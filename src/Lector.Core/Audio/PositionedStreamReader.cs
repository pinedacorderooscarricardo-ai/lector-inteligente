namespace Lector.Core.Audio;

/// <summary>
/// Lector posicionado sobre un <see cref="Stream"/> con la semántica de
/// <c>MediaDataSource.ReadAt</c> de Android: devuelve los bytes pedidos desde
/// una posición absoluta, rellena las lecturas parciales hasta agotar la
/// petición o el stream y devuelve -1 al llegar al final (nunca «0 bytes pero
/// hay más»). Es seguro ante llamadas concurrentes: buscar y leer es atómico.
/// </summary>
/// <remarks>
/// En un stream buscable cada lectura busca primero su posición. En uno no
/// buscable solo puede atenderse la posición secuencial siguiente: cualquier
/// otra devuelve -1 en lugar de datos incorrectos (el llamador que necesite
/// acceso aleatorio debe materializar antes el contenido, como hace la salida
/// de Android con los fragmentos no buscables). No dispone del stream salvo
/// que se le pida propiedad sobre él (<see cref="ownsStream"/>).
/// </remarks>
public sealed class PositionedStreamReader : IDisposable
{
    private readonly Stream _stream;
    private readonly bool _ownsStream;
    private readonly object _gate = new();
    private long _sequentialPosition;
    private bool _disposed;

    public PositionedStreamReader(Stream stream, bool ownsStream = false)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _ownsStream = ownsStream;
        Size = TryGetLength(stream);
    }

    /// <summary>Longitud conocida del stream, o -1 si no se puede saber.</summary>
    public long Size { get; }

    /// <summary>
    /// Lee hasta <paramref name="size"/> bytes desde <paramref name="position"/>
    /// en <paramref name="buffer"/>[<paramref name="offset"/>..]. Devuelve el
    /// número de bytes leídos, o -1 si la posición está al final o más allá,
    /// si es negativa, o si un stream no buscable no está en esa posición.
    /// </summary>
    public int ReadAt(long position, byte[] buffer, int offset, int size)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        if (offset > buffer.Length || size > buffer.Length - offset)
            throw new ArgumentOutOfRangeException(nameof(size),
                "El rango offset/size excede el búfer facilitado.");

        if (size == 0)
            return 0;
        if (position < 0)
            return -1;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_stream.CanSeek)
            {
                if (Size >= 0 && position >= Size)
                    return -1;
                _stream.Seek(position, SeekOrigin.Begin);
            }
            else if (position != _sequentialPosition)
            {
                // Sin búsqueda no hay forma honesta de atender otra posición:
                // -1 (EOF) antes que devolver bytes de otro sitio.
                return -1;
            }

            var total = 0;
            while (total < size)
            {
                var read = _stream.Read(buffer, offset + total, size - total);
                if (read <= 0)
                    break;
                total += read;
                if (!_stream.CanSeek)
                    _sequentialPosition += read;
            }

            return total == 0 ? -1 : total;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            if (_ownsStream)
                _stream.Dispose();
        }
    }

    private static long TryGetLength(Stream stream)
    {
        if (!stream.CanSeek)
            return -1;
        try
        {
            return stream.Length;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException
                                        or ObjectDisposedException or InvalidOperationException)
        {
            return -1;
        }
    }
}
