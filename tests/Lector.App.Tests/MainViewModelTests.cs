using Lector.Presentation.Coordination;
using Lector.Shared.Models;
using Xunit;

namespace Lector.App.Tests;

/// <summary>
/// MainViewModel se prueba a través del ensamblado real Lector.Presentation
/// (net10.0): sin emulador, sin hilo de UI y con fakes para todas las
/// dependencias de plataforma.
/// </summary>
public class MainViewModelTests
{
    // ---- Construcción: preferencias y perfiles ----

    [Fact]
    public void Constructor_LoadsAndValidatesPreferences()
    {
        var harness = new Harness();
        harness.Preferences.Seed("CodeModeEnabled", true);
        harness.Preferences.Seed("SymbolsEnabled", false);
        harness.Preferences.Seed("ReadingRate", 2.5);
        harness.Preferences.Seed("ReadingVolume", 0.4);
        harness.Preferences.Seed("ReadingPitch", 1.7);
        harness.Preferences.Seed("OfflineVoicesOnly", false);
        harness.Preferences.Seed("SymbolMode", "Literal");
        harness.Preferences.Seed("EmojiMode", "Omit");
        harness.Preferences.Seed("NumberMode", "Digits");
        harness.Preferences.Seed("CodeReadingMode", "Técnico");
        harness.Preferences.Seed("ReadingCulture", "English");

        var vm = harness.Create();

        Assert.True(vm.CodeModeEnabled);
        Assert.False(vm.SymbolsEnabled);
        Assert.Equal(2.5, vm.ReadingRate);
        Assert.Equal(0.4, vm.ReadingVolume);
        Assert.Equal(1.7, vm.ReadingPitch);
        Assert.False(vm.OfflineOnly);
        Assert.Equal("Literal", vm.SymbolMode);
        Assert.Equal("Omit", vm.EmojiMode);
        Assert.Equal("Digits", vm.NumberMode);
        Assert.Equal("Técnico", vm.CodeReadingMode);
        Assert.Equal("English", vm.ReadingCulture);
    }

    [Fact]
    public void Constructor_ClampsOutOfRangePreferences()
    {
        var harness = new Harness();
        harness.Preferences.Seed("ReadingRate", 99.0);
        harness.Preferences.Seed("ReadingVolume", -3.0);
        harness.Preferences.Seed("ReadingPitch", double.NaN);

        var vm = harness.Create();

        Assert.Equal(5.0, vm.ReadingRate);
        Assert.Equal(0.0, vm.ReadingVolume);
        // NaN no es un valor válido: se usa el valor por defecto, no el máximo.
        Assert.Equal(1.0, vm.ReadingPitch);
    }

    [Fact]
    public void Constructor_DiscardsUnknownSelectorValues()
    {
        var harness = new Harness();
        // 'Verbatim' es un modo interno y no se ofrece en el selector.
        harness.Preferences.Seed("SymbolMode", "Verbatim");
        harness.Preferences.Seed("EmojiMode", "NoExiste");
        harness.Preferences.Seed("NumberMode", "NoExiste");
        harness.Preferences.Seed("CodeReadingMode", "NoExiste");
        harness.Preferences.Seed("ReadingCulture", "Klingon");

        var vm = harness.Create();

        Assert.Equal("Interpret", vm.SymbolMode);
        Assert.Equal("Interpret", vm.EmojiMode);
        Assert.Equal("Contextual", vm.NumberMode);
        Assert.Equal("Natural", vm.CodeReadingMode);
        Assert.Equal("Español", vm.ReadingCulture);
    }

    [Fact]
    public void Constructor_PreferenceFailure_UsesDefaultsAndReportsStatus()
    {
        var harness = new Harness();
        harness.Preferences.GetError = new InvalidOperationException("base de datos dañada");

        var vm = harness.Create();

        Assert.False(vm.CodeModeEnabled);
        Assert.True(vm.SymbolsEnabled);
        Assert.Equal(1.0, vm.ReadingRate);
        Assert.Equal("Español", vm.ReadingCulture);
        Assert.Contains("No se pudieron cargar las preferencias", vm.Status);
        Assert.Contains("La operación no se pudo completar.", vm.Status);
    }

    [Fact]
    public void Constructor_ProfileFailure_ReportsProfileStatusWithoutThrowing()
    {
        var harness = new Harness();
        harness.Profiles.GetProfilesError = new IOException("disco");

        var vm = harness.Create();

        Assert.Contains("No se pudieron cargar los perfiles", vm.ProfileStatus);
        Assert.Contains("No se pudo acceder al archivo.", vm.ProfileStatus);
        Assert.Empty(vm.Profiles);
    }

