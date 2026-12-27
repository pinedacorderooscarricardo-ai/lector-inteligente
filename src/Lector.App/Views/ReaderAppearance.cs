using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Storage;

namespace Lector.App.Views;

/// <summary>Temas de lectura del panel «Aa». Claro para Papel/Sepia/Gris y oscuro para Noche.</summary>
internal enum ReaderThemePreset
{
    Papel,
    Sepia,
    Gris,
    Noche,
}

/// <summary>Colores efectivos de la superficie de lectura para un tema y modo OLED.</summary>
internal readonly record struct ReaderPalette(
    Color Background,
    Color Sidebar,
    Color SidebarBorder,
    Color SidebarText,
    Color SelectedBackground,
    Color SelectedText,
    Color Text,
    Color Muted,
    Color HighlightBackground,
    Color HighlightText,
    Color Ribbon,
    Color PlayerBar,
    Color Divider,
    Color PopupBackground,
    Color PopupBorder,
    Color Accent,
    Color AccentSoft,
    Color Track);

/// <summary>
/// Apariencia del lector: tema de lectura (4 paletas), pantalla OLED y fuente.
/// Persiste en Preferences propias de la capa de app y aplica la paleta como
/// recursos dinámicos de la aplicación; el tema claro/oscuro base sigue usando
/// AppThemeHelper para que el resto de páginas mantenga AppThemeBinding.
/// </summary>
internal static class ReaderAppearance
{
    private const string PresetKey = "ReaderThemePreset";
    private const string OledKey = "ReaderOled";
    private const string FontKey = "ReaderFontFamily";

    /// <summary>Fuente serif incluida en la app (SIL OFL, ver Resources/Fonts/OFL-Literata.txt).</summary>
    public const string FontSerif = "Literata";

    /// <summary>Fuente del sistema: se usa dejando FontFamily vacío.</summary>
    public const string FontSystem = "Sistema";

    public const string FontSerifFamily = "Literata-Regular";
    public const string FontSerifItalicFamily = "Literata-Italic";

    public static ReaderPalette Current { get; private set; } = PaletteFor(ReaderThemePreset.Papel, oled: false);

    /// <summary>
    /// Tema guardado, reconciliado con el tema claro/oscuro efectivo: si el usuario
    /// cambió el tema desde Configuración se respeta ese cambio (Noche ↔ oscuro).
    /// </summary>
    public static ReaderThemePreset LoadPreset(Application? app)
    {
        var dark = AppThemeHelper.EffectiveTheme(app) == AppTheme.Dark;
        var saved = Preferences.Get(PresetKey, string.Empty);
        var hasSaved = Enum.TryParse<ReaderThemePreset>(saved, out var preset);
        if (dark)
            return ReaderThemePreset.Noche;
        if (hasSaved && preset != ReaderThemePreset.Noche)
            return preset;
        return ReaderThemePreset.Papel;
    }

    public static bool LoadOled() => Preferences.Get(OledKey, false);

    public static string LoadFont() =>
        Preferences.Get(FontKey, FontSerif) == FontSystem ? FontSystem : FontSerif;

    public static void SaveFont(string font) => Preferences.Set(FontKey, font);

    /// <summary>Familia registrada para la opción elegida; null deja la fuente del sistema.</summary>
    public static string? FontFamilyOf(string option) =>
        option == FontSystem ? null : FontSerifFamily;

    /// <summary>Aplica tema base claro/oscuro, paleta del lector y persistencia.</summary>
    public static void Apply(Application app, ReaderThemePreset preset, bool oled)
    {
        // OLED implica fondo negro puro con texto claro: siempre va sobre Noche.
        if (oled)
            preset = ReaderThemePreset.Noche;

        var dark = preset == ReaderThemePreset.Noche;
        AppThemeHelper.Apply(app, dark ? AppTheme.Dark : AppTheme.Light);
        Preferences.Set(PresetKey, preset.ToString());
        Preferences.Set(OledKey, oled);

        Current = PaletteFor(preset, oled);
        ApplyResources(app.Resources, Current);
    }

    private static void ApplyResources(ResourceDictionary resources, ReaderPalette p)
    {
        resources["ReaderBackground"] = p.Background;
        resources["SidebarBackground"] = p.Sidebar;
        resources["SidebarBorder"] = p.SidebarBorder;
        resources["SidebarItemText"] = p.SidebarText;
        resources["SidebarItemSelectedBackground"] = p.SelectedBackground;
        resources["SidebarItemSelectedForeground"] = p.SelectedText;
        resources["ReaderText"] = p.Text;
        resources["ReaderMuted"] = p.Muted;
        resources["HighlightBackground"] = p.HighlightBackground;
        resources["HighlightText"] = p.HighlightText;
        resources["HighlightRibbon"] = p.Ribbon;
        resources["PlayerBarBackground"] = p.PlayerBar;
        resources["DividerColor"] = p.Divider;
        resources["PopupBackground"] = p.PopupBackground;
        resources["PopupBorder"] = p.PopupBorder;
        resources["Accent"] = p.Accent;
        resources["AccentSoft"] = p.AccentSoft;
        resources["TrackColor"] = p.Track;
    }

