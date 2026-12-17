using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.App.Tests;

/// <summary>
/// Ciclo de vida y anti-duplicado del ViewModel: Dispose desuscribe y cancela,
/// y un comando asíncrono en vuelo ignora ejecuciones repetidas.
/// </summary>
public class MainViewModelLifecycleTests
{
    [Fact]
    public void Dispose_UnsubscribesCatalogAndPlaybackEvents()
    {
        var harness = new Harness();
        var vm = harness.Create();
        var statusBefore = vm.Status;

        vm.Dispose();

        harness.Playback.RaiseStatus(
            new PlaybackStatus(PlaybackState.Playing, 0, 2, 0.5, "fragmento"));
        harness.Playback.RaiseError(new SpeechError("engine", "Fallo de audio", true));
        harness.Catalog.RaiseError(new SpeechError("catalog", "Fallo de catálogo", false));

        Assert.Equal(statusBefore, vm.Status);
        Assert.Equal(0, vm.Progress);
        Assert.Equal(string.Empty, vm.CurrentText);
    }

    [Fact]
    public void Dispose_IsIdempotentAndSuppressesPropertyChanged()
    {
        var vm = new Harness().Create();
        var notifications = 0;
        vm.PropertyChanged += (_, _) => notifications++;

        vm.Dispose();
        vm.Dispose();

        vm.Text = "después del cierre";
        Assert.Equal("después del cierre", vm.Text);
        Assert.Equal(0, notifications);
    }

    [Fact]
    public async Task Dispose_CancelsInFlightVoiceLoad()
    {
        var harness = new Harness();
        harness.Catalog.Voices = new[] { VoiceFactory.Create("v1", "Ana") };
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Catalog.GetVoicesGate = gate;
        var vm = harness.Create();

        var loading = vm.LoadVoicesAsync();
        vm.Dispose();
        gate.SetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => loading.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Empty(vm.Voices);
    }

    [Fact]
    public async Task Dispose_CancelsInFlightImport()
    {
        var harness = new Harness();
        var gate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pickCalls = 0;
        harness.PickFile = () =>
        {
            Interlocked.Increment(ref pickCalls);
            return gate.Task;
        };
        var vm = harness.Create();

        vm.ImportCommand.Execute(null);
        Assert.True(vm.IsBusy);
        Assert.Equal(1, pickCalls);

        vm.Dispose();
        gate.SetResult("doc.txt");

        await Wait.UntilAsync(() => !vm.IsBusy);
        Assert.Equal("Operación cancelada.", vm.Status);
        Assert.Equal(string.Empty, vm.Text);
    }

    [Fact]
    public async Task ImportCommand_DoubleExecuteWhileRunning_PicksFileOnce()
    {
        var harness = new Harness();
        var gate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pickCalls = 0;
        harness.PickFile = () =>
        {
            Interlocked.Increment(ref pickCalls);
            return gate.Task;
        };
        harness.Documents.Importer = path =>
            new ImportedDocument(path, "doc.txt", "texto", IsCode: false);
        var vm = harness.Create();

        vm.ImportCommand.Execute(null);
        vm.ImportCommand.Execute(null);

        Assert.Equal(1, pickCalls);
        Assert.True(vm.IsBusy);

        gate.SetResult("doc.txt");
        await Wait.UntilAsync(() => !vm.IsBusy && vm.Text == "texto");
        Assert.Equal("Importado: doc.txt", vm.Status);
    }

    [Fact]
    public void PlayCommand_DoubleExecuteWhileRunning_SendsOneRequest()
    {
        var harness = new Harness();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Playback.PlayGate = gate;
        var vm = harness.Create();
        vm.Text = "hola";

        vm.PlayCommand.Execute(null);
        vm.PlayCommand.Execute(null);

        Assert.Single(harness.Playback.PlayRequests);

        gate.SetResult();
    }

    [Fact]
    public void PlayCommand_AfterCompletion_CanRunAgain()
    {
        var harness = new Harness();
        var vm = harness.Create();
        vm.Text = "hola";

        vm.PlayCommand.Execute(null);
        vm.PlayCommand.Execute(null);

        Assert.Equal(2, harness.Playback.PlayRequests.Count);
    }

    [Fact]
    public void PasteFailure_IsReportedAsStatusWithoutThrowing()
    {
        var harness = new Harness();
        harness.PasteText = () =>
            Task.FromException<string?>(new InvalidOperationException("portapapeles caído"));
        var vm = harness.Create();
        vm.Text = "actual";

        vm.PasteCommand.Execute(null);

        Assert.StartsWith("Error:", vm.Status);
        Assert.Contains("La operación no se pudo completar.", vm.Status);
        Assert.Equal("actual", vm.Text);
    }

    [Fact]
    public void RefreshVoicesCommand_DoubleExecuteWhileRunning_QueriesOnce()
    {
        var harness = new Harness();
        harness.Catalog.Voices = new[] { VoiceFactory.Create("v1", "Ana") };
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Catalog.GetVoicesGate = gate;
        var vm = harness.Create();

        vm.RefreshVoicesCommand.Execute(null);
        vm.RefreshVoicesCommand.Execute(null);

        Assert.Equal(1, harness.Catalog.GetVoicesCalls);
        Assert.True(vm.IsBusy);

        gate.SetResult();
    }
}
