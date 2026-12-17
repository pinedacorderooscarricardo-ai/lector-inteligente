using Lector.Presentation.ViewModels;

namespace Lector.App.Views;

public partial class CodeModePage : ContentPage
{
    public CodeModePage(MainViewModel viewModel)
    {
        InitializeComponent();
        ModesSlot.Content = Section("ReadingModesTemplate");
        AdvancedSlot.Content = Section("AdvancedTemplate");
        BindingContext = viewModel;
    }

    private static View Section(string key) =>
        (View)((DataTemplate)Application.Current!.Resources[key]).CreateContent();
}
