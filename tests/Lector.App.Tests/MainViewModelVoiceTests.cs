using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.App.Tests;

public class MainViewModelVoiceTests
{
    [Fact]
    public async Task LoadVoices_RestoresPersistedVoiceAndAppliesItWithoutRewritingStore()
    {
        var harness = new Harness();
        harness.Catalog.Voices = new[]
        {
            VoiceFactory.Create("v1", "Ana"),
            VoiceFactory.Create("v2", "Beto")
        };
        harness.Catalog.DefaultVoiceId = "v2";
        var vm = harness.Create();

        await vm.LoadVoicesAsync();

        Assert.Equal(2, vm.Voices.Count);
        Assert.Equal("v2", vm.SelectedVoiceOption!.VoiceId);
        Assert.Equal("2 voz/voces disponibles.", vm.VoiceStatus);
        // La voz restaurada queda aplicada en el motor desde el arranque, pero
        // sin reescribir lo persistido (conservaría el perfil activo intacto).
        var selection = Assert.Single(harness.Catalog.Selections);
        Assert.Equal("v2", selection.Voice.Voice.Id);
        Assert.False(selection.Persist);
    }

    [Fact]
    public async Task LoadVoices_PlaybackStartedDuringEnumeration_DiscardsResult()
    {
        var harness = new Harness();
        harness.Catalog.Voices = new[] { VoiceFactory.Create("v1", "Ana") };
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Catalog.GetVoicesGate = gate;
        var vm = harness.Create();

        var loading = vm.LoadVoicesAsync();
        harness.Playback.State = PlaybackState.Playing;
        gate.SetResult();
        await loading;

        // Empezar a leer durante la enumeración no debe reconfigurar la voz
        // ni el selector a mitad de lectura.
        Assert.Empty(vm.Voices);
        Assert.Null(vm.SelectedVoiceOption);
        Assert.Equal("Detén la lectura para actualizar las voces.", vm.VoiceStatus);
        Assert.Empty(harness.Catalog.Selections);
    }

    [Fact]
    public async Task LoadVoices_WithoutPersistedVoice_SelectsFirstAndSaysSo()
    {
        var harness = new Harness();
        harness.Catalog.Voices = new[]
        {
            VoiceFactory.Create("v1", "Ana"),
            VoiceFactory.Create("v2", "Beto")
        };
        var vm = harness.Create();

        await vm.LoadVoicesAsync();

        Assert.Equal("v1", vm.SelectedVoiceOption!.VoiceId);
        Assert.Contains("Se seleccionó la primera de forma automática.", vm.VoiceStatus);
    }

    [Fact]
    public async Task LoadVoices_OfflineOnly_FiltersAndReloadsWhenDisabled()
    {
        var harness = new Harness();
        harness.Catalog.Voices = new[]
        {
            VoiceFactory.Create("local", "Local", offline: true),
            VoiceFactory.Create("nube", "Nube", offline: false,
                state: VoiceAvailabilityState.RequiresInternet)
        };
        var vm = harness.Create();

        await vm.LoadVoicesAsync();
        Assert.Single(vm.Voices);

        vm.OfflineOnly = false;

        // El setter relanza la carga en segundo plano; con fakes síncronos termina
        // antes de volver, así que no hace falta esperar.
        Assert.Equal(2, vm.Voices.Count);
        Assert.Equal(2, harness.Catalog.GetVoicesCalls);
        Assert.Contains(harness.Preferences.Writes,
            w => w.Key == "OfflineVoicesOnly" && Equals(w.Value, false));
    }

    [Fact]
    public async Task LoadVoices_OnlyLoadsOnceUnlessForced()
    {
        var harness = new Harness();
        harness.Catalog.Voices = new[] { VoiceFactory.Create("v1", "Ana") };
        var vm = harness.Create();

        await vm.LoadVoicesAsync();
        await vm.LoadVoicesAsync();
        Assert.Equal(1, harness.Catalog.GetVoicesCalls);
        Assert.Equal(0, harness.Catalog.InvalidateCalls);

        await vm.LoadVoicesAsync(forceRefresh: true);
        Assert.Equal(2, harness.Catalog.GetVoicesCalls);
        Assert.Equal(1, harness.Catalog.InvalidateCalls);
    }

