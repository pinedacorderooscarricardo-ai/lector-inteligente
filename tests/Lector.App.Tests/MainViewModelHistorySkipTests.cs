using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.App.Tests;

public class MainViewModelHistorySkipTests
{
    [Fact]
    public void ClearText_ClearsEditorAndDisablesItself()
    {
        var harness = new Harness();
        var vm = harness.Create();
        vm.Text = "Hola mundo";

        vm.ClearTextCommand.Execute(null);

        Assert.Equal(string.Empty, vm.Text);
        Assert.False(vm.ClearTextCommand.CanExecute(null));
    }

    [Fact]
    public void StatusWithPosition_FormatsElapsedAndDuration()
    {
        var harness = new Harness();
        var vm = harness.Create();

        harness.Playback.RaiseStatus(new PlaybackStatus(
            PlaybackState.Playing, 1, 4, 0.25, "fragmento",
            Position: TimeSpan.FromSeconds(75), Duration: TimeSpan.FromSeconds(600)));

        Assert.Equal("1:15", vm.PlaybackPositionText);
        Assert.Equal("10:00", vm.PlaybackDurationText);
    }

    [Fact]
    public async Task SkipCommands_ForwardAndBackwardReachPlayback()
    {
        var harness = new Harness();
        var vm = harness.Create();
        harness.Playback.State = PlaybackState.Playing;

        vm.SkipForwardCommand.Execute(null);
        vm.SkipBackwardCommand.Execute(null);

        await Wait.UntilAsync(() => harness.Playback.SkipDeltas.Count == 2);
        Assert.Equal(new[] { 1, -1 }, harness.Playback.SkipDeltas);
    }

    [Fact]
    public void Import_RecordsHistoryEntryAndShowsIt()
    {
        var harness = new Harness();
        harness.PickFile = () => Task.FromResult<string?>(@"C:\docs\notas.txt");
        harness.Documents.Importer = path => new ImportedDocument(path, "notas.txt", "contenido", IsCode: false);
        var vm = harness.Create();

        vm.ImportCommand.Execute(null);

        var entry = Assert.Single(vm.HistoryEntries);
        Assert.Equal(@"C:\docs\notas.txt", entry.SourcePath);
        Assert.Equal("notas.txt", entry.Title);
        Assert.True(vm.HasHistory);
    }

    [Fact]
    public async Task OpenHistory_ReimportsByPathIntoEditor()
    {
        var harness = new Harness();
        var entry = new ReadingHistoryEntry("1", "notas.txt", @"C:\docs\notas.txt", "txt", false, 100);
        harness.History.Entries.Add(entry);
        harness.Documents.Importer = path => new ImportedDocument(path, "notas.txt", "desde historial", IsCode: false);
        var vm = harness.Create();

        var opened = await vm.OpenHistoryEntryAsync(entry);

        Assert.True(opened);
        Assert.Equal("desde historial", vm.Text);
        Assert.Contains(@"C:\docs\notas.txt", harness.Documents.Paths);
    }

    [Fact]
    public async Task OpenHistory_MissingFile_ReportsErrorAndReturnsFalse()
    {
        var harness = new Harness();
        var entry = new ReadingHistoryEntry("1", "ido.txt", @"C:\docs\ido.txt", "txt", false, 100);
        harness.History.Entries.Add(entry);
        harness.Documents.ImportError = new FileNotFoundException("ya no está");
        var vm = harness.Create();

        var opened = await vm.OpenHistoryEntryAsync(entry);

        Assert.False(opened);
        Assert.True(vm.HasImportError);
        // UserFacingErrors redacta el detalle interno: no se muestra «ya no está».
        Assert.Contains("No se encontró el archivo", vm.HistoryStatus);
    }

    [Fact]
    public void DeleteAndClearHistory_UpdateTheList()
    {
        var harness = new Harness();
        harness.History.Entries.Add(new ReadingHistoryEntry("1", "a.txt", "a.txt", "txt", false, 200));
        harness.History.Entries.Add(new ReadingHistoryEntry("2", "b.txt", "b.txt", "txt", false, 100));
        var vm = harness.Create();
        Assert.Equal(2, vm.HistoryEntries.Count);

        vm.DeleteHistoryEntry(vm.HistoryEntries[0]);
        Assert.Single(vm.HistoryEntries);

        vm.ClearHistory();
        Assert.Empty(vm.HistoryEntries);
        Assert.False(vm.HasHistory);
    }
}
