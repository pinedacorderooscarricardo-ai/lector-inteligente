using Lector.Cli;
using Xunit;

namespace Lector.Cli.Tests;

/// <summary>
/// El coordinador permite que el prompt de la CLI siga vivo mientras suena el audio:
/// inicia la reproducción sin bloquear y rechaza una segunda lectura simultánea.
/// </summary>
public class CliPlaybackCoordinatorTests
{
    [Fact]
    public async Task TryStart_RunsInBackgroundAndRejectsOverlap()
    {
        var coordinator = new CliPlaybackCoordinator();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Assert.True(coordinator.TryStart(async _ =>
        {
            started.TrySetResult();
            await release.Task.ConfigureAwait(false);
        }));

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(coordinator.IsBusy);

        var secondStarted = false;
        Assert.False(coordinator.TryStart(_ =>
        {
            secondStarted = true;
            return Task.CompletedTask;
        }));
        Assert.False(secondStarted);

        release.TrySetResult();
        await coordinator.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await WaitUntilAsync(() => !coordinator.IsBusy);
    }

    [Fact]
    public async Task TryStart_CanStartAgainAfterCompletion()
    {
        var coordinator = new CliPlaybackCoordinator();

        Assert.True(coordinator.TryStart(_ => Task.CompletedTask));
        await coordinator.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await WaitUntilAsync(() => !coordinator.IsBusy);

        Assert.True(coordinator.TryStart(_ => Task.CompletedTask));
        await coordinator.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task StopAsync_RequestsStopAndWaitsForPlayback()
    {
        var coordinator = new CliPlaybackCoordinator();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopCalls = 0;

        Assert.True(coordinator.TryStart(async _ =>
        {
            started.TrySetResult();
            await release.Task.ConfigureAwait(false);
        }));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var stopping = coordinator.StopAsync(() =>
        {
            Interlocked.Increment(ref stopCalls);
            release.TrySetResult();
            return Task.CompletedTask;
        });

        await stopping.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, stopCalls);
        await WaitUntilAsync(() => !coordinator.IsBusy);
    }

    [Fact]
    public async Task StopAsync_WithoutPlayback_DoesNotInvokeStop()
    {
        var coordinator = new CliPlaybackCoordinator();
        var stopCalls = 0;

        await coordinator.StopAsync(() =>
        {
            Interlocked.Increment(ref stopCalls);
            return Task.CompletedTask;
        });

        Assert.Equal(0, stopCalls);
    }

    [Fact]
    public async Task StopAsync_WithCancelledWait_StillRequestsStop()
    {
        var coordinator = new CliPlaybackCoordinator();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopCalls = 0;

        Assert.True(coordinator.TryStart(async _ =>
        {
            started.TrySetResult();
            await release.Task.ConfigureAwait(false);
        }));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await coordinator.StopAsync(() =>
        {
            Interlocked.Increment(ref stopCalls);
            return Task.CompletedTask;
        }, cts.Token);

        Assert.Equal(1, stopCalls);
        release.TrySetResult();
        await coordinator.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task FaultedOperation_IsRetainedForWaitAsyncAndCoordinatorAcceptsNewWork()
    {
        var coordinator = new CliPlaybackCoordinator();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Assert.True(coordinator.TryStart(async _ =>
        {
            started.TrySetResult();
            await release.Task.ConfigureAwait(false);
            throw new InvalidOperationException("fallo simulado de reproducción");
        }));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // La referencia a la tarea se captura antes de que falle: al liberar,
        // la operación termina en fallo y WaitAsync debe propagarlo, no
        // devolver una tarea completada en silencio.
        var pending = coordinator.WaitAsync();
        release.TrySetResult();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(coordinator.IsBusy);

        // Y el coordinador acepta trabajo nuevo tras el fallo retenido.
        Assert.True(coordinator.TryStart(_ => Task.CompletedTask));
        await coordinator.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task StopAsync_CancelsOperationThatHasNotReachedTheEngine()
    {
        var coordinator = new CliPlaybackCoordinator();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Assert.True(coordinator.TryStart(async token =>
        {
            started.TrySetResult();
            // Simula la ventana entre el arranque y la llegada al motor: sin la
            // cancelación de StopAsync, esta espera solo terminaría al liberar.
            await Task.WhenAny(Task.Delay(Timeout.InfiniteTimeSpan, token), release.Task)
                .ConfigureAwait(false);
        }));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        try
        {
            // Antes, la parada pedida en esta ventana se perdía y se esperaba a la
            // lectura completa; aquí basta con que termine rápido.
            await coordinator.StopAsync(() => Task.CompletedTask)
                .WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            release.TrySetResult();
        }

        await coordinator.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("La condición no se cumplió a tiempo.");
            await Task.Delay(10);
        }
    }
}
