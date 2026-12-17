using Lector.Presentation.ViewModels;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.App.Tests;

public class MainViewModelProfileTests
{
    private static VoiceProfile Profile(string id = "p1", string name = "Perfil uno",
        string voiceId = "v1") =>
        new(id, name, voiceId, "fake-engine", 1.4, 0.6, 1.1);

    [Fact]
    public void SaveProfile_WithoutVoice_DoesNotPersist()
    {
        var harness = new Harness();
        var vm = harness.Create();

        vm.SaveProfileCommand.Execute(null);

        Assert.Empty(harness.Profiles.Stored);
        Assert.Equal("Selecciona una voz antes de guardar el perfil.", vm.ProfileStatus);
    }

    [Fact]
    public void SaveProfile_CreatesProfileWithDefaultNameAndSelectsIt()
    {
        var harness = new Harness();
        var vm = harness.Create();
        var option = VoiceFactory.Option("v1", "Ana");
        vm.SelectedVoiceOption = option;
        vm.ReadingRate = 1.5;

        vm.SaveProfileCommand.Execute(null);

        var saved = Assert.Single(harness.Profiles.Stored);
        Assert.Equal($"Perfil {option.Label}", saved.Name);
        Assert.Equal("v1", saved.VoiceId);
        Assert.Equal(option.Availability.EngineId, saved.EngineId);
        Assert.Equal(1.5, saved.Rate);
        Assert.Equal(saved, vm.SelectedProfile);
        Assert.Contains("Perfil guardado", vm.ProfileStatus);
    }

    [Fact]
    public void SaveProfile_WithSelection_UpdatesSameProfileId()
    {
        var harness = new Harness();
        var existing = Profile();
        harness.Profiles.Stored.Add(existing);
        harness.Profiles.Active = existing;
        var vm = harness.Create();
        vm.SelectedVoiceOption = VoiceFactory.Option("v1", "Ana");

        vm.ProfileName = "  Nombre limpio  ";
        vm.SaveProfileCommand.Execute(null);

        var saved = Assert.Single(harness.Profiles.Stored);
        Assert.Equal(existing.Id, saved.Id);
        Assert.Equal("Nombre limpio", saved.Name);
    }

    [Fact]
    public void DuplicateProfile_AddsCopyAndSelectsIt()
    {
        var harness = new Harness();
        var origin = Profile();
        harness.Profiles.Stored.Add(origin);
        harness.Profiles.Active = origin;
        var vm = harness.Create();

        vm.DuplicateProfileCommand.Execute(null);

        Assert.Equal(2, harness.Profiles.Stored.Count);
        Assert.NotEqual(origin.Id, vm.SelectedProfile!.Id);
        Assert.Contains("Perfil duplicado", vm.ProfileStatus);
    }

    [Fact]
    public void DeleteProfile_RemovesAndReports()
    {
        var harness = new Harness();
        var profile = Profile();
        harness.Profiles.Stored.Add(profile);
        harness.Profiles.Active = profile;
        var vm = harness.Create();

        vm.DeleteProfileCommand.Execute(null);

        Assert.Empty(harness.Profiles.Stored);
        Assert.Null(vm.SelectedProfile);
        Assert.Contains($"Perfil eliminado: {profile.Name}", vm.ProfileStatus);
    }

    [Fact]
    public void DeleteProfile_WhenAlreadyGone_ReportsIt()
    {
        var harness = new Harness();
        var profile = Profile();
        harness.Profiles.Stored.Add(profile);
        harness.Profiles.Active = profile;
        var vm = harness.Create();
        harness.Profiles.Stored.Clear();
        harness.Profiles.Active = null;

        vm.DeleteProfileCommand.Execute(null);

        Assert.Equal("El perfil ya no existía.", vm.ProfileStatus);
    }

    [Fact]
    public async Task ApplyProfile_AppliesToStoreAndUiWithoutReapplyingVoice()
    {
        var harness = new Harness();
        harness.Catalog.Voices = new[]
        {
            VoiceFactory.Create("v1", "Ana"),
            VoiceFactory.Create("v2", "Beto")
        };
        harness.Catalog.DefaultVoiceId = "v2";
        var profile = Profile(voiceId: "v1");
        harness.Profiles.Stored.Add(profile);
        harness.Profiles.Active = profile;
        var vm = harness.Create();
        await vm.LoadVoicesAsync();
        Assert.Equal("v2", vm.SelectedVoiceOption!.VoiceId);

        vm.ApplyProfileCommand.Execute(null);

        Assert.Equal(profile, harness.Profiles.Applied);
        Assert.Equal(1, harness.Profiles.ApplyCalls);
        Assert.Equal("v1", vm.SelectedVoiceOption!.VoiceId);
        Assert.Equal(1.4, vm.ReadingRate);
        Assert.Equal(0.6, vm.ReadingVolume);
        Assert.Equal(1.1, vm.ReadingPitch);
        Assert.Equal($"Perfil aplicado: {profile.Name}", vm.ProfileStatus);
        // El perfil ya persistió voz y motor: no se repite la escritura al catálogo.
        // (La única selección registrada es la restauración inicial sin persistir.)
        Assert.All(harness.Catalog.Selections, s => Assert.False(s.Persist));
    }