    [Fact]
    public void Constructor_LoadsProfilesAndSelectsActive()
    {
        var harness = new Harness();
        var first = new VoiceProfile("1", "Uno", "v1", "e1", 1.0, 1.0, 1.0);
        var active = new VoiceProfile("2", "Dos", "v2", "e2", 1.5, 0.8, 0.9);
        harness.Profiles.Stored.Add(first);
        harness.Profiles.Stored.Add(active);
        harness.Profiles.Active = active;

        var vm = harness.Create();

        Assert.Equal(2, vm.Profiles.Count);
        Assert.Equal(active, vm.SelectedProfile);
        Assert.Equal("Dos", vm.ProfileName);
        Assert.Contains("v2", vm.ProfileDetails);
        Assert.Contains("e2", vm.ProfileDetails);
        Assert.True(vm.ApplyProfileCommand.CanExecute(null));
        Assert.True(vm.DuplicateProfileCommand.CanExecute(null));
        Assert.True(vm.DeleteProfileCommand.CanExecute(null));
    }

    [Fact]
    public void Constructor_WithoutActiveProfile_SelectsFirstProfile()
    {
        var harness = new Harness();
        var first = new VoiceProfile("1", "Uno", "v1", "e1", 1.0, 1.0, 1.0);
        harness.Profiles.Stored.Add(first);
        harness.Profiles.Stored.Add(new VoiceProfile("2", "Dos", "v2", "e2", 1.0, 1.0, 1.0));

        var vm = harness.Create();

        Assert.Equal(first, vm.SelectedProfile);
    }

    [Fact]
    public void Constructor_WithoutProfiles_DisablesProfileCommands()
    {
        var vm = new Harness().Create();

        Assert.Null(vm.SelectedProfile);
        Assert.False(vm.ApplyProfileCommand.CanExecute(null));
        Assert.False(vm.DuplicateProfileCommand.CanExecute(null));
        Assert.False(vm.DeleteProfileCommand.CanExecute(null));
    }

    // ---- Setters: persistencia y validación ----

    [Fact]
    public void Setter_PersistsThroughPreferences()
    {
        var harness = new Harness();
        var vm = harness.Create();

        vm.CodeModeEnabled = true;

        var write = Assert.Single(harness.Preferences.Writes);
        Assert.Equal("CodeModeEnabled", write.Key);
        Assert.Equal(true, write.Value);
        Assert.Equal("Modo código activado", vm.Status);
    }

    [Fact]
    public void Setter_UnchangedValue_DoesNotPersistAgain()
    {
        var harness = new Harness();
        var vm = harness.Create();

        vm.ReadingRate = 2.0;
        vm.ReadingRate = 2.0;

        Assert.Single(harness.Preferences.Writes);
    }

    [Fact]
    public void ReadingRate_ClampsAndPersists()
    {
        var harness = new Harness();
        var vm = harness.Create();

        vm.ReadingRate = 99.0;
        Assert.Equal(5.0, vm.ReadingRate);

        vm.ReadingRate = -1.0;
        Assert.Equal(0.1, vm.ReadingRate);

        vm.ReadingRate = double.NaN;
        Assert.Equal(1.0, vm.ReadingRate);

        Assert.Equal(new object?[] { 5.0, 0.1, 1.0 },
            harness.Preferences.Writes.Select(w => w.Value).ToArray());
    }

    [Fact]
    public void ReadingVolume_ClampsAndPersists()
    {
        var harness = new Harness();
        var vm = harness.Create();

        vm.ReadingVolume = -1.0;
        Assert.Equal(0.0, vm.ReadingVolume);

        vm.ReadingVolume = 5.0;
        Assert.Equal(1.0, vm.ReadingVolume);

        vm.ReadingVolume = double.PositiveInfinity;
        Assert.Equal(1.0, vm.ReadingVolume);
    }

    [Fact]
    public void ReadingPitch_ClampsAndPersists()
    {
        var harness = new Harness();
        var vm = harness.Create();

        vm.ReadingPitch = -1.0;
        Assert.Equal(0.0, vm.ReadingPitch);

        vm.ReadingPitch = 5.0;
        Assert.Equal(2.0, vm.ReadingPitch);

        vm.ReadingPitch = double.NaN;
        Assert.Equal(1.0, vm.ReadingPitch);
    }