    private static ReaderPalette PaletteFor(ReaderThemePreset preset, bool oled)
    {
        if (oled)
        {
            return new ReaderPalette(
                Background: Hex("#000000"),
                Sidebar: Hex("#060606"),
                SidebarBorder: Hex("#1C1C1C"),
                SidebarText: Hex("#EFE6DE"),
                SelectedBackground: Hex("#8E1D2B"),
                SelectedText: Hex("#FFFFFF"),
                Text: Hex("#F4EDE6"),
                Muted: Hex("#B5A79D"),
                HighlightBackground: Hex("#3B141C"),
                HighlightText: Hex("#F8D7DC"),
                Ribbon: Hex("#C45766"),
                PlayerBar: Hex("#050505"),
                Divider: Hex("#1E1E1E"),
                PopupBackground: Hex("#0D0D0D"),
                PopupBorder: Hex("#2A2A2A"),
                Accent: Hex("#E7B3BA"),
                AccentSoft: Hex("#3A1A20"),
                Track: Hex("#2E2E2E"));
        }

        return preset switch
        {
            ReaderThemePreset.Sepia => new ReaderPalette(
                Background: Hex("#F4E8D0"),
                Sidebar: Hex("#EDE0C4"),
                SidebarBorder: Hex("#DCCBA8"),
                SidebarText: Hex("#3B2F22"),
                SelectedBackground: Hex("#75131F"),
                SelectedText: Hex("#FFFFFF"),
                Text: Hex("#3A2E20"),
                Muted: Hex("#7B6A55"),
                HighlightBackground: Hex("#EAD4AC"),
                HighlightText: Hex("#5E2A12"),
                Ribbon: Hex("#75131F"),
                PlayerBar: Hex("#EFE2C6"),
                Divider: Hex("#DCCBA8"),
                PopupBackground: Hex("#F8EEDB"),
                PopupBorder: Hex("#DCCBA8"),
                Accent: Hex("#75131F"),
                AccentSoft: Hex("#EAD4AC"),
                Track: Hex("#D8C7A6")),
            ReaderThemePreset.Gris => new ReaderPalette(
                Background: Hex("#EAEAE8"),
                Sidebar: Hex("#E0E0DE"),
                SidebarBorder: Hex("#CECECB"),
                SidebarText: Hex("#262626"),
                SelectedBackground: Hex("#75131F"),
                SelectedText: Hex("#FFFFFF"),
                Text: Hex("#232323"),
                Muted: Hex("#666666"),
                HighlightBackground: Hex("#D6D6D3"),
                HighlightText: Hex("#1F1F1F"),
                Ribbon: Hex("#75131F"),
                PlayerBar: Hex("#E2E2E0"),
                Divider: Hex("#CFCFCC"),
                PopupBackground: Hex("#F3F3F1"),
                PopupBorder: Hex("#CFCFCC"),
                Accent: Hex("#75131F"),
                AccentSoft: Hex("#D6D6D3"),
                Track: Hex("#C8C8C5")),
            ReaderThemePreset.Noche => new ReaderPalette(
                Background: Hex("#17120F"),
                Sidebar: Hex("#1C1613"),
                SidebarBorder: Hex("#322924"),
                SidebarText: Hex("#EFE6DE"),
                SelectedBackground: Hex("#8E1D2B"),
                SelectedText: Hex("#FFFFFF"),
                Text: Hex("#F4EDE6"),
                Muted: Hex("#B5A79D"),
                HighlightBackground: Hex("#4A1F26"),
                HighlightText: Hex("#F8D7DC"),
                Ribbon: Hex("#C45766"),
                PlayerBar: Hex("#1B1512"),
                Divider: Hex("#332A25"),
                PopupBackground: Hex("#241D19"),
                PopupBorder: Hex("#3A302A"),
                Accent: Hex("#E7B3BA"),
                AccentSoft: Hex("#4A1F26"),
                Track: Hex("#3A302A")),
            _ => new ReaderPalette(
                Background: Hex("#FAF7F2"),
                Sidebar: Hex("#F2EFEA"),
                SidebarBorder: Hex("#E4DED6"),
                SidebarText: Hex("#2F2925"),
                SelectedBackground: Hex("#75131F"),
                SelectedText: Hex("#FFFFFF"),
                Text: Hex("#2B2521"),
                Muted: Hex("#7A6F68"),
                HighlightBackground: Hex("#F6D8DC"),
                HighlightText: Hex("#7C1624"),
                Ribbon: Hex("#75131F"),
                PlayerBar: Hex("#F8F5F0"),
                Divider: Hex("#E6E0D8"),
                PopupBackground: Hex("#FBFAF6"),
                PopupBorder: Hex("#E7DFD6"),
                Accent: Hex("#75131F"),
                AccentSoft: Hex("#F5D7DB"),
                Track: Hex("#DCD8D2")),
        };
    }

    private static Color Hex(string value) => Color.FromArgb(value);
}
