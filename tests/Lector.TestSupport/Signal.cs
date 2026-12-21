namespace Lector.TestSupport;

/// <summary>
/// Señal de un solo uso basada en <see cref="TaskCompletionSource"/>: la forma
/// determinista de sincronizar una prueba con una continuación asíncrona sin
/// recurrir a <c>Task.Delay</c>. El plazo de espera solo actúa como guarda.
/// </summary>
public sealed class Signal
{
    private readonly TaskCompletionSource _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Task => _completion.Task;

    public bool IsSet => _completion.Task.IsCompleted;

    public void Set() => _completion.TrySetResult();

    public Task WaitAsync(TimeSpan? timeout = null) =>
        _completion.Task.WaitAsync(timeout ?? TestTimeouts.Unit);
}
