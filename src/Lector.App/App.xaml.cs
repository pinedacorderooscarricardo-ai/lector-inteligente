using System.Diagnostics;
using Lector.App.Views;
using Lector.Core.Abstractions;
using Lector.Presentation.Platform;
using Lector.Presentation.ViewModels;
using Lector.Shared.Errors;

namespace Lector.App;

public partial class App : Application
{
    // Al suspender no se bloquea la UI esperando todo el plazo del almacén: se
    // espera un margen corto y el resto sigue en segundo plano.
    private static readonly TimeSpan SleepFlushTimeout = TimeSpan.FromSeconds(5);
    private readonly Func<AppShell> _resolveShell;
    private readonly Func<IPreferencesStore> _resolvePreferences;
    private readonly IStorageRecovery _storageRecovery;
    private readonly IDiagnosticsSink _diagnostics;
    private readonly IClipboardService _clipboard;
    // Nulo mientras solo se muestra la pantalla de recuperación: el almacén aún
    // no se ha podido abrir y no hay cola de preferencias que volcar.
    private IPreferencesStore? _preferences;

    public App(Func<AppShell> resolveShell, Func<IPreferencesStore> resolvePreferences,
        IStorageRecovery storageRecovery, IDiagnosticsSink diagnostics, IClipboardService clipboard)
    {
        // InitializeComponent carga App.xaml (Colors/Styles). Debe ejecutarse antes
        // de crear ninguna página: MainPage usa StaticResource de esos diccionarios.
        InitializeComponent();
        // Reaplica el tema claro/oscuro elegido en la sesión anterior, si lo hay.
        AppThemeHelper.ApplySaved(this);
        _resolveShell = resolveShell ?? throw new ArgumentNullException(nameof(resolveShell));
        _resolvePreferences = resolvePreferences ??
            throw new ArgumentNullException(nameof(resolvePreferences));
        _storageRecovery = storageRecovery ??
            throw new ArgumentNullException(nameof(storageRecovery));
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        // El shell se resuelve aquí, no en el constructor: si se inyectara en App,
        // el contenedor construiría MainPage antes de InitializeComponent y sus
        // StaticResource (AppBackground, etc.) aún no existirían. La factoría
        // diferida mantiene explícita esa dependencia sin convertir App en un
        // localizador de servicios. Se crea uno por ventana: reutilizar el Shell
        // tras recrear la Activity (Android) dejaría visuales atados a la anterior.
        //
        // Las preferencias también se resuelven aquí (no en el constructor): así
        // un almacén que no se puede abrir con la clave actual no tumba el
        // arranque; se captura y se ofrece la pantalla de recuperación.
        Window? window = null;
        Page rootPage;
        try
        {
            rootPage = _resolveShell();
            _preferences = _resolvePreferences();
        }
        catch (StorageKeyAccessException ex)
        {
            _diagnostics.Log(DiagnosticLevel.Error, nameof(App),
                $"No se pudo abrir el almacén con la clave actual ({ex.Kind}): " +
                "se muestra una pantalla de estado sin modificar archivos.",
                ex);
            rootPage = CreateRecoveryPage(() => window!, ex.Kind);
        }

        window = new Window(rootPage);
#if WINDOWS
        // Barra de título vino oscuro con texto crema, como la referencia visual.
        window.HandlerChanged += (_, _) => ApplyTitleBarColors(window);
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

#if WINDOWS
    /// <summary>
    /// Pinta la barra de título nativa de Windows (fondo vino, botones crema).
    /// En versiones sin personalización de barra de título se conserva la nativa.
    /// </summary>
    private static void ApplyTitleBarColors(Window window)
    {
        if (window.Handler?.PlatformView is not Microsoft.UI.Xaml.Window nativeWindow)
            return;

        try
        {
            // global:: evita que el namespace Windows choque con Application.Windows.
            static global::Windows.UI.Color Rgb(byte r, byte g, byte b) =>
                global::Windows.UI.Color.FromArgb(255, r, g, b);

            var titleBar = nativeWindow.AppWindow.TitleBar;
            var background = Rgb(0x5E, 0x11, 0x19);
            var foreground = Rgb(0xF8, 0xEF, 0xE7);
            var muted = Rgb(0xB8, 0x9A, 0x9D);
            titleBar.BackgroundColor = background;
            titleBar.ForegroundColor = foreground;
            titleBar.InactiveBackgroundColor = background;
            titleBar.InactiveForegroundColor = muted;
            titleBar.ButtonBackgroundColor = background;
            titleBar.ButtonForegroundColor = foreground;
            titleBar.ButtonHoverBackgroundColor = Rgb(0x75, 0x13, 0x1F);
            titleBar.ButtonHoverForegroundColor = foreground;
            titleBar.ButtonPressedBackgroundColor = Rgb(0x43, 0x0C, 0x12);
            titleBar.ButtonPressedForegroundColor = foreground;
            titleBar.ButtonInactiveBackgroundColor = background;
            titleBar.ButtonInactiveForegroundColor = muted;
        }
        catch (Exception)
        {
            // La barra de título nativa sigue siendo funcional aunque no se pueda personalizar.
        }
    }
#endif

    /// <summary>
    /// Pantalla que explica el estado del almacén. Solo la clave que no coincide
    /// ofrece apartar la base (sin borrarla) y empezar de cero; los demás fallos
    /// permiten reintentar o salir sin tocar archivos. Se construye como raíz de
    /// la ventana porque el resto de la app depende del almacén.
    /// </summary>
    private Page CreateRecoveryPage(Func<Window> getWindow, StorageKeyFailureKind failureKind)
    {
        var viewModel = new StorageRecoveryViewModel(
            _storageRecovery,
            location => SwitchToMainShell(getWindow(), location),
            exit: () => Application.Current?.Quit(),
            failureKind: failureKind,
            retry: () => SwitchToMainShell(getWindow(), quarantineFolder: null),
            exportDiagnostics: text => _clipboard.SetTextAsync(text),
            appVersion: typeof(App).Assembly.GetName().Version?.ToString() ?? string.Empty,
            platform: OperatingSystem.IsWindows() ? "windows" :
                OperatingSystem.IsAndroid() ? "android" : "unknown");
        return new RecoveryPage(viewModel);
    }

    /// <summary>
    /// Sustituye la pantalla de estado por la aplicación normal una vez apartada
    /// una base incompatible o cuando el usuario reintenta tras corregir la clave
    /// o los permisos. Si el almacén sigue sin poder abrirse, la excepción llega
    /// al ViewModel, que la muestra en la propia pantalla.
    /// </summary>
    private void SwitchToMainShell(Window window, string? quarantineFolder)
    {
        if (!string.IsNullOrEmpty(quarantineFolder))
        {
            _diagnostics.Log(DiagnosticLevel.Information, nameof(App),
                "Almacén incompatible apartado: se abre un almacén nuevo.");
        }
        else
        {
            _diagnostics.Log(DiagnosticLevel.Information, nameof(App),
                "Reintento de apertura del almacén tras un error de clave.");
        }
        var shell = _resolveShell();
        _preferences = _resolvePreferences();
        window.Page = shell;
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
        var preferences = _preferences;
        if (preferences is null)
            return;
        var flush = preferences.FlushAsync();
        var timeout = blocking ? preferences.FlushTimeout : SleepFlushTimeout;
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
