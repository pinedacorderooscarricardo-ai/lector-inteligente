namespace Lector.App.Resources.Styles;

/// <summary>
/// Diccionario de plantillas compartidas. Con x:Class para que XamlC compile sus
/// bindings igual que en las páginas (los diccionarios sueltos sin clase exigen
/// bindings compilados por elemento y marcan AutomationProperties.Name).
/// </summary>
public partial class Templates : ResourceDictionary
{
    public Templates()
    {
        InitializeComponent();
    }
}
