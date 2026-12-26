using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows.Input;
using Lector.Core.Abstractions;
using Lector.Presentation.Input;
using Lector.Shared.Errors;

namespace Lector.Presentation.ViewModels;

/// <summary>
/// Pantalla de estado cuando el almacén local no se puede abrir. Distingue una
/// clave que no coincide con la base (se puede apartar la base sin borrarla y
/// empezar de cero) de una clave dañada, permisos o indisponibilidad temporal
/// (solo se ofrece reintentar o salir sin tocar los archivos).
/// </summary>
public sealed class StorageRecoveryViewModel : INotifyPropertyChanged
{
    private readonly IStorageRecovery _recovery;
    private readonly Action<string> _onRecovered;
    private readonly Action? _retry;
    private readonly Func<string, Task>? _exportDiagnostics;
    private readonly string _appVersion;
    private readonly string _platform;
    private readonly ViewModelCommand _recoverCommand;
    private readonly ViewModelCommand _retryCommand;
    private readonly ViewModelCommand _exportCommand;
    private readonly ViewModelCommand _exitCommand;
    private bool _isBusy;
    private string _errorMessage = string.Empty;
    private string _statusMessage = string.Empty;

    public StorageRecoveryViewModel(IStorageRecovery recovery, Action<string> onRecovered,
        Action? exit = null, StorageKeyFailureKind failureKind = StorageKeyFailureKind.KeyMismatch,
        Action? retry = null, Func<string, Task>? exportDiagnostics = null,
        string appVersion = "", string platform = "")
    {
        _recovery = recovery ?? throw new ArgumentNullException(nameof(recovery));
        _onRecovered = onRecovered ?? throw new ArgumentNullException(nameof(onRecovered));
        FailureKind = failureKind;
        _retry = retry;
        _exportDiagnostics = exportDiagnostics;
        _appVersion = appVersion;
        _platform = platform;
        _recoverCommand = new ViewModelCommand(RecoverAsync, () => !IsBusy && CanQuarantine);
        _retryCommand = new ViewModelCommand(Retry, () => !IsBusy && CanRetry);
        _exportCommand = new ViewModelCommand(ExportAsync, () => !IsBusy && CanExport);
        _exitCommand = new ViewModelCommand(() => exit?.Invoke(), () => !IsBusy);
    }

    public StorageKeyFailureKind FailureKind { get; }

    /// <summary>Solo una clave que no coincide permite apartar la base y empezar de cero.</summary>
    public bool CanQuarantine => FailureKind == StorageKeyFailureKind.KeyMismatch;

    public bool CanRetry => _retry is not null;

    /// <summary>
    /// Exportar el diagnóstico es voluntario y solo está disponible si el host
    /// entrega un destino (el portapapeles en la app MAUI).
    /// </summary>
    public bool CanExport => _exportDiagnostics is not null;

    public string Title => "No se puede abrir el almacén local";

    public string Explanation => FailureKind switch
    {
        StorageKeyFailureKind.MalformedKey =>
            "La clave de cifrado guardada en este dispositivo está dañada o tiene un formato no válido. " +
            "Por eso no se puede abrir la base de datos cifrada. " +
            "Tus preferencias, perfiles de voz e historial siguen guardados, pero no se pueden leer " +
            "hasta que se restaure una clave válida. La clave dañada no se reemplazará automáticamente.",
        StorageKeyFailureKind.AccessDenied =>
            "No hay permisos para acceder a la clave o a la base de datos del almacén local. " +
            "No se ha modificado ni borrado ningún archivo.",
        StorageKeyFailureKind.TemporarilyUnavailable =>
            "El almacenamiento local o la clave no están disponibles temporalmente. " +
            "Puede ocurrir si otro proceso está usando el almacén o el disco no responde. " +
            "No se ha modificado ni borrado ningún archivo.",
        StorageKeyFailureKind.ProviderUnavailable =>
            "El almacén seguro de claves del dispositivo no está disponible. " +
            "No se ha modificado ni borrado ningún archivo.",
        _ =>
            "La clave de cifrado de este dispositivo no coincide con la base de datos guardada. " +
            "Pasa, por ejemplo, si se perdió o se reemplazó el archivo de la clave. " +
            "Tus preferencias, perfiles de voz e historial siguen guardados, pero no se pueden " +
            "leer con la clave actual. Si la clave original se perdió, la base cifrada no se " +
            "podrá recuperar; por eso no se borra ni se reemplaza automáticamente."
    };

