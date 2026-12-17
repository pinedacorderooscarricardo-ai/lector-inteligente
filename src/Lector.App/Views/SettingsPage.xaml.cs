using Lector.Presentation.ViewModels;
using Lector.Shared.Errors;

namespace Lector.App.Views;

/// <summary>
/// Configuración por categorías como página Shell (ya no modal): comparte el
/// MainViewModel singleton con el resto de páginas, sin estado duplicado.
/// </summary>
public partial class SettingsPage : ContentPage
{
    private readonly MainViewModel _viewModel;

    public SettingsPage(MainViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        SyncThemeButton();
        try { await _viewModel.LoadVoicesAsync(); }
        catch (Exception ex)
        {
            _viewModel.VoiceStatus = $"No se pudieron cargar las voces: {UserFacingErrors.Describe(ex)}";
        }
    }

    private void SyncThemeButton()
    {
        if (SettingsThemeButton is null)
            return;

        var dark = AppThemeHelper.EffectiveTheme(Application.Current) == AppTheme.Dark;
        SettingsThemeButton.Text = dark ? "☀ Modo claro" : "🌙 Modo oscuro";
    }

    private void OnThemeClicked(object? sender, EventArgs e)
    {
        var app = Application.Current;
        if (app is null) return;
        AppThemeHelper.Toggle(app);
        SyncThemeButton();
    }

    private async void OnAboutClicked(object? sender, EventArgs e)
    {
        try
        {
            await DisplayAlertAsync("Acerca de Lector Inteligente",
                "Lector de texto y código en voz alta, sin conexión a Internet.\n\n" +
                "Lee documentos, textos, código, emojis y números en Android y Windows.",
                "Aceptar");
        }
        catch (Exception ex)
        {
            _viewModel.Status = $"Error: {UserFacingErrors.Describe(ex)}";
        }
    }
}
