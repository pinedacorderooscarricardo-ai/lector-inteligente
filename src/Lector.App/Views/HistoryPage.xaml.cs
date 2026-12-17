using Lector.Presentation.ViewModels;
using Lector.Shared.Errors;
using Lector.Shared.Models;

namespace Lector.App.Views;

public partial class HistoryPage : ContentPage
{
    private readonly MainViewModel _viewModel;

    public HistoryPage(MainViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
    }

    private async void OnOpenClicked(object? sender, EventArgs e)
    {
        if ((sender as Button)?.BindingContext is not ReadingHistoryEntry entry)
            return;

        try
        {
            if (await _viewModel.OpenHistoryEntryAsync(entry))
                await Shell.Current.GoToAsync("inicio");
        }
        catch (Exception ex)
        {
            _viewModel.HistoryStatus = $"Error: {UserFacingErrors.Describe(ex)}";
        }
    }

    private void OnDeleteClicked(object? sender, EventArgs e)
    {
        if ((sender as Button)?.BindingContext is ReadingHistoryEntry entry)
            _viewModel.DeleteHistoryEntry(entry);
    }

    private async void OnClearHistoryClicked(object? sender, EventArgs e)
    {
        try
        {
            var confirmed = await DisplayAlertAsync("Limpiar historial",
                "Se eliminarán todos los documentos del historial. Los archivos no se borran.",
                "Limpiar", "Cancelar");
            if (confirmed)
                _viewModel.ClearHistory();
        }
        catch (Exception ex)
        {
            _viewModel.HistoryStatus = $"Error: {UserFacingErrors.Describe(ex)}";
        }
    }
}
