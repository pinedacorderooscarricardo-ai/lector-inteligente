using Lector.Presentation.ViewModels;

namespace Lector.App.Views;

public partial class RecoveryPage : ContentPage
{
    public RecoveryPage(StorageRecoveryViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }
}
