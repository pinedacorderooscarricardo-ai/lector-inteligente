namespace Lector.App.Resources.Styles;

/// <summary>
/// Diccionario de plantillas compartidas. Con x:Class y x:DataType en cada
/// DataTemplate para que XamlC compile sus bindings igual que en las páginas
/// (los diccionarios sueltos sin clase exigen bindings compilados por elemento).
/// </summary>
public partial class Templates : ResourceDictionary
{
    public Templates()
    {
        InitializeComponent();
    }
}
