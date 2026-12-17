using Lector.Presentation.ViewModels;
using Lector.Shared.Errors;

namespace Lector.App.Views;

public partial class MainPage : ContentPage
{
    private readonly MainViewModel _viewModel;

    public MainPage(MainViewModel viewModel)
    {
        InitializeComponent();
        AssignTemplates();
        BindingContext = _viewModel = viewModel;
    }

    /// <summary>
    /// Las secciones son DataTemplate de App.xaml (Templates.xaml) instanciadas aquí:
    /// ContentView no expone ContentTemplate en MAUI, así que el contenido se crea
    /// con CreateContent() y se asigna a Content. El BindingContext de la página
    /// fluye igual a cada plantilla instanciada.
    /// </summary>
    private void AssignTemplates()
    {
        EditorSlot.Content = Section("EditorCardTemplate");
        ModesSlot.Content = Section("ReadingModesTemplate");
        PlayerSlot.Content = Section("PlayerTemplate");
    }

    private static View Section(string key) =>
        (View)((DataTemplate)Application.Current!.Resources[key]).CreateContent();

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        SyncThemeButton();
        // LoadVoicesAsync evita enumeraciones repetidas: solo consulta una vez, salvo
        // que el usuario pulse "Actualizar voces" o cambie el modo offline.
        // async void es lo único que la firma permite: cualquier fallo se
        // traduce a VoiceStatus en vez de escapar al bucle de eventos.
        try { await _viewModel.LoadVoicesAsync(); }
        catch (Exception ex)
        {
            _viewModel.VoiceStatus = $"No se pudieron cargar las voces: {UserFacingErrors.Describe(ex)}";
        }
    }

    private void SyncThemeButton()
    {
        var dark = AppThemeHelper.EffectiveTheme(Application.Current) == AppTheme.Dark;
        ThemeButton.Text = dark ? "☀" : "🌙";
    }

    private void OnThemeClicked(object? sender, EventArgs e)
    {
        var app = Application.Current;
        if (app is null) return;
        AppThemeHelper.Toggle(app);
        SyncThemeButton();
    }

    private async void OnSettingsClicked(object? sender, EventArgs e)
    {
        try { await Shell.Current.GoToAsync("configuracion"); }
        catch (Exception ex)
        {
            _viewModel.Status = $"Error al abrir la configuración: {UserFacingErrors.Describe(ex)}";
        }
    }
}
