using Lector.Shared.Models;
using Xunit;

namespace Lector.App.Tests;

public class MainViewModelImportTests
{
    [Fact]
    public void Import_Success_UpdatesTextStatusAndCodeModeWithoutPersisting()
    {
        var harness = new Harness();
        harness.PickFile = () => Task.FromResult<string?>(@"C:\docs\Programa.cs");
        harness.Documents.Importer = path =>
            new ImportedDocument(path, "Programa.cs", "class X {}", IsCode: true);
        var vm = harness.Create();

        vm.ImportCommand.Execute(null);

        Assert.Equal("class X {}", vm.Text);
        Assert.True(vm.CodeModeEnabled);
        Assert.Equal("Importado: Programa.cs", vm.Status);
        Assert.False(vm.HasImportError);
        // Mostrar el modo del documento no debe persistir el modo del usuario.
        Assert.DoesNotContain(harness.Preferences.Writes, w => w.Key == "CodeModeEnabled");
    }

    [Fact]
    public void Import_Error_SetsImportErrorAndStatus()
    {
        var harness = new Harness();
        harness.PickFile = () => Task.FromResult<string?>(@"C:\docs\roto.txt");
        harness.Documents.ImportError = new InvalidDataException("Formato no soportado");
        var vm = harness.Create();

        vm.ImportCommand.Execute(null);

        Assert.True(vm.HasImportError);
        Assert.Equal("No se pudo importar: Formato no soportado", vm.ImportError);
        Assert.Equal(vm.ImportError, vm.Status);
    }

    [Fact]
    public void Import_SuccessAfterError_ClearsImportError()
    {
        var harness = new Harness();
        harness.PickFile = () => Task.FromResult<string?>("doc.txt");
        harness.Documents.ImportError = new IOException("disco");
        var vm = harness.Create();
        vm.ImportCommand.Execute(null);
        Assert.True(vm.HasImportError);

        harness.Documents.ImportError = null;
        harness.Documents.Importer = path =>
            new ImportedDocument(path, "doc.txt", "contenido", IsCode: false);
        vm.ImportCommand.Execute(null);

        Assert.False(vm.HasImportError);
        Assert.Equal(string.Empty, vm.ImportError);
    }

    [Fact]
    public void Import_Cancelled_LeavesStateUntouched()
    {
        var harness = new Harness();
        harness.PickFile = () => Task.FromResult<string?>(null);
        var vm = harness.Create();
        vm.Text = "previo";

        vm.ImportCommand.Execute(null);

        Assert.Equal("previo", vm.Text);
        Assert.False(vm.HasImportError);
        Assert.Empty(harness.Documents.Paths);
    }

    [Fact]
    public async Task Import_InProgress_SetsBusyAndDisablesCommands()
    {
        var harness = new Harness();
        var gate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.PickFile = () => gate.Task;
        harness.Documents.Importer = path =>
            new ImportedDocument(path, "doc.txt", "texto", IsCode: false);
        var vm = harness.Create();

        vm.ImportCommand.Execute(null);

        Assert.True(vm.IsBusy);
        Assert.False(vm.ImportCommand.CanExecute(null));
        Assert.False(vm.RefreshVoicesCommand.CanExecute(null));

        gate.SetResult("doc.txt");
        await Wait.UntilAsync(() => !vm.IsBusy && vm.Text == "texto");
        Assert.True(vm.ImportCommand.CanExecute(null));
    }

    [Fact]
    public void ImportedFile_IsUsedAsSourceFileNameUntilTextIsEdited()
    {
        var harness = new Harness();
        harness.PickFile = () => Task.FromResult<string?>(@"C:\docs\Programa.cs");
        harness.Documents.Importer = path =>
            new ImportedDocument(path, "Programa.cs", "class X {}", IsCode: true);
        var vm = harness.Create();
        vm.ImportCommand.Execute(null);

        vm.PlayCommand.Execute(null);
        Assert.Equal("Programa.cs", Assert.Single(harness.CodeEngine.SeenOptions)!.FileName);

        vm.Text = "class Y {}";
        vm.PlayCommand.Execute(null);
        Assert.Null(harness.CodeEngine.SeenOptions[^1]!.FileName);
    }

    [Fact]
    public void Paste_WithText_ReplacesText()
    {
        var harness = new Harness();
        harness.PasteText = () => Task.FromResult<string?>("pegado");
        var vm = harness.Create();

        vm.PasteCommand.Execute(null);

        Assert.Equal("pegado", vm.Text);
    }

    [Fact]
    public void Paste_OversizedText_IsTruncatedWithNotice()
    {
        var harness = new Harness();
        harness.PasteText = () => Task.FromResult<string?>(new string('a', 5_000_001));
        var vm = harness.Create();

        vm.PasteCommand.Execute(null);

        Assert.Equal(5_000_000, vm.Text.Length);
        Assert.Contains("recortado", vm.Status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void Paste_WithoutUsefulText_KeepsCurrentText(string? pasted)
    {
        var harness = new Harness();
        harness.PasteText = () => Task.FromResult(pasted);
        var vm = harness.Create();
        vm.Text = "actual";

        vm.PasteCommand.Execute(null);

        Assert.Equal("actual", vm.Text);
    }
}
