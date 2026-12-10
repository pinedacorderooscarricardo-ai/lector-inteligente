using Lector.Core.Abstractions;

namespace Lector.App;

public partial class App : Application
{
    private readonly AppShell _shell;
    private readonly IPreferencesStore _preferences;

    public App(AppShell shell, IPreferencesStore preferences)
    {
        InitializeComponent();
        _shell = shell;
        _preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var window = new Window(_shell);
        // En Windows el cierre de la ventana es el último aviso útil para volcar
        // escrituras pendientes (OnSleep no siempre se invoca al cerrar).
        window.Destroying += (_, _) => FlushPendingWrites();
        return window;
    }

    /// <summary>
    /// Android puede matar el proceso tras suspender la app: se vacía la cola de
    /// escritura de preferencias con una espera acotada para no perder la última.
    /// </summary>
    protected override void OnSleep()
    {
        FlushPendingWrites();
        base.OnSleep();
    }

    private void FlushPendingWrites()
    {
        try
        {
            // Espera acotada en el hilo de UI: cerrar/suspender exige un volcado
            // síncrono, pero nunca debe colgar la aplicación indefinidamente.
            // 5 s alineado con busy_timeout de SQLite (una transacción legítima
            // puede agotarlo); el resultado se ignora a propósito: suspender o
            // cerrar no debe fallar por un guardado, pero tampoco perderlo si
            // cabe en el margen.
            _preferences.FlushAsync().Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
            // Un fallo de guardado no debe impedir suspender o cerrar.
        }
    }
}
