using System.ComponentModel;
using System.Globalization;
using Lector.Presentation.ViewModels;
using Lector.Shared.Errors;
using Microsoft.Maui.Graphics;

namespace Lector.App.Views;

public partial class MainPage : ContentPage
{
    private static readonly string[] FontChoices = { ReaderAppearance.FontSerif, ReaderAppearance.FontSystem };
    private static readonly double[] BaseSpeedValues = { 0.5, 0.75, 1.0, 1.25, 1.5, 2.0 };
    // Tamaños del panel Aa: pequeño, mediano (100 %) y grande.
    private static readonly double[] SizePresets = { 0.9, 1.0, 1.4 };

    private readonly MainViewModel _viewModel;
    private bool _editing;
    private bool _syncingAppearance;
    private bool _syncingPlayer;
    private bool _subscribed;
    private string _readerFont = ReaderAppearance.FontSerif;
    private ReaderThemePreset _preset = ReaderThemePreset.Papel;
    private bool _oled;
    private List<(double Value, string Label)> _speedChoices = new();

    public MainPage(MainViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
#if WINDOWS
        // En Windows la navegación propia es la barra lateral; las páginas de
        // sección conservan la navegación de Shell para poder volver a Leer.
        Shell.SetTabBarIsVisible(this, false);
#endif
        _readerFont = ReaderAppearance.LoadFont();
        FontPicker.ItemsSource = FontChoices;

        var app = Application.Current;
        _preset = ReaderAppearance.LoadPreset(app);
        _oled = ReaderAppearance.LoadOled();
        if (_oled)
            _preset = ReaderThemePreset.Noche;
        ApplyReaderAppearance();
        SyncSpeedPicker();
    }

    // ---------- Ciclo de vida ----------

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        SubscribeViewModel();
        SyncPresetFromEffectiveTheme();
        _readerFont = ReaderAppearance.LoadFont();
        SyncAppearanceControls();
        SyncSpeedPicker();
        UpdateReaderView();
        UpdateNowPlaying();
        UpdateSymbolsIndicator();
        UpdateBackState();
        UpdateWindowTitle();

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

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        UnsubscribeViewModel();
        HideAppearance();
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        if (width <= 0)
            return;

        var showSidebar = width >= 760;
        if (Sidebar.IsVisible == showSidebar)
            return;

