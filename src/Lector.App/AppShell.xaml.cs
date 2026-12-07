using Lector.App.Views;

namespace Lector.App;

public partial class AppShell : Shell
{
    public AppShell(MainPage mainPage)
    {
        InitializeComponent();
        InicioContent.Content = mainPage;
    }
}