    [Fact]
    public void ApplyProfile_Failure_ReportsStatus()
    {
        var harness = new Harness();
        var profile = Profile();
        harness.Profiles.Stored.Add(profile);
        harness.Profiles.Active = profile;
        harness.Profiles.ApplyError = new InvalidOperationException("voz no disponible");
        var vm = harness.Create();

        vm.ApplyProfileCommand.Execute(null);

        Assert.Contains("No se pudo aplicar el perfil", vm.ProfileStatus);
    }

    [Fact]
    public void NewProfile_ThenSave_CreatesSecondProfileInsteadOfOverwriting()
    {
        var harness = new Harness();
        var existing = Profile();
        harness.Profiles.Stored.Add(existing);
        harness.Profiles.Active = existing;
        var vm = harness.Create();
        Assert.Equal(existing, vm.SelectedProfile);

        vm.NewProfileCommand.Execute(null);

        Assert.Null(vm.SelectedProfile);
        Assert.Equal(string.Empty, vm.ProfileName);

        vm.SelectedVoiceOption = VoiceFactory.Option("v2", "Beto");
        vm.SaveProfileCommand.Execute(null);

        Assert.Equal(2, harness.Profiles.Stored.Count);
        Assert.Contains(harness.Profiles.Stored, p => p.Id == existing.Id);
        Assert.Contains(harness.Profiles.Stored, p => p.Id != existing.Id && p.VoiceId == "v2");
    }

    [Fact]
    public void SaveProfile_StoreFailure_ReportsProfileStatus()
    {
        var harness = new Harness();
        harness.Profiles.SaveError = new InvalidOperationException("disco lleno");
        var vm = harness.Create();
        vm.SelectedVoiceOption = VoiceFactory.Option("v1", "Ana");

        vm.SaveProfileCommand.Execute(null);

        Assert.Contains("No se pudo guardar el perfil", vm.ProfileStatus);
    }

    [Fact]
    public void DeleteProfile_StoreFailure_ReportsProfileStatus()
    {
        var harness = new Harness();
        var profile = Profile();
        harness.Profiles.Stored.Add(profile);
        harness.Profiles.Active = profile;
        harness.Profiles.DeleteError = new InvalidOperationException("disco lleno");
        var vm = harness.Create();

        vm.DeleteProfileCommand.Execute(null);

        Assert.Contains("No se pudo eliminar el perfil", vm.ProfileStatus);
        Assert.Contains(profile, harness.Profiles.Stored);
    }

    [Fact]
    public void ApplyProfile_WhilePlaying_IsRejected()
    {
        var harness = new Harness();
        var profile = Profile();
        harness.Profiles.Stored.Add(profile);
        harness.Profiles.Active = profile;
        var vm = harness.Create();
        harness.Playback.State = PlaybackState.Playing;

        vm.ApplyProfileCommand.Execute(null);

        Assert.Equal(0, harness.Profiles.ApplyCalls);
        Assert.Contains("Detén la lectura para aplicar un perfil", vm.ProfileStatus);
    }

    [Fact]
    public async Task ApplyProfile_VoiceNotInPicker_ClearsSelectionSoPlaybackUsesPersistedVoice()
    {
        var harness = new Harness();
        var vm = harness.Create();
        // Selección previa cualquiera (el catálogo aún no se ha cargado).
        vm.SelectedVoiceOption = VoiceFactory.Option("v2", "Beto");
        var profile = Profile(voiceId: "v1");
        harness.Profiles.Stored.Add(profile);
        harness.Profiles.Active = profile;
        vm.SelectedProfile = profile;
        await Task.CompletedTask;

        vm.ApplyProfileCommand.Execute(null);

        // Sin coincidencia en el selector, la selección se limpia: reproducir
        // usará DefaultVoiceId (la voz del perfil ya persistida), no la v2.
        Assert.Equal(profile, harness.Profiles.Applied);
        Assert.Null(vm.SelectedVoiceOption);
        Assert.Contains("Perfil aplicado", vm.ProfileStatus);
    }

    [Fact]
    public void Constructor_NullDependency_ThrowsArgumentNull()
    {
        var harness = new Harness();

        var ex = Assert.Throws<ArgumentNullException>(() => new MainViewModel(
            null!, harness.Playback, harness.Catalog, harness.Preferences,
            harness.Documents, harness.Profiles));

        Assert.Equal("coordinator", ex.ParamName);
    }

    [Fact]
    public void SelectedProfile_UpdatesDetailsAndCommandState()
    {
        var harness = new Harness();
        var vm = harness.Create();
        Assert.Equal("Ningún perfil seleccionado.", vm.ProfileDetails);
        Assert.False(vm.ApplyProfileCommand.CanExecute(null));

        var profile = Profile();
        vm.SelectedProfile = profile;

        Assert.Equal(profile.Name, vm.ProfileName);
        Assert.Contains(profile.VoiceId, vm.ProfileDetails);
        Assert.Contains(profile.EngineId, vm.ProfileDetails);
        Assert.True(vm.ApplyProfileCommand.CanExecute(null));
        Assert.True(vm.DuplicateProfileCommand.CanExecute(null));
        Assert.True(vm.DeleteProfileCommand.CanExecute(null));

        vm.SelectedProfile = null;

        Assert.False(vm.ApplyProfileCommand.CanExecute(null));
        Assert.Equal("Ningún perfil seleccionado.", vm.ProfileDetails);
    }
}