    [Fact]
    public async Task LoadVoices_WhilePlaying_IsBlockedWithExplanation()
    {
        var harness = new Harness();
        harness.Catalog.Voices = new[] { VoiceFactory.Create("v1", "Ana") };
        harness.Playback.State = PlaybackState.Playing;
        var vm = harness.Create();

        await vm.LoadVoicesAsync();

        Assert.Equal(0, harness.Catalog.GetVoicesCalls);
        Assert.Equal("Detén la lectura para actualizar las voces.", vm.VoiceStatus);
    }

    [Fact]
    public async Task LoadVoices_CatalogFailure_ReportsVoiceStatus()
    {
        var harness = new Harness();
        harness.Catalog.GetVoicesError = new InvalidOperationException("motor caído");
        var vm = harness.Create();

        await vm.LoadVoicesAsync();

        Assert.Contains("No se pudieron enumerar las voces", vm.VoiceStatus);
        Assert.Contains("La operación no se pudo completar.", vm.VoiceStatus);
    }

    [Fact]
    public async Task LoadVoices_MissingPersistedVoice_ClearsDefaultAndProposesAlternative()
    {
        var harness = new Harness();
        harness.Catalog.Voices = new[]
        {
            VoiceFactory.Create("v1", "Ana"),
            VoiceFactory.Create("v2", "Beto")
        };
        harness.Catalog.DefaultVoiceId = "voz-desinstalada";
        var vm = harness.Create();

        await vm.LoadVoicesAsync();

        Assert.Equal(1, harness.Catalog.ClearDefaultCalls);
        Assert.Equal("La voz guardada ya no está instalada. Se propone una alternativa.", vm.VoiceStatus);
        Assert.Equal("v1", vm.SelectedVoiceOption!.VoiceId);
        // La alternativa propuesta queda persistida: el próximo arranque ya
        // no repite la reconciliación.
        var selection = Assert.Single(harness.Catalog.Selections);
        Assert.Equal("v1", selection.Voice.Voice.Id);
        Assert.True(selection.Persist);
    }

    [Fact]
    public async Task LoadVoices_PersistedVoiceNotOffline_ProposesLocalAlternative()
    {
        var harness = new Harness();
        harness.Catalog.Voices = new[]
        {
            VoiceFactory.Create("local", "Local", offline: true),
            VoiceFactory.Create("nube", "Nube", offline: false,
                state: VoiceAvailabilityState.RequiresInternet)
        };
        harness.Catalog.DefaultVoiceId = "nube";
        var vm = harness.Create();

        await vm.LoadVoicesAsync();

        Assert.Equal(0, harness.Catalog.ClearDefaultCalls);
        Assert.Equal("La voz guardada no funciona sin conexión. Se propone una alternativa local.",
            vm.VoiceStatus);
        Assert.Equal("local", vm.SelectedVoiceOption!.VoiceId);
        // Igual que en el caso anterior: la alternativa local se persiste.
        var selection = Assert.Single(harness.Catalog.Selections);
        Assert.Equal("local", selection.Voice.Voice.Id);
        Assert.True(selection.Persist);
    }

