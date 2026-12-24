using Lector.Core.Abstractions;
using Lector.Presentation.ViewModels;
using Xunit;

namespace Lector.App.Tests;

/// <summary>
/// Pantalla de recuperación del almacén: explica el problema de clave, aparta la
/// base sin borrarla y permite reintentar o salir sin tocar los archivos.
/// </summary>
public class StorageRecoveryViewModelTests
{
    [Fact]
    public void InitialState_ExplainsProblemAndOffersBothActions()
    {
        var recovery = new FakeStorageRecovery();
        var vm = new StorageRecoveryViewModel(recovery, _ => { });

        Assert.False(vm.IsBusy);
        Assert.False(vm.HasError);
        Assert.Equal(string.Empty, vm.ErrorMessage);
        Assert.Contains("clave", vm.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("no se borran", vm.ActionHint, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Apartar", vm.RecoverLabel, StringComparison.OrdinalIgnoreCase);
        Assert.True(vm.RecoverCommand.CanExecute(null));
        Assert.True(vm.ExitCommand.CanExecute(null));
        Assert.Equal(0, recovery.Calls);
    }

    [Fact]
    public async Task Recover_QuarantinesAndOpensAppWithThePreservedLocation()
    {
        const string location = @"C:\datos\lector.db.keymismatch-20261222";
        var recovery = new FakeStorageRecovery { Result = location };
        string? recoveredAt = null;
        var vm = new StorageRecoveryViewModel(recovery, path => recoveredAt = path);

        vm.RecoverCommand.Execute(null);

        await Wait.UntilAsync(() => recoveredAt is not null && !vm.IsBusy);
        Assert.Equal(location, recoveredAt);
        Assert.Equal(1, recovery.Calls);
        Assert.False(vm.HasError);
        Assert.Equal(string.Empty, vm.ErrorMessage);
    }

    [Fact]
    public async Task Recover_WhenQuarantineFails_ShowsErrorAndAllowsRetry()
    {
        var recovery = new FakeStorageRecovery { Error = new IOException("archivo bloqueado") };
        var recovered = 0;
        var vm = new StorageRecoveryViewModel(recovery, _ => Interlocked.Increment(ref recovered));

        vm.RecoverCommand.Execute(null);

        await Wait.UntilAsync(() => vm.HasError && !vm.IsBusy);
        Assert.Contains("No se pudo apartar la base de datos", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("No se borró nada", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, Volatile.Read(ref recovered));
        Assert.True(vm.RecoverCommand.CanExecute(null));

        recovery.Error = null;
        recovery.Result = @"C:\datos\lector.db.keymismatch-20261222";
        // El comando libera su cerrojo interno justo después del finally del
        // ViewModel: se reintenta hasta que la ejecución anterior haya terminado.
        await Wait.UntilAsync(() =>
        {
            if (Volatile.Read(ref recovered) == 0)
                vm.RecoverCommand.Execute(null);
            return Volatile.Read(ref recovered) == 1 && !vm.IsBusy;
        });
        Assert.False(vm.HasError);
        Assert.Equal(string.Empty, vm.ErrorMessage);
        Assert.Equal(2, recovery.Calls);
    }

    [Fact]
    public async Task Recover_WhenHostCannotOpenNewStore_ReportsItAfterQuarantine()
    {
        var recovery = new FakeStorageRecovery { Result = @"C:\datos\lector.db.keymismatch-20261222" };
        var vm = new StorageRecoveryViewModel(recovery,
            _ => throw new InvalidOperationException("no se pudo abrir el almacén nuevo"));

        vm.RecoverCommand.Execute(null);

        await Wait.UntilAsync(() => vm.HasError && !vm.IsBusy);
        Assert.Contains("La base se apartó", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("no se pudo abrir la aplicación", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(1, recovery.Calls);
    }

    [Fact]
    public async Task Recover_IgnoresRepeatedExecutionsWhileBusy()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recovery = new FakeStorageRecovery
        {
            Result = @"C:\datos\lector.db.keymismatch-20261222",
            Gate = gate
        };
        var recovered = 0;
        var vm = new StorageRecoveryViewModel(recovery, _ => Interlocked.Increment(ref recovered));

        vm.RecoverCommand.Execute(null);
        vm.RecoverCommand.Execute(null);

        await Wait.UntilAsync(() => recovery.Calls == 1);
        Assert.True(vm.IsBusy);
        Assert.Equal(1, recovery.Calls);
        Assert.False(vm.RecoverCommand.CanExecute(null));
        Assert.False(vm.ExitCommand.CanExecute(null));

        gate.SetResult();

        await Wait.UntilAsync(() => Volatile.Read(ref recovered) == 1 && !vm.IsBusy);
        Assert.True(vm.RecoverCommand.CanExecute(null));
        Assert.True(vm.ExitCommand.CanExecute(null));
        Assert.Equal(1, recovery.Calls);
    }

    [Fact]
    public void Exit_LeavesTheStoreUntouchedAndInvokesTheExitAction()
    {
        var recovery = new FakeStorageRecovery();
        var exits = 0;
        var vm = new StorageRecoveryViewModel(recovery, _ => { }, exit: () => exits++);

        vm.ExitCommand.Execute(null);

        Assert.Equal(1, exits);
        Assert.Equal(0, recovery.Calls);
        Assert.False(vm.HasError);
    }

    [Fact]
    public void Exit_WithoutExitAction_DoesNothing()
    {
        var vm = new StorageRecoveryViewModel(new FakeStorageRecovery(), _ => { });

        vm.ExitCommand.Execute(null);

        Assert.False(vm.HasError);
        Assert.False(vm.IsBusy);
    }

    private sealed class FakeStorageRecovery : IStorageRecovery
    {
        private int _calls;

        public string Result { get; set; } = string.Empty;
        public Exception? Error { get; set; }
        public TaskCompletionSource? Gate { get; set; }
        public int Calls => Volatile.Read(ref _calls);

        public string QuarantineUnreadableStore()
        {
            Interlocked.Increment(ref _calls);
            Gate?.Task.GetAwaiter().GetResult();
            if (Error is not null)
                throw Error;
            return Result;
        }
    }
}
