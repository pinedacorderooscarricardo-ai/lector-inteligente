using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Storage;

namespace Lector.App.Views;

/// <summary>
/// Tema claro/oscuro elegido por el usuario: <see cref="Application.UserAppTheme"/>
/// es solo de sesión, así que la elección se persiste con Preferences (clave
/// propia de la capa de app) y se reaplica al arrancar. Centraliza la lógica que
/// antes estaba duplicada en el code-behind de MainPage y SettingsPage.
/// </summary>
internal static class AppThemeHelper
{
    private const string ThemeKey = "AppTheme";

    /// <summary>Tema realmente aplicado: el fijado por el usuario o, si es «Unspecified», el del sistema.</summary>
    public static AppTheme EffectiveTheme(Application? app)
    {
        var user = app?.UserAppTheme ?? AppTheme.Unspecified;
        return user != AppTheme.Unspecified ? user : AppInfo.RequestedTheme;
    }

    /// <summary>Aplica la elección guardada (si la hay) al arrancar la aplicación.</summary>
    public static void ApplySaved(Application app)
    {
        var saved = Preferences.Get(ThemeKey, string.Empty);
        app.UserAppTheme = saved switch
        {
            nameof(AppTheme.Light) => AppTheme.Light,
            nameof(AppTheme.Dark) => AppTheme.Dark,
            _ => AppTheme.Unspecified,
        };
    }

    /// <summary>Aplica y persiste un tema concreto (lo usan el botón de Configuración y los temas del lector).</summary>
    public static void Apply(Application app, AppTheme theme)
    {
        app.UserAppTheme = theme;
        Preferences.Set(ThemeKey, theme.ToString());
    }

    /// <summary>Alterna claro/oscuro, lo aplica y lo persiste. Devuelve el tema efectivo resultante.</summary>
    public static AppTheme Toggle(Application app)
    {
        var next = EffectiveTheme(app) == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark;
        Apply(app, next);
        return next;
    }
}