    [Fact]
    public async Task LoadVoices_ConcurrentCalls_ShareOneCatalogQuery()
    {
        var harness = new Harness();
        harness.Catalog.Voices = new[] { VoiceFactory.Create("v1", "Ana") };
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Catalog.GetVoicesGate = gate;
        var vm = harness.Create();

        var first = vm.LoadVoicesAsync();
        var second = vm.LoadVoicesAsync();
        gate.SetResult();

        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, harness.Catalog.GetVoicesCalls);
        Assert.Single(vm.Voices);
    }

    [Fact]
    public void SelectedVoice_AppliesThroughCatalogWithOfflineRequirement()
    {
        var harness = new Harness();
        var vm = harness.Create();
        var option = VoiceFactory.Option("v1", "Ana");

        vm.SelectedVoiceOption = option;

        var selection = Assert.Single(harness.Catalog.Selections);
        Assert.Equal("v1", selection.Voice.Voice.Id);
        Assert.True(selection.RequireVerified);
        Assert.True(selection.Persist);
        Assert.Equal($"Voz aplicada: {option.Label}", vm.VoiceStatus);
    }

    [Fact]
    public void SelectedVoice_WhenOfflineOnlyDisabled_DoesNotRequireVerification()
    {
        var harness = new Harness();
        var vm = harness.Create();
        vm.OfflineOnly = false;

        vm.SelectedVoiceOption = VoiceFactory.Option("v1", "Ana");

        Assert.False(Assert.Single(harness.Catalog.Selections).RequireVerified);
    }

    [Fact]
    public void SelectedVoice_CatalogFailure_ReportsVoiceStatus()
    {
        var harness = new Harness();
        harness.Catalog.SelectError = new InvalidOperationException("voz ocupada");
        var vm = harness.Create();

        vm.SelectedVoiceOption = VoiceFactory.Option("v1", "Ana");

        Assert.Contains("No se pudo aplicar la voz seleccionada", vm.VoiceStatus);
        // La voz que no se pudo aplicar no debe quedar seleccionada: al
        // reproducir se usaría (en silencio) otra distinta de la mostrada.
        Assert.Null(vm.SelectedVoiceOption);
    }

    [Fact]
    public async Task SelectedVoice_WhilePlaying_IsRejectedAndReverted()
    {
        var harness = new Harness();
        harness.Catalog.Voices = new[]
        {
            VoiceFactory.Create("v1", "Ana"),
            VoiceFactory.Create("v2", "Beto")
        };
        var vm = harness.Create();
        await vm.LoadVoicesAsync();
        var first = vm.SelectedVoiceOption;
        Assert.Equal("v1", first!.VoiceId);
        harness.Catalog.Selections.Clear();

        harness.Playback.State = Lector.Shared.Enums.PlaybackState.Playing;
        vm.SelectedVoiceOption = vm.Voices.First(v => v.VoiceId == "v2");

        // La petición en curso capturó su voz: el cambio se rechaza y el
        // selector vuelve a la voz anterior sin tocar el catálogo.
        Assert.Equal(first, vm.SelectedVoiceOption);
        Assert.Contains("Detén la lectura para cambiar la voz", vm.VoiceStatus);
        Assert.Empty(harness.Catalog.Selections);
    }

    [Fact]
    public void SelectedVoice_Null_DoesNotTouchCatalog()
    {
        var harness = new Harness();
        var vm = harness.Create();
        vm.SelectedVoiceOption = VoiceFactory.Option("v1", "Ana");
        harness.Catalog.Selections.Clear();

        vm.SelectedVoiceOption = null;

        Assert.Empty(harness.Catalog.Selections);
        Assert.Equal("Ninguna voz seleccionada: se usará la voz guardada o la del sistema.",
            vm.SelectedVoiceDetails);
    }

    [Fact]
    public void SelectedVoiceDetails_IncludesCulturePlatformAndState()
    {
        var harness = new Harness();
        var vm = harness.Create();

        vm.SelectedVoiceOption = VoiceFactory.Option("v1", "Ana");

        Assert.Contains("es-ES", vm.SelectedVoiceDetails);
        Assert.Contains("Windows", vm.SelectedVoiceDetails);
        Assert.Contains("verificada offline", vm.SelectedVoiceDetails);
    }

    [Fact]
    public async Task VoiceSelection_ConcurrentChanges_LastOneWins()
    {
        var harness = new Harness();
        var first = VoiceFactory.Option("a", "Ana");
        var second = VoiceFactory.Option("b", "Beto");
        var vm = harness.Create();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Catalog.SelectGate = gate;

        vm.SelectedVoiceOption = first;
        vm.SelectedVoiceOption = second;
        gate.SetResult();

        // Los setters son fire-and-forget: se espera la condición acotada por tiempo
        // (mismo patrón que CliPlaybackCoordinatorTests) en vez de un sleep fijo.
        await Wait.UntilAsync(() => vm.VoiceStatus == $"Voz aplicada: {second.Label}");
        Assert.Equal("b", harness.Catalog.Selections[^1].Voice.Voice.Id);
    }
}
