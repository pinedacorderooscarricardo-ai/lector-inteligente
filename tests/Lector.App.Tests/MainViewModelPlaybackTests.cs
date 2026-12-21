using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.App.Tests;

public class MainViewModelPlaybackTests
{
    [Fact]
    public void PlayCommand_CanExecuteDependsOnText()
    {
        var vm = new Harness().Create();

        Assert.False(vm.PlayCommand.CanExecute(null));

        vm.Text = "   ";
        Assert.False(vm.PlayCommand.CanExecute(null));

        vm.Text = "hola";
        Assert.True(vm.PlayCommand.CanExecute(null));
    }

    [Fact]
    public void TogglePlaybackCommand_CanExecuteFollowsStateAndText()
    {
        var harness = new Harness();
        var vm = harness.Create();

        Assert.False(vm.TogglePlaybackCommand.CanExecute(null));

        vm.Text = "hola";
        Assert.True(vm.TogglePlaybackCommand.CanExecute(null));

        harness.Playback.State = PlaybackState.Stopping;
        Assert.False(vm.TogglePlaybackCommand.CanExecute(null));

        // En pausa se puede reanudar aunque el texto se haya vaciado.
        harness.Playback.State = PlaybackState.Paused;
        vm.Text = string.Empty;
        Assert.True(vm.TogglePlaybackCommand.CanExecute(null));
    }

    [Fact]
    public void PauseAndResumeCommands_FollowPlaybackState()
    {
        var harness = new Harness();
        var vm = harness.Create();
        Assert.False(vm.PauseCommand.CanExecute(null));
        Assert.False(vm.ResumeCommand.CanExecute(null));

        harness.Playback.State = PlaybackState.Playing;
        Assert.True(vm.PauseCommand.CanExecute(null));

        vm.PauseCommand.Execute(null);
        Assert.Equal(1, harness.Playback.PauseCalls);
        Assert.Equal(PlaybackState.Paused, harness.Playback.State);
        Assert.True(vm.ResumeCommand.CanExecute(null));

        vm.ResumeCommand.Execute(null);
        Assert.Equal(1, harness.Playback.ResumeCalls);
    }

    [Fact]
    public void StopCommand_StopsPlayback()
    {
        var harness = new Harness();
        var vm = harness.Create();

        vm.StopCommand.Execute(null);

        Assert.Equal(1, harness.Playback.StopCalls);
        Assert.Equal(PlaybackState.Stopped, harness.Playback.State);
    }

    [Fact]
    public void TogglePlayback_PausesResumesOrStarts()
    {
        var harness = new Harness();
        var vm = harness.Create();
        vm.Text = "hola";

        harness.Playback.State = PlaybackState.Playing;
        vm.TogglePlaybackCommand.Execute(null);
        Assert.Equal(1, harness.Playback.PauseCalls);

        vm.TogglePlaybackCommand.Execute(null); // tras pausar, el estado es Paused
        Assert.Equal(1, harness.Playback.ResumeCalls);

        harness.Playback.State = PlaybackState.Idle;
        vm.TogglePlaybackCommand.Execute(null);
        Assert.Single(harness.Playback.PlayRequests);
    }

    [Fact]
    public void StatusChanged_UpdatesStatusProgressTextAndButtons()
    {
        var harness = new Harness();
        var vm = harness.Create();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        harness.Playback.RaiseStatus(
            new PlaybackStatus(PlaybackState.Playing, 0, 2, 0.5, "fragmento uno"));

        Assert.Equal("Reproduciendo — fragmento 1 de 2", vm.Status);
        Assert.Equal(0.5, vm.Progress);
        Assert.Equal("fragmento uno", vm.CurrentText);
        Assert.Equal("❚❚", vm.PlayButtonGlyph);
        Assert.Equal("Pausar lectura", vm.PlayButtonLabel);
        Assert.Equal("❚❚  Pausar", vm.PlayButtonText);
        Assert.Equal("pause.svg", vm.PlayButtonIcon);
        Assert.Contains("Progress", changed);
        Assert.Contains("PlayButtonGlyph", changed);
        Assert.Contains("PlayButtonLabel", changed);
        Assert.Contains("PlayButtonText", changed);
    }

    [Fact]
    public void StatusChanged_ToPaused_OffersResume()
    {
        var harness = new Harness();
        var vm = harness.Create();

        harness.Playback.RaiseStatus(new PlaybackStatus(PlaybackState.Paused, 0, 1, 0.5, null));

        Assert.Equal("▶", vm.PlayButtonGlyph);
        Assert.Equal("Reanudar lectura", vm.PlayButtonLabel);
        Assert.Equal("▶  Reanudar", vm.PlayButtonText);
        Assert.Equal("play.svg", vm.PlayButtonIcon);
    }

    [Fact]
    public void StatusChanged_InIdle_DoesNotInventFragments()
    {
        var harness = new Harness();
        var vm = harness.Create();

        harness.Playback.RaiseStatus(new PlaybackStatus(PlaybackState.Idle, 0, 0, 0, null));

        Assert.Equal("Listo", vm.Status);
        Assert.Equal("▶", vm.PlayButtonGlyph);
        Assert.Equal("Leer en voz alta", vm.PlayButtonLabel);
        Assert.Equal("▶  Reproducir", vm.PlayButtonText);
    }

    [Fact]
    public void PlaybackAndCatalogErrors_UpdateStatus()
    {
        var harness = new Harness();
        var vm = harness.Create();

        harness.Playback.RaiseError(new SpeechError("engine", "Fallo de audio", true));
        Assert.Equal("Fallo de audio", vm.Status);

        harness.Catalog.RaiseError(new SpeechError("catalog", "Fallo de catálogo", false));
        Assert.Equal("Fallo de catálogo", vm.Status);
    }

