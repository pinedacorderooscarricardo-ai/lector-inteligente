using System.Windows.Input;

namespace Lector.Presentation.Input;

/// <summary>
/// Implementación mínima de <see cref="ICommand"/> para que la capa de presentación
/// no dependa de MAUI. XAML enlaza cualquier <see cref="ICommand"/>; los comandos
/// asíncronos se ejecutan como en MAUI (sin bloquear el hilo de UI) y quien los crea
/// los envuelve en el manejo de errores del ViewModel. Mientras una ejecución
/// asíncrona sigue en vuelo, las llamadas repetidas a <see cref="Execute"/> se
/// ignoran (doble clic, doble toque): la operación no se duplica; al terminar,
/// el comando vuelve a aceptar ejecuciones.
/// </summary>
public sealed class ViewModelCommand : ICommand
{
    private readonly Func<Task>? _executeAsync;
    private readonly Action? _execute;
    private readonly Func<bool>? _canExecute;
    private int _isRunning;

    public ViewModelCommand(Action execute, Func<bool>? canExecute = null)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
    }

    public ViewModelCommand(Func<Task> executeAsync, Func<bool>? canExecute = null)
    {
        _executeAsync = executeAsync ?? throw new ArgumentNullException(nameof(executeAsync));
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => _canExecute?.Invoke() ?? true;

    public void Execute(object? parameter)
    {
        // Igual que MAUI: Execute no vuelve a comprobar CanExecute; el botón ya lo hizo
        // y las pruebas invocan el comando directamente.
        if (_execute is not null)
        {
            _execute();
            return;
        }

        if (Interlocked.CompareExchange(ref _isRunning, 1, 0) != 0)
            return;

        _ = RunAsync();
    }

    private async Task RunAsync()
    {
        try
        {
            await _executeAsync!();
        }
        finally
        {
            Interlocked.Exchange(ref _isRunning, 0);
        }
    }

    /// <summary>Reevalúa el estado de los controles enlazados tras cambiar el modelo.</summary>
    public void ChangeCanExecute() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