    [Fact]
    public async Task PersistFailure_ReportsStatusWithoutThrowing()
    {
        var harness = new Harness();
        var vm = harness.Create();
        // La escritura se retiene para reproducir el orden real: el setter termina
        // antes de que el almacén asíncrono responda con un error.
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Preferences.SetGate = gate;

        vm.CodeModeEnabled = true;
        Assert.Equal("Modo código activado", vm.Status);

        harness.Preferences.SetError = new IOException("disco lleno");
        gate.SetResult();
        await Assert.ThrowsAsync<IOException>(
            () => harness.Preferences.LastWrite!.WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Contains("No se pudo guardar la preferencia", vm.Status);
        Assert.Contains("No se pudo acceder al archivo.", vm.Status);
    }

    [Fact]
    public void SelectorSetters_UpdateStatusAndPersist()
    {
        var harness = new Harness();
        var vm = harness.Create();

        vm.SymbolMode = "Literal";
        Assert.Equal("Símbolos: Literal", vm.Status);

        vm.SymbolsEnabled = false;
        Assert.Equal("Símbolos sin interpretar", vm.Status);

        vm.CodeModeEnabled = true;
        vm.CodeModeEnabled = false;
        Assert.Equal("Lectura de texto plano", vm.Status);

        Assert.Contains(harness.Preferences.Writes, w => w.Key == "SymbolMode" && Equals(w.Value, "Literal"));
        Assert.Contains(harness.Preferences.Writes, w => w.Key == "SymbolsEnabled" && Equals(w.Value, false));
    }

    [Fact]
    public void OptionSetters_PersistEverySelector()
    {
        var harness = new Harness();
        var vm = harness.Create();

        vm.EmojiMode = "Omit";
        vm.NumberMode = "Verbatim";
        vm.CodeReadingMode = "Explicación";
        vm.ReadingCulture = "English";
        vm.ProgrammingLanguage = "Python";

        Assert.Contains(harness.Preferences.Writes, w => w.Key == "EmojiMode" && Equals(w.Value, "Omit"));
        Assert.Contains(harness.Preferences.Writes, w => w.Key == "NumberMode" && Equals(w.Value, "Verbatim"));
        Assert.Contains(harness.Preferences.Writes, w => w.Key == "CodeReadingMode" && Equals(w.Value, "Explicación"));
        Assert.Contains(harness.Preferences.Writes, w => w.Key == "ReadingCulture" && Equals(w.Value, "English"));
        Assert.Contains(harness.Preferences.Writes, w => w.Key == "ProgrammingLanguage" && Equals(w.Value, "Python"));
    }

    [Fact]
    public void Constructor_RestoresProgrammingLanguageAndDiscardsUnknown()
    {
        var harness = new Harness();
        harness.Preferences.Seed("ProgrammingLanguage", "C#");
        Assert.Equal("C#", harness.Create().ProgrammingLanguage);

        var other = new Harness();
        other.Preferences.Seed("ProgrammingLanguage", "Klingon");
        Assert.Equal(ReaderSettingsCoordinator.AutomaticLanguage, other.Create().ProgrammingLanguage);
    }

    [Fact]
    public void ToggleAdvancedCommand_TogglesPanelAndText()
    {
        var vm = new Harness().Create();
        Assert.False(vm.IsAdvancedExpanded);
        Assert.Equal("Opciones ▾", vm.AdvancedToggleText);

        vm.ToggleAdvancedCommand.Execute(null);

        Assert.True(vm.IsAdvancedExpanded);
        Assert.Equal("Ocultar ▴", vm.AdvancedToggleText);
    }

    // ---- Notificación de cambios ----

    [Fact]
    public void PropertyChanged_NotifiesTextAndDerivedCount()
    {
        var vm = new Harness().Create();
        var names = new List<string?>();
        vm.PropertyChanged += (_, e) => names.Add(e.PropertyName);

        vm.Text = "abc";

        Assert.Contains("Text", names);
        Assert.Contains("CharacterCountText", names);
        Assert.Equal("3 caracteres", vm.CharacterCountText);
    }

    [Fact]
    public void PropertyChanged_NotifiesAdvancedToggleText()
    {
        var vm = new Harness().Create();
        var names = new List<string?>();
        vm.PropertyChanged += (_, e) => names.Add(e.PropertyName);

        vm.IsAdvancedExpanded = true;

        Assert.Contains("IsAdvancedExpanded", names);
        Assert.Contains("AdvancedToggleText", names);
    }

    [Fact]
    public void PropertyChanged_NotNotifiedWhenValueDoesNotChange()
    {
        var vm = new Harness().Create();
        vm.Text = "igual";
        var count = 0;
        vm.PropertyChanged += (_, _) => count++;

        vm.Text = "igual";

        Assert.Equal(0, count);
    }

    [Fact]
    public void PropertyChanged_NotifiesSelectedVoiceDetails()
    {
        var vm = new Harness().Create();
        var names = new List<string?>();
        vm.PropertyChanged += (_, e) => names.Add(e.PropertyName);

        vm.SelectedVoiceOption = VoiceFactory.Option("v1");

        Assert.Contains("SelectedVoiceOption", names);
        Assert.Contains("SelectedVoiceDetails", names);
    }

    [Fact]
    public void PropertyChanged_OffMainThread_IsMarshaledThroughDispatch()
    {
        var harness = new Harness();
        var dispatched = new List<Action>();
        var vm = new Lector.Presentation.ViewModels.MainViewModel(
            harness.CreateCoordinator(), harness.Playback, harness.Catalog,
            harness.Preferences, harness.Documents, harness.Profiles,
            pasteText: () => Task.FromResult<string?>(null),
            pickFile: () => Task.FromResult<string?>(null),
            dispatch: action => dispatched.Add(action),
            isMainThread: () => false);
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.Text = "abc";

        // Fuera del hilo de UI no se notifica directamente: se encola en dispatch.
        Assert.Empty(raised);
        Assert.NotEmpty(dispatched);
        foreach (var action in dispatched.ToArray()) action();
        Assert.Contains("Text", raised);
        Assert.Contains("CharacterCountText", raised);
    }
}
