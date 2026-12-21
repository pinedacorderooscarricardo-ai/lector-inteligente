namespace Lector.Core.Speech;

/// <summary>
/// Controla cuántos fragmentos se pueden tener preparados antes de sintetizar el
/// siguiente. El canal acotado del motor es el límite duro de memoria; este controlador
/// es el límite <em>adaptativo</em>: si sintetizar es más lento que reproducir, sube el
/// objetivo para que el consumidor nunca espere; si sintetizar es más rápido, lo baja
/// para no acumular audio innecesario.
/// </summary>
/// <remarks>
/// El objetivo siempre está entre <see cref="MinTarget"/> y <see cref="MaxTarget"/>.
/// El productor espera de forma asíncrona (sin <c>Task.Delay</c>) a que el consumidor
/// libere una plaza, por lo que no se introduce ninguna pausa audible.
/// </remarks>
public sealed class AdaptivePrefetchController
{
    private const double Smoothing = 0.25;

    private readonly object _sync = new();
    private readonly int _minTarget;
    private readonly int _maxTarget;
    private int _initialTarget;
    private int _target;
    private double _smoothedRatio = -1;
    private TimeSpan _lastSynthesis = TimeSpan.Zero;
    private TimeSpan _lastPlayback = TimeSpan.Zero;
    private TaskCompletionSource? _spaceAvailable;

    public AdaptivePrefetchController(int initialTarget, int minTarget = 1, int maxTarget = 8)
    {
        if (minTarget < 1)
            throw new ArgumentOutOfRangeException(nameof(minTarget));
        if (maxTarget < minTarget)
            throw new ArgumentOutOfRangeException(nameof(maxTarget));

        _minTarget = minTarget;
        _maxTarget = maxTarget;
        _initialTarget = Math.Clamp(initialTarget, minTarget, maxTarget);
        _target = _initialTarget;
    }

    public int MinTarget => _minTarget;
    public int MaxTarget => _maxTarget;
    public int InitialTarget => _initialTarget;

    public int Target
    {
        get { lock (_sync) return _target; }
    }

    /// <summary>
    /// Devuelve una tarea completada si caben más fragmentos; si no, espera a que el
    /// consumidor retire uno o a que se cancele la lectura. El número de fragmentos en
    /// cola se consulta <em>dentro</em> del bloqueo: si se usara un valor calculado por
    /// el llamador, una consumición entre la lectura y la creación del waiter podría
    /// perderse y el productor quedaría esperando para siempre.
    /// </summary>
    public Task WaitForCapacityAsync(Func<int> queueCount, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
            return Task.FromCanceled(ct);

        TaskCompletionSource waiter;
        lock (_sync)
        {
            if (queueCount() < _target)
                return Task.CompletedTask;

            waiter = _spaceAvailable ??= NewTcs();
        }

        return waiter.Task.WaitAsync(ct);
    }

    /// <summary>El consumidor avisa de que ha retirado un fragmento de la cola.</summary>
    public void OnFragmentConsumed()
    {
        TaskCompletionSource? waiter;
        lock (_sync)
            waiter = Interlocked.Exchange(ref _spaceAvailable, null);

        waiter?.TrySetResult();
    }

    /// <summary>Registra cuánto tardó la síntesis de un fragmento.</summary>
    public void RecordSynthesis(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero)
            return;
        lock (_sync) _lastSynthesis = elapsed;
        Recompute();
    }

    /// <summary>Registra cuánto tardó en sonar un fragmento.</summary>
    public void RecordPlayback(TimeSpan elapsed)
    {
        if (elapsed <= TimeSpan.Zero)
            return;
        lock (_sync) _lastPlayback = elapsed;
        Recompute();
    }

    /// <summary>Vuelve al objetivo inicial al comenzar una lectura nueva.</summary>
    public void Reset() => Reset(_initialTarget);

    /// <summary>
    /// Reinicia la lectura con el objetivo inicial pedido por el llamador
    /// (<c>PlaybackRequest.PrefetchFragments</c>): sin esto la petición solo
    /// cambiaba la capacidad del canal y el objetivo adaptativo siempre
    /// arrancaba en el valor de construcción.
    /// </summary>
    public void Reset(int initialTarget)
    {
        TaskCompletionSource? waiter;
        lock (_sync)
        {
            _initialTarget = Math.Clamp(initialTarget, _minTarget, _maxTarget);
            _smoothedRatio = -1;
            _lastSynthesis = TimeSpan.Zero;
            _lastPlayback = TimeSpan.Zero;
            _target = _initialTarget;
            waiter = Interlocked.Exchange(ref _spaceAvailable, null);
        }
        waiter?.TrySetResult();
    }

    private void Recompute()
    {
        TaskCompletionSource? waiter = null;
        lock (_sync)
        {
            if (_lastSynthesis == TimeSpan.Zero || _lastPlayback == TimeSpan.Zero)
                return;

            var ratio = _lastSynthesis.TotalMilliseconds / _lastPlayback.TotalMilliseconds;
            _smoothedRatio = _smoothedRatio < 0
                ? ratio
                : _smoothedRatio + Smoothing * (ratio - _smoothedRatio);

            // Se necesita un búfer de al menos ceil(Ts/Tp) fragmentos para que el
            // consumidor no espere a la síntesis; se añade uno de margen cuando la
            // síntesis es más lenta que la reproducción.
            // El ratio se acota ANTES del cast a int: un valor > int.MaxValue
            // (síntesis miles de millones de veces más lenta) desbordaría a
            // int.MinValue y dejaría el objetivo en el mínimo justo cuando hace
            // falta el máximo búfer.
            var needed = (int)Math.Ceiling(Math.Min(_smoothedRatio, _maxTarget + 2.0));
            if (_smoothedRatio > 1.0)
                needed++;

            var previous = _target;
            _target = Math.Clamp(Math.Max(1, needed), _minTarget, _maxTarget);

            // Subir el objetivo crea capacidad nueva: despierta al productor que
            // estaba esperando en WaitForCapacityAsync con el objetivo anterior.
            if (_target > previous)
                waiter = Interlocked.Exchange(ref _spaceAvailable, null);
        }
        waiter?.TrySetResult();
    }

    private static TaskCompletionSource NewTcs() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}
