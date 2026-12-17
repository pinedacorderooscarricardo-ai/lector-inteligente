using Lector.Presentation.ViewModels;
using Lector.Shared.Errors;

namespace Lector.App.Views;

public partial class VoicesPage : ContentPage
{
    private readonly MainViewModel _viewModel;

    public VoicesPage(MainViewModel viewModel)
    {
        InitializeComponent();
        VoiceSlot.Content = Section("VoiceCardTemplate");
        ProfilesSlot.Content = Section("ProfilesTemplate");
        BindingContext = _viewModel = viewModel;
    }

    private static View Section(string key) =>
        (View)((DataTemplate)Application.Current!.Resources[key]).CreateContent();

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        try { await _viewModel.LoadVoicesAsync(); }
        catch (Exception ex)
        {
            _viewModel.VoiceStatus = $"No se pudieron cargar las voces: {UserFacingErrors.Describe(ex)}";
        }
    }
}