        Sidebar.IsVisible = showSidebar;
        RootGrid.ColumnDefinitions[0].Width = showSidebar ? new GridLength(236) : new GridLength(0);
    }

    private void SubscribeViewModel()
    {
        if (_subscribed)
            return;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _subscribed = true;
    }

    private void UnsubscribeViewModel()
    {
        if (!_subscribed)
            return;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _subscribed = false;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.Text):
                UpdateReaderView();
                UpdateBackState();
                UpdateWindowTitle();
                break;
            case nameof(MainViewModel.CurrentText):
                UpdateReaderView();
                UpdateNowPlaying();
                break;
            case nameof(MainViewModel.Status):
                UpdateNowPlaying();
                break;
            case nameof(MainViewModel.ReaderFontSize):
                ApplyReaderTypography();
                UpdateSizeTiles();
                break;
            case nameof(MainViewModel.SymbolsEnabled):
                UpdateSymbolsIndicator();
                break;
            case nameof(MainViewModel.ReadingRate):
                SyncSpeedPicker();
                break;
            case nameof(MainViewModel.DocumentHeaderTitle):
                UpdateWindowTitle();
                break;
        }
    }

    // ---------- Barra lateral ----------

    private async void OnBackTapped(object? sender, TappedEventArgs e)
    {
        if (AppearancePanel.IsVisible)
        {
            HideAppearance();
            return;
        }
        if (_editing)
        {
            FinishEditing();
            return;
        }

        try
        {
            if ((Shell.Current?.Navigation.NavigationStack.Count ?? 0) > 1)
                await Shell.Current!.GoToAsync("..");
        }
        catch (Exception ex)
        {
            _viewModel.Status = $"No se pudo volver: {UserFacingErrors.Describe(ex)}";
        }
    }

    private void OnImportTapped(object? sender, TappedEventArgs e)
    {
        HideAppearance();
        if (_viewModel.ImportCommand.CanExecute(null))
            _viewModel.ImportCommand.Execute(null);
    }

    private void OnHistoryTapped(object? sender, TappedEventArgs e) =>
        _ = NavigateAsync("//historial", "el historial");

    private void OnModesTapped(object? sender, TappedEventArgs e) =>
        _ = NavigateAsync("//codigo", "los modos de lectura");

    private void OnVoicesTapped(object? sender, TappedEventArgs e) =>
        _ = NavigateAsync("//voces", "las voces");

    private void OnSettingsTapped(object? sender, TappedEventArgs e) =>
        _ = NavigateAsync("//configuracion", "los ajustes");

    private async void OnAboutTapped(object? sender, TappedEventArgs e)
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

    private void OnSymbolsTapped(object? sender, TappedEventArgs e)
    {
        _viewModel.SymbolsEnabled = !_viewModel.SymbolsEnabled;
        UpdateSymbolsIndicator();
    }

    private async Task NavigateAsync(string route, string actionName)
    {
        HideAppearance();
        if (_editing)
            FinishEditing();
        try
        {
            await Shell.Current.GoToAsync(route);
        }
        catch (Exception ex)
        {
            _viewModel.Status = $"Error al abrir {actionName}: {UserFacingErrors.Describe(ex)}";
        }
    }

    private void UpdateSymbolsIndicator()
    {
        if (SymbolsIndicator is not null)
            SymbolsIndicator.Opacity = _viewModel.SymbolsEnabled ? 1 : 0;
    }

    private void UpdateBackState()
    {
        if (BackNav is null)
            return;
        var navCount = Shell.Current?.Navigation?.NavigationStack?.Count ?? 0;
        var canGoBack = AppearancePanel.IsVisible || _editing || navCount > 1;
        BackNav.Opacity = canGoBack ? 1 : 0.45;
    }

    private void UpdateWindowTitle()
    {
        if (Window is null)
            return;
        var hasText = !string.IsNullOrWhiteSpace(_viewModel.Text);
        Window.Title = hasText ? _viewModel.DocumentHeaderTitle : "Lector Inteligente";
    }

    // ---------- Superficie de lectura ----------

    private void UpdateNowPlaying()
    {
        if (NowPlayingLabel is null)
            return;
        NowPlayingLabel.Text = string.IsNullOrWhiteSpace(_viewModel.CurrentText)
            ? _viewModel.Status
            : _viewModel.CurrentText;
    }

    private void OnEditClicked(object? sender, EventArgs e)
    {
        _editing = true;
        UpdateReaderView();
        UpdateBackState();
        ReaderEditor.Focus();
    }

    private void OnDoneClicked(object? sender, EventArgs e) => FinishEditing();

    private void OnEditorFocused(object? sender, FocusEventArgs e)
    {
        if (_editing)
            return;
        _editing = true;
        UpdateReaderView();
        UpdateBackState();
    }

    private void FinishEditing()
    {
        _editing = false;
        ReaderEditor.Unfocus();
        UpdateReaderView();
        UpdateBackState();
    }

    private void UpdateReaderView()
    {
        var text = _viewModel.Text ?? string.Empty;
        var hasText = !string.IsNullOrWhiteSpace(text);
        var readingMode = hasText && !_editing;

        ReadingView.IsVisible = readingMode;
        EditingView.IsVisible = !readingMode;
        EditButton.IsVisible = readingMode;
        DoneButton.IsVisible = _editing && hasText;
        WelcomeHint.IsVisible = !hasText;

        if (!readingMode)
        {
            ReaderBeforeLabel.IsVisible = false;
            HighlightCard.IsVisible = false;
            ReaderAfterLabel.IsVisible = false;
            return;
        }

        var current = _viewModel.CurrentText;
        var index = string.IsNullOrWhiteSpace(current) ? -1 : text.IndexOf(current, StringComparison.Ordinal);
        if (index < 0 && !string.IsNullOrWhiteSpace(current))
        {
            var trimmed = current.Trim();
            if (trimmed.Length > 0)
            {
                index = text.IndexOf(trimmed, StringComparison.Ordinal);
                current = trimmed;
            }
        }

        if (index < 0)
        {
            ReaderBeforeLabel.Text = text;
            ReaderBeforeLabel.IsVisible = true;
            ReaderHighlightLabel.Text = string.Empty;
            HighlightCard.IsVisible = false;
            ReaderAfterLabel.Text = string.Empty;
            ReaderAfterLabel.IsVisible = false;
            return;
        }

        var before = text[..index];
        var after = text[(index + current.Length)..];

        ReaderBeforeLabel.Text = before;
        ReaderBeforeLabel.IsVisible = before.Length > 0;
        ReaderHighlightLabel.Text = current;
        HighlightCard.IsVisible = true;
        ReaderAfterLabel.Text = after;
        ReaderAfterLabel.IsVisible = after.Length > 0;
    }

    // ---------- Panel Aa: tema, OLED, tamaño y fuente ----------

    private void OnAppearanceTapped(object? sender, TappedEventArgs e)
    {
        var show = !AppearancePanel.IsVisible;
        AppearancePanel.IsVisible = show;
        AppearanceOverlay.IsVisible = show;
        UpdateBackState();
    }

    private void OnOverlayTapped(object? sender, TappedEventArgs e) => HideAppearance();

    private void HideAppearance()
    {
        if (AppearancePanel is null || AppearanceOverlay is null)
            return;
        AppearancePanel.IsVisible = false;
        AppearanceOverlay.IsVisible = false;
        UpdateBackState();
    }

    private void ApplyReaderAppearance()
    {
        var app = Application.Current;
        if (app is not null)
            ReaderAppearance.Apply(app, _preset, _oled);
        SyncAppearanceControls();
    }

    private void SyncPresetFromEffectiveTheme()
    {
        var app = Application.Current;
        if (app is null)
            return;

        var dark = AppThemeHelper.EffectiveTheme(app) == AppTheme.Dark;
        if (dark && _preset != ReaderThemePreset.Noche)
        {
            _preset = ReaderThemePreset.Noche;
            ApplyReaderAppearance();
        }
        else if (!dark && _preset == ReaderThemePreset.Noche)
        {
            _preset = ReaderThemePreset.Papel;
            _oled = false;
            ApplyReaderAppearance();
        }
    }

    private void SyncAppearanceControls()
    {
        _syncingAppearance = true;
        try
        {
            FontPicker.SelectedItem = _readerFont;
            OledSwitch.IsToggled = _oled;
            var palette = ReaderAppearance.Current;
            UpdateThemeDot(ThemePaperDot, _preset == ReaderThemePreset.Papel && !_oled, palette);
            UpdateThemeDot(ThemeSepiaDot, _preset == ReaderThemePreset.Sepia && !_oled, palette);
            UpdateThemeDot(ThemeGrayDot, _preset == ReaderThemePreset.Gris && !_oled, palette);
            UpdateThemeDot(ThemeNightDot, _preset == ReaderThemePreset.Noche, palette);
        }
        finally
        {
            _syncingAppearance = false;
        }

        ApplyReaderTypography();
        UpdateSizeTiles();
    }

    private static void UpdateThemeDot(Border dot, bool selected, ReaderPalette palette)
    {
        dot.Stroke = new SolidColorBrush(selected ? palette.Accent : palette.PopupBorder);
        dot.StrokeThickness = selected ? 2 : 1;
    }

    private void SelectPreset(ReaderThemePreset preset)
    {
        _preset = preset;
        _oled = false;
        ApplyReaderAppearance();
    }

    private void OnThemePaperTapped(object? sender, TappedEventArgs e) => SelectPreset(ReaderThemePreset.Papel);

    private void OnThemeSepiaTapped(object? sender, TappedEventArgs e) => SelectPreset(ReaderThemePreset.Sepia);

    private void OnThemeGrayTapped(object? sender, TappedEventArgs e) => SelectPreset(ReaderThemePreset.Gris);

    private void OnThemeNightTapped(object? sender, TappedEventArgs e) => SelectPreset(ReaderThemePreset.Noche);

    private void OnOledToggled(object? sender, ToggledEventArgs e)
    {
        if (_syncingAppearance)
            return;
        _oled = e.Value;
        if (_oled)
            _preset = ReaderThemePreset.Noche;
        ApplyReaderAppearance();
    }

    private void OnSizeSmallClicked(object? sender, EventArgs e) => _viewModel.ReaderZoom = SizePresets[0];

    private void OnSizeMediumClicked(object? sender, EventArgs e) => _viewModel.ReaderZoom = SizePresets[1];

    private void OnSizeLargeClicked(object? sender, EventArgs e) => _viewModel.ReaderZoom = SizePresets[2];

    private void UpdateSizeTiles()
    {
        if (SizeSmallButton is null)
            return;
        var zoom = _viewModel.ReaderZoom;
        var index = zoom <= 0.95 ? 0 : zoom <= 1.2 ? 1 : 2;
        var palette = ReaderAppearance.Current;
        StyleSizeTile(SizeSmallButton, index == 0, palette);
        StyleSizeTile(SizeMediumButton, index == 1, palette);
        StyleSizeTile(SizeLargeButton, index == 2, palette);
    }

    private static void StyleSizeTile(Button button, bool selected, ReaderPalette palette)
    {
        button.BackgroundColor = selected ? palette.SelectedBackground : palette.AccentSoft;
        button.TextColor = selected ? palette.SelectedText : palette.Text;
    }

    private void OnFontChanged(object? sender, EventArgs e)
    {
        if (_syncingAppearance)
            return;
        if (FontPicker.SelectedItem is not string choice)
            return;
        _readerFont = choice == ReaderAppearance.FontSystem ? ReaderAppearance.FontSystem : ReaderAppearance.FontSerif;
        ReaderAppearance.SaveFont(_readerFont);
        ApplyReaderTypography();
    }

    private void ApplyReaderTypography()
    {
        if (ReaderBeforeLabel is null)
            return;
        var family = ReaderAppearance.FontFamilyOf(_readerFont)!;
        var size = _viewModel.ReaderFontSize;
        var readerSize = Math.Round(size * 1.75, 1);
        foreach (var label in new[] { ReaderBeforeLabel, ReaderHighlightLabel, ReaderAfterLabel })
        {
            label.FontFamily = family;
            label.FontSize = readerSize;
        }
        ReaderEditor.FontFamily = family;
        ReaderEditor.FontSize = Math.Round(size * 1.25, 1);
    }

    // ---------- Reproductor: velocidad ----------

    private static string FormatSpeed(double value) =>
        value.ToString("0.##", CultureInfo.InvariantCulture) + "×";

    private static List<(double Value, string Label)> BuildSpeedChoices(double current)
    {
        var choices = BaseSpeedValues.Select(v => (Value: v, Label: FormatSpeed(v))).ToList();
        if (!choices.Any(c => Math.Abs(c.Value - current) < 0.005))
        {
            var clamped = Math.Clamp(current, 0.1, 5.0);
            choices.Add((clamped, FormatSpeed(clamped)));
            choices.Sort((a, b) => a.Value.CompareTo(b.Value));
        }
        return choices;
    }

    private void SyncSpeedPicker()
    {
        _syncingPlayer = true;
        try
        {
            var rate = _viewModel.ReadingRate;
            _speedChoices = BuildSpeedChoices(rate);
            SpeedPicker.ItemsSource = _speedChoices.Select(c => c.Label).ToList();
            var index = _speedChoices.FindIndex(c => Math.Abs(c.Value - rate) < 0.005);
            SpeedPicker.SelectedIndex = index >= 0 ? index : 0;
        }
        finally
        {
            _syncingPlayer = false;
        }
    }

    private void OnSpeedChanged(object? sender, EventArgs e)
    {
        if (_syncingPlayer)
            return;
        var index = SpeedPicker.SelectedIndex;
        if (index < 0 || index >= _speedChoices.Count)
            return;
        _viewModel.ReadingRate = _speedChoices[index].Value;
    }
}
