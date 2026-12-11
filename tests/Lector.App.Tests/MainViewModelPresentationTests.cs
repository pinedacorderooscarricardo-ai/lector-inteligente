using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.App.Tests;

/// <summary>Propiedades de presentación de la cabecera del editor y del pie de lectura.</summary>
public class MainViewModelPresentationTests
{
    [Fact]
    public void Header_WithoutText_InvitesToPasteAndShowsWelcome()
    {
        var vm = new Harness().Create();

        Assert.Equal("Pega tu texto o código", vm.DocumentHeaderTitle);
        Assert.Equal("0 caracteres", vm.DocumentHeaderMeta);
        Assert.True(vm.ShowWelcome);
        Assert.Equal("0 palabras • 0 caracteres", vm.DocumentStatsText);
    }

    [Fact]
    public void Header_WithFreeText_ShowsUnsavedAndStats()
    {
        var vm = new Harness().Create();
        vm.Text = "uno dos tres";

        Assert.Equal("Texto sin guardar", vm.DocumentHeaderTitle);
        Assert.False(vm.ShowWelcome);
        Assert.Equal("3 palabras • 12 caracteres", vm.DocumentStatsText);
    }

    [Fact]
    public void Header_AfterImport_ShowsFileNameSizeAndFormatUntilEdited()
    {
        var harness = new Harness();
        harness.PickFile = () => Task.FromResult<string?>(@"C:\docs\notas.txt");
        harness.Documents.Importer = path =>
            new ImportedDocument(path, "notas.txt", "hola mundo", IsCode: false, Format: "txt");
        var vm = harness.Create();
        vm.ImportCommand.Execute(null);

        Assert.Equal("notas.txt", vm.DocumentHeaderTitle);
        Assert.Equal("10 B • Texto plano", vm.DocumentHeaderMeta);
        Assert.Equal("2 palabras • 10 caracteres", vm.DocumentStatsText);

        vm.Text = "hola mundo editado";
        Assert.Equal("Texto sin guardar", vm.DocumentHeaderTitle);
        Assert.Equal("18 caracteres", vm.DocumentHeaderMeta);
    }

    [Fact]
    public void WordCount_SingularUsesPalabra()
    {
        var vm = new Harness().Create();
        vm.Text = "una";

        Assert.Equal("1 palabra • 3 caracteres", vm.DocumentStatsText);
    }

    [Fact]
    public async Task Zoom_CommandsClampStepAndPersist()
    {
        var harness = new Harness();
        var vm = harness.Create();

        Assert.Equal(1.0, vm.ReaderZoom);
        Assert.Equal(16, vm.ReaderFontSize);
        Assert.Equal("100%", vm.ReaderZoomText);

        vm.ZoomInCommand.Execute(null);
        vm.ZoomInCommand.Execute(null);
        Assert.Equal(1.2, vm.ReaderZoom);
        Assert.Equal(19.2, vm.ReaderFontSize);
        Assert.Equal("120%", vm.ReaderZoomText);
        await harness.Preferences.LastWrite!;
        Assert.Contains(harness.Preferences.Writes, w => w.Key == "ReaderZoom" && (double)w.Value! == 1.2);

        for (var i = 0; i < 10; i++) vm.ZoomOutCommand.Execute(null);
        Assert.Equal(0.8, vm.ReaderZoom);

        vm.ReaderZoom = double.NaN;
        Assert.Equal(1.0, vm.ReaderZoom);
    }

    [Fact]
    public void Zoom_RestoredFromPreferences()
    {
        var harness = new Harness();
        harness.Preferences.Seed("ReaderZoom", 1.5);
        var vm = harness.Create();

        Assert.Equal(1.5, vm.ReaderZoom);
        Assert.Equal(24, vm.ReaderFontSize);
    }

    [Fact]
    public void OfflinePill_ReflectsOfflineOnly()
    {
        var vm = new Harness().Create();

        Assert.Equal("Modo Offline", vm.OfflinePillText);
        vm.OfflineOnly = false;
        Assert.Equal("Todas las voces", vm.OfflinePillText);
    }

    [Fact]
    public void ProgressText_AndHasCurrentText_FollowPlaybackState()
    {
        var harness = new Harness();
        var vm = harness.Create();

        Assert.Equal("0%", vm.ProgressText);
        Assert.False(vm.HasCurrentText);

        harness.Playback.RaiseStatus(new PlaybackStatus(PlaybackState.Playing, 1, 4, 0.25, "fragmento"));

        Assert.Equal("25%", vm.ProgressText);
        Assert.True(vm.HasCurrentText);
    }
}
