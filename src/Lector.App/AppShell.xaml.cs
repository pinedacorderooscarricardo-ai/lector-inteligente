using Lector.App.Views;

namespace Lector.App;

public partial class AppShell : Shell
{
    public AppShell(MainPage mainPage, VoicesPage voicesPage, CodeModePage codeModePage,
        SettingsPage settingsPage, HistoryPage historyPage)
    {
        InitializeComponent();
        InicioContent.Content = mainPage;
        VocesContent.Content = voicesPage;
        CodigoContent.Content = codeModePage;
        ConfiguracionContent.Content = settingsPage;
        HistorialContent.Content = historyPage;
    }
}
