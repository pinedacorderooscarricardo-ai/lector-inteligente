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
    public ObservableCollection<VoiceProfile> Profiles { get; } = new();

    public VoiceProfile? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (!Set(ref _selectedProfile, value)) return;
            if (value is not null)
                ProfileName = value.Name;
            OnPropertyChanged(nameof(ProfileDetails));
            _duplicateProfileCommand.ChangeCanExecute();
            _deleteProfileCommand.ChangeCanExecute();
            _applyProfileCommand.ChangeCanExecute();
        }
    }

    /// <summary>Resumen del perfil elegido: voz, motor y parámetros guardados.</summary>
    public string ProfileDetails => SelectedProfile is null
        ? "Ningún perfil seleccionado."
        : $"{SelectedProfile.VoiceId} · {SelectedProfile.EngineId} · " +
          $"{SelectedProfile.Rate:0.0}× · tono {SelectedProfile.Pitch:0.0} · " +
          $"volumen {SelectedProfile.Volume:0.0}";

    public string ProfileName
    {
        get => _profileName;
        set => Set(ref _profileName, value);
    }

    public string ProfileStatus
    {
        get => _profileStatus;
        set => Set(ref _profileStatus, value);
    }

    private void LoadProfiles()
    {
        Profiles.Clear();
        var loaded = _profilePresentation.Load();
        foreach (var profile in loaded.Profiles)
            Profiles.Add(profile);

        SelectedProfile = loaded.Selected;
    }

    // ---- Historial de documentos importados ----

    /// <summary>
    /// Desvincula el editor del perfil seleccionado: el próximo Guardar crea
    /// uno nuevo en vez de sobrescribir el actual. Sin esto, tras el primer
    /// perfil no había forma de crear un segundo distinto de Duplicar.
    /// </summary>
    private void NewProfile()
    {
        SelectedProfile = null;
        ProfileName = string.Empty;
        ProfileStatus = "Nuevo perfil: elige una voz y pulsa Guardar.";
    }

    private Task SaveProfileAsync()
    {
        var result = _profilePresentation.Save(SelectedProfile, ProfileName, SelectedVoiceOption,
            ReadingRate, ReadingVolume, ReadingPitch);
        if (result.Profile is null)
        {
            ProfileStatus = result.Status;
            return Task.CompletedTask;
        }

        LoadProfiles();
        SelectedProfile = Profiles.FirstOrDefault(p => p.Id == result.Profile.Id);
        ProfileStatus = result.Status;
        return Task.CompletedTask;
    }

    private Task DuplicateProfileAsync()
    {
        if (SelectedProfile is null) return Task.CompletedTask;

        var result = _profilePresentation.Duplicate(SelectedProfile.Id);
        if (!result.ReloadProfiles)
        {
            if (result.Status is not null)
                ProfileStatus = result.Status;
            return Task.CompletedTask;
        }

        LoadProfiles();
        if (result.Profile is not null)
        {
            SelectedProfile = Profiles.FirstOrDefault(p => p.Id == result.Profile.Id);
            ProfileStatus = result.Status!;
        }
        return Task.CompletedTask;
    }

    private Task DeleteProfileAsync()
    {
        if (SelectedProfile is null) return Task.CompletedTask;

        var result = _profilePresentation.Delete(SelectedProfile.Id, SelectedProfile.Name);
        if (!result.ReloadProfiles)
        {
            if (result.Status is not null)
                ProfileStatus = result.Status;
            return Task.CompletedTask;
        }

        ProfileStatus = result.Status!;
        LoadProfiles();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Aplica el perfil al motor y refleja en la interfaz lo realmente aplicado:
    /// voz del catálogo, velocidad, volumen y tono que usará la siguiente lectura.
    /// </summary>
    private async Task ApplyProfileAsync()
    {
        var profile = SelectedProfile;
        if (profile is null) return;

        // La actualización visual ocurre dentro de la misma compuerta que la
        // aplicación: así el selector no puede quedar por delante del motor.
        await _profilePresentation.ApplyAsync(profile, PlaybackActive, Voices,
            applyToUi: (match, applied) =>
            {
                // El perfil ya persistió voz y motor: no repetir la escritura.
                _suppressSelectionPersistence = true;
                try { SelectedVoiceOption = match; }
                finally { _suppressSelectionPersistence = false; }

                ReadingRate = applied.Rate;
                ReadingVolume = applied.Volume;
                ReadingPitch = applied.Pitch;
            },
            reportStatus: status => ProfileStatus = status, ct: _lifetimeCts.Token);
    }

    private void OnSettingsSaveFailed(string message) => _dispatch(() => Status = message);
}
