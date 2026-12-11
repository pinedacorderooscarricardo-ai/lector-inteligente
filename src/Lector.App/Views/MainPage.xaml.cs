using Lector.App.ViewModels;
using Lector.Shared.Errors;
using Microsoft.Maui.ApplicationModel;

namespace Lector.App.Views;

public partial class MainPage : ContentPage
{
    private readonly MainViewModel _viewModel;

    public MainPage(MainViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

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

    /// <summary>
    /// Tema realmente aplicado: el fijado por el usuario (UserAppTheme) o, si es
    /// «Unspecified», el del sistema (AppInfo.RequestedTheme).
    /// </summary>
    private static AppTheme EffectiveTheme()
    {
        var user = Application.Current?.UserAppTheme ?? AppTheme.Unspecified;
        return user != AppTheme.Unspecified ? user : AppInfo.RequestedTheme;
    }

    /// <summary>La pastilla refleja el tema vigente; al pulsarla se alterna claro/oscuro.</summary>
    private void SyncThemeButton()
    {
        ThemeButton.Text = EffectiveTheme() == AppTheme.Dark ? "☀  Modo Oscuro" : "🌙  Modo Claro";
    }

    private void OnThemeClicked(object? sender, EventArgs e)
    {
        var app = Application.Current;
        if (app is null) return;
        app.UserAppTheme = EffectiveTheme() == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark;
        SyncThemeButton();
    }

    private async void OnInicioClicked(object? sender, EventArgs e)
    {
        try { await WideCenterScroll.ScrollToAsync(0, 0, false); }
        catch (Exception ex)
        {
            _viewModel.Status = $"Error: {UserFacingErrors.Describe(ex)}";
        }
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
