using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Lector.Core.Abstractions;
using Lector.Core.Reading;
using Lector.Presentation.Coordination;
using Lector.Presentation.Input;
using Lector.Presentation.Platform;
using Lector.Shared.Enums;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.Presentation.ViewModels;

public sealed partial class MainViewModel
{
    public double Progress
    {
        get => _progress;
        set
        {
            if (Set(ref _progress, value))
                OnPropertyChanged(nameof(ProgressText));
        }
    }

    /// <summary>Avance de la lectura como porcentaje, para la etiqueta del reproductor.</summary>
    public string ProgressText => $"{(int)Math.Round(Progress * 100)}%";

    /// <summary>Posición de audio del fragmento en curso (m·ss), si la salida la informa.</summary>
    public string PlaybackPositionText
    {
        get => _playbackPositionText;
        private set => Set(ref _playbackPositionText, value);
    }

    /// <summary>Duración del fragmento en curso (m·ss), si la salida la informa.</summary>
    public string PlaybackDurationText
    {
        get => _playbackDurationText;
        private set => Set(ref _playbackDurationText, value);
    }

    private static string FormatTime(TimeSpan time) =>
        time < TimeSpan.Zero ? "0:00" : $"{(int)time.TotalMinutes}:{time.Seconds:D2}";

    public string Status
    {
        get => _status;
        set => Set(ref _status, value);
    }

    public string CurrentText
    {
        get => _currentText;
        set
        {
            if (Set(ref _currentText, value))
                OnPropertyChanged(nameof(HasCurrentText));
        }
    }

    /// <summary>Oculta la línea del fragmento en curso cuando aún no suena ninguno.</summary>
    public bool HasCurrentText => !string.IsNullOrWhiteSpace(CurrentText);

    /// <summary>Controla el panel de ajustes avanzados de la pantalla única.</summary>
    public bool IsAdvancedExpanded
    {
        get => _isAdvancedExpanded;
        set
        {
            if (Set(ref _isAdvancedExpanded, value))
                OnPropertyChanged(nameof(AdvancedToggleText));
        }
    }

    public string AdvancedToggleText => IsAdvancedExpanded ? "Ocultar ▴" : "Opciones ▾";

    /// <summary>Un solo botón: pausa durante la lectura, play/reanudar en el resto de estados.</summary>
    public string PlayButtonGlyph => _playbackPresentation.Glyph;

    public string PlayButtonLabel => _playbackPresentation.Label;

    /// <summary>
    /// Texto del botón principal del editor: la misma acción que el botón redondo
    /// del reproductor, con una etiqueta explícita para que se entienda sin iconos.
    /// </summary>
    public string PlayButtonText => _playbackPresentation.Text;

    /// <summary>Icono vectorial del botón de reproducción, coherente con su etiqueta accesible.</summary>
    public string PlayButtonIcon => _playbackPresentation.Icon;

    private async Task TogglePlaybackAsync()
    {
        try
        {
            await _playbackPresentation.ToggleAsync(PlayAsync, _lifetimeCts.Token);
        }
        finally
        {
            RefreshPlaybackUi();
        }
    }

    private async Task PauseAsync()
    {
        try
        {
            await _playbackPresentation.PauseAsync(_lifetimeCts.Token);
        }
        finally
        {
            RefreshPlaybackUi();
        }
    }

    private async Task SkipAsync(int fragmentDelta)
    {
        try
        {
            await _playbackPresentation.SkipAsync(fragmentDelta, _lifetimeCts.Token);
        }
        finally
        {
            RefreshPlaybackUi();
        }
    }

    private async Task ResumeAsync()
    {
        try
        {
            await _playbackPresentation.ResumeAsync(_lifetimeCts.Token);
        }
        finally
        {
            RefreshPlaybackUi();
        }
    }

    private bool CanTogglePlayback() =>
        _playbackPresentation.CanToggle(!string.IsNullOrWhiteSpace(Text));

    private async Task StopAsync()
    {
        try
        {
            await _playbackPresentation.StopAsync(_lifetimeCts.Token);
        }
        finally
        {
            RefreshPlaybackUi();
        }
    }

    private void RefreshPlaybackUi()
    {
        _pauseCommand.ChangeCanExecute();
        _resumeCommand.ChangeCanExecute();
        _togglePlaybackCommand.ChangeCanExecute();
        _skipForwardCommand.ChangeCanExecute();
        _skipBackwardCommand.ChangeCanExecute();
        OnPropertyChanged(nameof(PlayButtonGlyph));
        OnPropertyChanged(nameof(PlayButtonLabel));
        OnPropertyChanged(nameof(PlayButtonText));
        OnPropertyChanged(nameof(PlayButtonIcon));
    }

    private async Task PlayAsync()
    {
        // La extensión del archivo importado solo es evidencia mientras el
        // texto no se haya editado: si el usuario lo modifica, deja de aplicar.
        var sourceFileName = string.Equals(Text, _importedText, StringComparison.Ordinal)
            ? _importedFileName
            : null;
        var preferences = new ReadingPreferences(
            CodeModeEnabled, CodeReadingMode, ReadingCulture, SymbolsEnabled,
            SymbolMode, EmojiMode, NumberMode, ReadingRate,
            SourceFileName: sourceFileName,
            ProgrammingLanguage: EffectiveProgrammingLanguage,
            ReadingVolume: ReadingVolume,
            ReadingPitch: ReadingPitch);
        var voiceId = SelectedVoiceOption?.VoiceId ?? _catalog.DefaultVoiceId;

        Status = "Preparando…";
        try
        {
            await _coordinator.PlayAsync(
                ReadingRequestFactory.Create(Text, preferences, voiceId), _lifetimeCts.Token);
        }
        finally
        {
            RefreshPlaybackUi();
        }
    }
}
