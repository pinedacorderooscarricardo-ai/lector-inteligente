using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Lector.Core.Abstractions;
using Lector.Presentation.Input;
using Lector.Shared.Errors;

namespace Lector.Presentation.ViewModels;

/// <summary>
/// Pantalla de recuperación cuando el almacén local no se puede abrir porque la
/// clave actual no corresponde a la base cifrada (por ejemplo, se perdió el
/// archivo de la clave y se generó otra). Explica el problema y permite apartar
/// la base sin borrarla para empezar de cero con un almacén nuevo.
/// </summary>
public sealed class StorageRecoveryViewModel : INotifyPropertyChanged
{
    private readonly IStorageRecovery _recovery;
    private readonly Action<string> _onRecovered;
    private readonly ViewModelCommand _recoverCommand;
    private readonly ViewModelCommand _exitCommand;
    private bool _isBusy;
    private string _errorMessage = string.Empty;

    public StorageRecoveryViewModel(IStorageRecovery recovery, Action<string> onRecovered,
        Action? exit = null)
    {
        _recovery = recovery ?? throw new ArgumentNullException(nameof(recovery));
        _onRecovered = onRecovered ?? throw new ArgumentNullException(nameof(onRecovered));
        _recoverCommand = new ViewModelCommand(RecoverAsync, () => !IsBusy);
        _exitCommand = new ViewModelCommand(() => exit?.Invoke(), () => !IsBusy);
    }

    public string Title => "No se puede abrir el almacén local";

    public string Explanation =>
        "La clave de cifrado de este dispositivo no coincide con la base de datos guardada. " +
        "Pasa, por ejemplo, si se perdió o se reemplazó el archivo de la clave. " +
        "Tus preferencias, perfiles de voz e historial siguen guardados, pero no se pueden " +
        "leer con la clave actual.";

    public string ActionHint =>
        "Si apartas la base y empiezas de cero, se creará un almacén nuevo y vacío. " +
        "La base actual y sus copias no se borran: se guardan en una carpeta aparte " +
        "(lector.db.keymismatch-<fecha>) dentro de la carpeta de datos de la aplicación, " +
        "por si más adelante recuperas la clave.";

    public string RecoverLabel => "Apartar la base y empezar de cero";

    public string ExitLabel => "Salir sin cambiar nada";

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (_isBusy == value)
                return;
            _isBusy = value;
            OnPropertyChanged();
            _recoverCommand.ChangeCanExecute();
            _exitCommand.ChangeCanExecute();
        }
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (_errorMessage == value)
                return;
            _errorMessage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => ErrorMessage.Length > 0;

    public ICommand RecoverCommand => _recoverCommand;

    public ICommand ExitCommand => _exitCommand;

    public event PropertyChangedEventHandler? PropertyChanged;

    private async Task RecoverAsync()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        ErrorMessage = string.Empty;
        try
        {
            string location;
            try
            {
                // Mover archivos puede bloquearse brevemente (antivirus, disco
                // lento): se hace fuera del hilo de UI.
                location = await Task.Run(_recovery.QuarantineUnreadableStore);
            }
            catch (Exception ex)
            {
                ErrorMessage = "No se pudo apartar la base de datos: " +
                    UserFacingErrors.Describe(ex) +
                    " No se borró nada; puedes volver a intentarlo.";
                return;
            }

            try
            {
                // Si el almacén nuevo tampoco se puede abrir, el host lo notifica
                // con una excepción; la base anterior ya está a salvo.
                _onRecovered(location);
            }
            catch (Exception ex)
            {
                ErrorMessage = "La base se apartó, pero no se pudo abrir la aplicación: " +
                    UserFacingErrors.Describe(ex);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
