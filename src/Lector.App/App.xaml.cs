using Lector.App.Views;
using Lector.Core.Abstractions;

namespace Lector.App;

public partial class App : Application
{
    private readonly Func<AppShell> _resolveShell;
    private readonly IPreferencesStore _preferences;
    private AppShell? _shell;

    public App(Func<AppShell> resolveShell, IPreferencesStore preferences)
    {
        // InitializeComponent carga App.xaml (Colors/Styles). Debe ejecutarse antes
        // de crear ninguna página: MainPage usa StaticResource de esos diccionarios.
        InitializeComponent();
        // Reaplica el tema claro/oscuro elegido en la sesión anterior, si lo hay.
        AppThemeHelper.ApplySaved(this);
        _resolveShell = resolveShell ?? throw new ArgumentNullException(nameof(resolveShell));
        _preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        // El shell se resuelve aquí, no en el constructor: si se inyectara en App,
        // el contenedor construiría MainPage antes de InitializeComponent y sus
        // StaticResource (AppBackground, etc.) aún no existirían. La factoría
        // diferida mantiene explícita esa dependencia sin convertir App en un
        // localizador de servicios.
        _shell ??= _resolveShell();
        var window = new Window(_shell);
#if WINDOWS
        // Abre con un tamaño en el que se ven la barra lateral, el editor y el
        // reproductor. Se calcula desde la pantalla (píxeles / densidad) porque
        // un tamaño fijo mayor que el escritorio volvería a dejar el reproductor
        // fuera de la ventana. El mínimo coincide con el ancho en el que la
        // página cambia a una sola columna desplazable.
        var display = DeviceDisplay.Current.MainDisplayInfo;
        var availableWidth = display.Density > 0 ? display.Width / display.Density : 0;
        var availableHeight = display.Density > 0 ? display.Height / display.Density : 0;
        if (availableWidth > 0 && availableHeight > 0)
        {
            window.Width = Math.Clamp(Math.Round(availableWidth * 0.88), 900, 1320);
            window.Height = Math.Clamp(Math.Round(availableHeight * 0.86), 520, 860);
            window.MinimumWidth = Math.Min(900, window.Width);
            window.MinimumHeight = Math.Min(520, window.Height);
        }
#endif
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
