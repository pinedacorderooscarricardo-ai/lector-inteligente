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
    public ObservableCollection<VoiceOption> Voices { get; } = new();

    public VoiceOption? SelectedVoiceOption
    {
        get => _selectedVoiceOption;
        set
        {
            var previous = _selectedVoiceOption;
            if (!Set(ref _selectedVoiceOption, value)) return;
            OnPropertyChanged(nameof(SelectedVoiceDetails));
            if (_suppressSelectionPersistence || value is null)
                return;
            FireAndForget(() => ApplyVoiceSelectionAsync(value, previous));
        }
    }

    /// <summary>Idioma, plataforma y estado de la voz elegida, sin abrir otro selector.</summary>
    public string SelectedVoiceDetails => SelectedVoiceOption is null
        ? "Ninguna voz seleccionada: se usará la voz guardada o la del sistema."
        : $"{SelectedVoiceOption.Availability.Voice.Culture} · {SelectedVoiceOption.Availability.Platform} · " +
          VoicePresentation.StateText(SelectedVoiceOption.Availability.State);

    /// <summary>Mensaje estable sobre el catálogo de voces (no se sobrescribe con cada evento).</summary>
    public string VoiceStatus
    {
        get => _voiceStatus;
        set => Set(ref _voiceStatus, value);
    }

    private bool PlaybackActive() => _playbackPresentation.HoldsVoice;

    private async Task ApplyVoiceSelectionAsync(VoiceOption option, VoiceOption? previous)
    {
        await _voicePresentation.SelectAsync(option, _offlineOnly,
            isCurrentSelection: () => ReferenceEquals(_selectedVoiceOption, option),
            playbackActive: PlaybackActive,
            reportStatus: status => VoiceStatus = status,
            revertSelection: () => RevertSelection(previous, option),
            ct: _lifetimeCts.Token);
    }

    /// <summary>Devuelve el selector a la voz anterior si la intentada no llegó a aplicarse.</summary>
    private void RevertSelection(VoiceOption? previous, VoiceOption attempted)
    {
        if (!ReferenceEquals(_selectedVoiceOption, attempted) || ReferenceEquals(previous, attempted))
            return;

        _suppressSelectionPersistence = true;
        try { SelectedVoiceOption = previous; }
        finally { _suppressSelectionPersistence = false; }
    }

    /// <summary>Carga el catálogo una sola vez; 'Actualizar' fuerza una nueva verificación.</summary>
    public async Task LoadVoicesAsync(bool forceRefresh = false)
    {
        var result = await _voicePresentation.LoadAsync(forceRefresh, _offlineOnly, ReportVoiceStatus,
            _lifetimeCts.Token);
        if (result.Outcome != VoiceLoadOutcome.Loaded)
            return;

        _suppressSelectionPersistence = true;
        VoiceOption? chosen;
        try
        {
            Voices.Clear();
            foreach (var option in result.Options)
                Voices.Add(option);

            SelectedVoiceOption = result.Chosen;
            chosen = SelectedVoiceOption;
            OnPropertyChanged(nameof(SelectedVoiceDetails));
        }
        finally
        {
            _suppressSelectionPersistence = false;
        }

        var applied = await _voicePresentation.ApplyRestoredAsync(chosen, _offlineOnly,
            result.PersistChosen, _lifetimeCts.Token);
        if (applied.Status is not null)
            VoiceStatus = applied.Status;
    }

    private void ReportVoiceStatus(string status) => VoiceStatus = status;
}