    [Fact]
    public void PlayFailure_IsReportedBySafeAsync()
    {
        var harness = new Harness();
        var vm = harness.Create();
        harness.Playback.PlayError = new InvalidOperationException("motor caído");
        vm.Text = "hola";

        vm.PlayCommand.Execute(null);

        Assert.StartsWith("Error:", vm.Status);
        Assert.Contains("La operación no se pudo completar.", vm.Status);
    }

    [Fact]
    public void Play_BuildsPlaybackRequestWithVoiceRateVolumePitchAndCulture()
    {
        var harness = new Harness();
        harness.TextProcessor.Transform = text => text.ToUpperInvariant();
        harness.Catalog.DefaultVoiceId = "voz-sistema";
        var vm = harness.Create();
        vm.Text = "hola mundo";
        vm.ReadingRate = 1.5;
        vm.ReadingVolume = 0.7;
        vm.ReadingPitch = 1.2;
        vm.SymbolMode = "Omit";
        vm.EmojiMode = "Omit";
        vm.NumberMode = "Digits";
        vm.ReadingCulture = "English";

        vm.PlayCommand.Execute(null);

        var request = Assert.Single(harness.Playback.PlayRequests);
        Assert.Equal("HOLA MUNDO", request.SpokenText);
        Assert.Equal("voz-sistema", request.VoiceId);
        Assert.Equal(1.5, request.Rate);
        Assert.Equal(0.7, request.Volume);
        Assert.Equal(1.2, request.Pitch);
        Assert.Equal("en-US", request.Culture);

        var options = Assert.Single(harness.TextProcessor.SeenOptions);
        Assert.NotNull(options);
        Assert.Equal(SymbolMode.Omit, options!.SymbolMode);
        Assert.Equal(EmojiMode.Omit, options.EmojiMode);
        Assert.Equal(NumberMode.Digits, options.NumberMode);
        Assert.Equal(ProcessingCulture.English, options.Culture);
        // Contenido original de la ReadingRequest (antes de transformarlo).
        Assert.Equal("hola mundo", Assert.Single(harness.TextProcessor.SeenTexts));
    }

    [Fact]
    public void PlayCancellation_ReportsCancelledStatus()
    {
        var harness = new Harness();
        var vm = harness.Create();
        harness.Playback.PlayError = new OperationCanceledException();
        vm.Text = "hola";

        vm.PlayCommand.Execute(null);

        Assert.Equal("Operación cancelada.", vm.Status);
    }

    [Fact]
    public void Play_UsesSelectedVoiceOverCatalogDefault()
    {
        var harness = new Harness();
        harness.Catalog.DefaultVoiceId = "sistema";
        var vm = harness.Create();
        vm.SelectedVoiceOption = VoiceFactory.Option("elegida");
        vm.Text = "hola";

        vm.PlayCommand.Execute(null);

        Assert.Equal("elegida", Assert.Single(harness.Playback.PlayRequests).VoiceId);
    }

    [Fact]
    public void Play_CodeModePassesCodeOptions()
    {
        var harness = new Harness();
        var vm = harness.Create();
        vm.CodeModeEnabled = true;
        vm.CodeReadingMode = "Técnico";
        vm.Text = "class X {}";

        vm.PlayCommand.Execute(null);

        var codeOptions = Assert.Single(harness.CodeEngine.SeenOptions);
        Assert.NotNull(codeOptions);
        Assert.Equal(CodeReadingMode.TechnicalFallback, codeOptions!.Mode);
        Assert.Equal(SymbolMode.Interpret, codeOptions.SymbolMode);
        Assert.Equal(ProcessingCulture.Spanish, codeOptions.Culture);
        Assert.Null(codeOptions.FileName);
        // «Automático» no fuerza nada: la detección decide por contenido/extensión.
        Assert.Null(codeOptions.Language);
    }

    [Fact]
    public void Play_SelectedProgrammingLanguageForcesCodeLanguage()
    {
        var harness = new Harness();
        var vm = harness.Create();
        vm.CodeModeEnabled = true;
        vm.ProgrammingLanguage = "C#";
        vm.Text = "class X {}";

        vm.PlayCommand.Execute(null);

        var codeOptions = Assert.Single(harness.CodeEngine.SeenOptions);
        Assert.Equal("C#", codeOptions!.Language);
    }

    [Fact]
    public void PauseCommand_CanExecuteDuringInitializing()
    {
        var harness = new Harness();
        var vm = harness.Create();
        harness.Playback.State = PlaybackState.Initializing;

        Assert.True(vm.PauseCommand.CanExecute(null));
        Assert.False(vm.ResumeCommand.CanExecute(null));
    }

    [Fact]
    public void PauseAndResumeCommands_RefreshPlaybackUiWithoutStatusEvent()
    {
        var harness = new Harness();
        var vm = harness.Create();
        harness.Playback.State = PlaybackState.Playing;
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        // El fake no emite StatusChanged: el propio comando debe refrescar los
        // glifos/etiquetas al terminar, incluso si la operación falla después.
        vm.PauseCommand.Execute(null);

        Assert.Contains("PlayButtonGlyph", changed);
        Assert.Contains("PlayButtonLabel", changed);
        Assert.Equal("▶", vm.PlayButtonGlyph);
        Assert.Equal("Reanudar lectura", vm.PlayButtonLabel);
        Assert.True(vm.ResumeCommand.CanExecute(null));

        changed.Clear();
        vm.ResumeCommand.Execute(null);

        Assert.Contains("PlayButtonGlyph", changed);
        Assert.Equal("❚❚", vm.PlayButtonGlyph);
        Assert.True(vm.PauseCommand.CanExecute(null));
    }
}
