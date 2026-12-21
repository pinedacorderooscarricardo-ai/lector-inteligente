using System.Diagnostics;
using Lector.App.Views;
using Lector.Core.Abstractions;

namespace Lector.App;

public partial class App : Application
{
    // Al suspender no se bloquea la UI esperando todo el plazo del almacén: se
    // espera un margen corto y el resto sigue en segundo plano.
    private static readonly TimeSpan SleepFlushTimeout = TimeSpan.FromSeconds(5);
    private readonly Func<AppShell> _resolveShell;
    private readonly IPreferencesStore _preferences;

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
        // localizador de servicios. Se crea uno por ventana: reutilizar el Shell
        // tras recrear la Activity (Android) dejaría visuales atados a la anterior.
        var window = new Window(_resolveShell());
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
        window.Destroying += (_, _) => FlushPendingWrites(blocking: true);
        return window;
    }

    /// <summary>
    /// Android puede matar el proceso tras suspender la app: se vacía la cola de
    /// escritura de preferencias con una espera acotada para no perder la última.
    /// </summary>
    protected override void OnSleep()
    {
        FlushPendingWrites(blocking: false);
        base.OnSleep();
    }

    /// <summary>
    /// Vuelca la cola de preferencias. Al cerrar (<paramref name="blocking"/>) se
    /// espera el plazo completo que declara el almacén (cubre su busy_timeout con
    /// margen) porque el proceso termina justo después; al suspender solo un
    /// margen corto, para no congelar la UI ni arriesgar un ANR en Android.
    /// </summary>
    private void FlushPendingWrites(bool blocking)
    {
        var flush = _preferences.FlushAsync();
        var timeout = blocking ? _preferences.FlushTimeout : SleepFlushTimeout;
        try
        {
            if (flush.Wait(timeout))
                return;
            Trace.TraceWarning(
                $"El volcado de preferencias no terminó en {timeout.TotalSeconds:0} s: sigue en segundo plano.");
        }
        catch (AggregateException ex)
        {
            // Un fallo de guardado no debe impedir suspender o cerrar.
            Trace.TraceWarning($"El volcado de preferencias falló: {ex.GetBaseException().Message}");
            return;
        }

        // La tarea abandonada no debe quedar sin observar si falla después.
        _ = flush.ContinueWith(
            static task => Trace.TraceWarning(
                $"El volcado de preferencias en segundo plano falló: {task.Exception?.GetBaseException().Message}"),
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }
}
