using Android.App;
using Android.Content.PM;
using Android.OS;

namespace Lector.App;

// SingleTop (como la plantilla MAUI): evita una segunda Activity que MAUI no
// puede asociar a la ventana existente.
[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation |
                           ConfigChanges.UiMode | ConfigChanges.ScreenLayout |
                           ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
}