    public string ActionHint => FailureKind switch
    {
        StorageKeyFailureKind.MalformedKey =>
            "Si tienes una copia válida de la clave, restáurala y pulsa Reintentar. " +
            "Sin la clave correcta los datos cifrados no se pueden recuperar; no se reemplaza " +
            "la clave ni se borra la base automáticamente.",
        StorageKeyFailureKind.AccessDenied =>
            "Revisa los permisos de la carpeta de datos de la aplicación y vuelve a intentarlo.",
        StorageKeyFailureKind.TemporarilyUnavailable =>
            "Espera a que termine el otro proceso o vuelve a intentarlo cuando el almacenamiento esté disponible.",
        StorageKeyFailureKind.ProviderUnavailable =>
            "Comprueba que el almacén seguro del sistema esté disponible y vuelve a intentarlo.",
        _ =>
            "Si apartas la base y empiezas de cero, se creará un almacén nuevo y vacío. " +
            "La base actual y sus copias no se borran: se guardan en una carpeta aparte " +
            "(lector.db.keymismatch-<fecha>) dentro de la carpeta de datos de la aplicación, " +
            "por si más adelante recuperas la clave."
    };

    public string RecoverLabel => "Apartar la base y empezar de cero";

    public string RetryLabel => "Reintentar";

    public string ExportLabel => "Copiar diagnóstico sin datos privados";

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
            _retryCommand.ChangeCanExecute();
            _exportCommand.ChangeCanExecute();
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

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (_statusMessage == value)
                return;
            _statusMessage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasStatus));
        }
    }

    public bool HasStatus => StatusMessage.Length > 0;

    public ICommand RecoverCommand => _recoverCommand;

    public ICommand RetryCommand => _retryCommand;

    public ICommand ExportCommand => _exportCommand;

    public ICommand ExitCommand => _exitCommand;

    public event PropertyChangedEventHandler? PropertyChanged;

    private async Task RecoverAsync()
    {
        if (IsBusy || !CanQuarantine)
            return;

        IsBusy = true;
        ErrorMessage = string.Empty;
        StatusMessage = string.Empty;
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

    private void Retry()
    {
        if (IsBusy || !CanRetry)
            return;

        IsBusy = true;
        ErrorMessage = string.Empty;
        StatusMessage = string.Empty;
        try
        {
            _retry!();
        }
        catch (Exception ex)
        {
            ErrorMessage = "No se pudo abrir el almacén: " + UserFacingErrors.Describe(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ExportAsync()
    {
        if (IsBusy || !CanExport)
            return;

        ErrorMessage = string.Empty;
        StatusMessage = string.Empty;
        try
        {
            await _exportDiagnostics!(BuildDiagnosticReport());
            StatusMessage =
                "Diagnóstico copiado al portapapeles. No incluye rutas, claves ni datos personales.";
        }
        catch (Exception ex)
        {
            ErrorMessage = "No se pudo copiar el diagnóstico: " + UserFacingErrors.Describe(ex);
        }
    }

    /// <summary>
    /// Informe breve de solo lectura para soporte. Contiene únicamente campos
    /// permitidos y constantes: nunca rutas, claves, texto de documentos ni
    /// mensajes de excepción que puedan arrastrar datos privados.
    /// </summary>
    public string BuildDiagnosticReport(DateTimeOffset? timestampUtc = null)
    {
        var stamp = (timestampUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var report = new StringBuilder();
        report.AppendLine("Lector Inteligente - diagnostico de recuperacion del almacen");
        report.AppendLine("evento: apertura_almacen");
        report.AppendLine("estado: " + FailureKind);
        report.AppendLine("fecha_utc: " + stamp.ToString("O", CultureInfo.InvariantCulture));
        report.AppendLine("version_app: " + CleanDiagnosticField(_appVersion, "desconocida"));
        report.AppendLine("plataforma: " + CleanDiagnosticField(_platform, "desconocida"));
        report.Append("nota: sin rutas, claves, texto de documentos ni datos personales.");
        return report.ToString();
    }

    private static string CleanDiagnosticField(string value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;

        var filtered = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (char.IsLetterOrDigit(character) || character is '.' or '-' or '_' or ' ')
                filtered.Append(character);
        }

        var cleaned = filtered.ToString().Trim();
        if (cleaned.Length == 0)
            return fallback;
        return cleaned.Length <= 60 ? cleaned : cleaned[..60];
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
