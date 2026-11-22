using Lector.App.ViewModels;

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
        // LoadVoicesAsync evita enumeraciones repetidas: solo consulta una vez, salvo
        // que el usuario pulse "Actualizar voces" o cambie el modo offline.
        await _viewModel.LoadVoicesAsync();
    }
}
