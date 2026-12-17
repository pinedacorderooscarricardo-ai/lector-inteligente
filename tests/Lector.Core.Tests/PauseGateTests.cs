using Lector.Core.Speech;
using Xunit;

namespace Lector.Core.Tests;

public class PauseGateTests
{
    [Fact]
    public async Task WaitCompletesWhenGateOpens()
    {
        var gate = new PauseGate();
        gate.Close();

        var wait = gate.WaitAsync(CancellationToken.None);
        Assert.False(wait.IsCompleted);

        gate.Open();
        await wait.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task WaitHonorsCallerCancellation()
    {
        var gate = new PauseGate();
        gate.Close();
        using var cts = new CancellationTokenSource();

        var wait = gate.WaitAsync(cts.Token);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
    }

    [Fact]
    public async Task WaiterSpanningASecondCloseIsOnlyReleasedByTheCurrentOpen()
    {
        var gate = new PauseGate();
        var first = gate.Close();

        // Un waiter ya esperando cuando llega un segundo cierre: el primer
        // signal se completa, pero WaitAsync debe reesperar en el nuevo cierre.
        var wait = gate.WaitAsync(CancellationToken.None);
        Assert.False(wait.IsCompleted);

        var second = gate.Close();
        gate.OpenIfCurrent(first);

        Assert.False(wait.IsCompleted);

        gate.OpenIfCurrent(second);
        await wait.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task StaleOpenDoesNotReleaseANewerPause()
    {
        var gate = new PauseGate();
        var first = gate.Close();
        var second = gate.Close();

        // La pausa antigua falla después de que otra pausa haya cerrado la compuerta:
        // no debe abrir la compuerta vigente.
        gate.OpenIfCurrent(first);

        var wait = gate.WaitAsync(CancellationToken.None);
        Assert.False(wait.IsCompleted);

        gate.OpenIfCurrent(second);
        await wait.WaitAsync(TimeSpan.FromSeconds(2));
    }
}
