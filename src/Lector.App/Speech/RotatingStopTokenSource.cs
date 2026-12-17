namespace Lector.App.Speech;

/// <summary>
/// Fuente de cancelación rotativa con un solo dueño (<see cref="Stop"/>): cada
/// parada cancela la fuente vigente y crea una nueva para las operaciones
/// siguientes, sin recrear el sintetizador. Es el patrón que
/// <c>WindowsSpeechSynthesizer</c> ya aplicaba a mano y que el fallback de MAUI
/// aplicaba sin protección: allí <c>Stop()</c> liberaba la fuente anterior
/// mientras una síntesis directa podía estar creando su token enlazado con ella,
/// y la operación fallaba con <see cref="ObjectDisposedException"/> en vez de
/// cancelarse.
/// </summary>
/// <remarks>
/// Una operación toma una <see cref="Lease"/> (token capturado + uso registrado)
/// antes de crear su token enlazado. Una fuente retirada no se libera hasta que
/// ninguna operación la está usando: así ningún token enlazado se crea sobre una
/// fuente liberada. Tras <see cref="Dispose"/> no se resucita la fuente:
/// <see cref="Stop"/> tardíos son no-op y <see cref="Acquire"/> lanza
/// <see cref="ObjectDisposedException"/> limpiamente.
/// </remarks>
internal sealed class RotatingStopTokenSource : IDisposable
{
    private readonly object _sync = new();
    private readonly List<CancellationTokenSource> _retired = new();
    private CancellationTokenSource? _current = new();
    private int _users;
    private bool _disposed;

    /// <summary>
    /// Captura atómicamente el token vigente y registra el uso. El llamador debe
    /// liberar la <see cref="Lease"/> al terminar: hasta entonces la fuente
    /// capturada no se libera aunque se retire con <see cref="Stop"/>.
    /// </summary>
    public Lease Acquire()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _users++;
            return new Lease(this, _current!);
        }
    }

    /// <summary>
    /// Cancela la fuente vigente y rota a una nueva. Sin operaciones en curso la
    /// fuente anterior se libera al momento; si las hay, se retira y la libera la
    /// última <see cref="Lease"/> que la tenga capturada.
    /// </summary>
    public void Stop()
    {
        CancellationTokenSource previous;
        bool disposeNow;
        lock (_sync)
        {
            if (_disposed || _current is null)
                return;
            previous = _current;
            _current = new CancellationTokenSource();
            disposeNow = _users == 0;
            if (!disposeNow)
                _retired.Add(previous);
        }

        try { previous.Cancel(); }
        catch (ObjectDisposedException) { }
        if (disposeNow)
            previous.Dispose();
    }

    private void Release()
    {
        CancellationTokenSource[]? retired = null;
        lock (_sync)
        {
            _users--;
            if (_users == 0 && _retired.Count > 0)
            {
                retired = _retired.ToArray();
                _retired.Clear();
            }
        }

        if (retired is not null)
        {
            foreach (var source in retired)
                source.Dispose();
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? current;
        CancellationTokenSource[]? drained = null;
        lock (_sync)
        {
            if (_disposed)
                return;
            _disposed = true;
            current = _current;
            _current = null;
            if (_users == 0)
            {
                drained = _retired.ToArray();
                _retired.Clear();
            }
            else if (current is not null)
            {
                // En uso: la libera la última Lease (Release drena _retired).
                _retired.Add(current);
            }
        }

        try { current?.Cancel(); }
        catch (ObjectDisposedException) { }

        if (drained is not null)
        {
            foreach (var source in drained)
                source.Dispose();
            current?.Dispose();
        }
    }

    /// <summary>Uso registrado de una fuente capturada; ver <see cref="Acquire"/>.</summary>
    public sealed class Lease : IDisposable
    {
        private RotatingStopTokenSource? _owner;
        private readonly CancellationTokenSource _source;

        internal Lease(RotatingStopTokenSource owner, CancellationTokenSource source)
        {
            _owner = owner;
            _source = source;
        }

        /// <summary>Token de la fuente capturada, viva mientras no se libere esta lease.</summary>
        public CancellationToken Token => _source.Token;

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.Release();
        }
    }
}
