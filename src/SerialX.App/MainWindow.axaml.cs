using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SerialX.App.ViewModels;
using SerialX.App.Views;

namespace SerialX.App;

/// <summary>主窗口。自定义标题栏（皮肤/设置/最小化/最大化/关闭），业务逻辑在 ViewModel 内。</summary>
public partial class MainWindow : Window
{
    private SettingsWindow? _settingsWindow;

    /// <summary>初始化窗口与 XAML 组件。</summary>
    public MainWindow()
    {
        InitializeComponent();
        App.ThemeChanged += UpdateThemeGlyph;
        UpdateThemeGlyph();
        UpdateMaximizeGlyph();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty)
            UpdateMaximizeGlyph();
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    private void OnTitleBarDoubleTapped(object? sender, TappedEventArgs e) => ToggleMaximize();

    private void OnMinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object? sender, RoutedEventArgs e) => ToggleMaximize();

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void UpdateMaximizeGlyph()
    {
        var maximized = WindowState == WindowState.Maximized;
        MaximizeGlyph.IsVisible = !maximized;
        RestoreGlyph.IsVisible = maximized;
    }

    private void OnThemeModeClick(object? sender, RoutedEventArgs e) => App.CycleTheme();

    private void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow();
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show(this);
        }
        else
        {
            _settingsWindow.Activate();
        }
    }

    private void UpdateThemeGlyph()
    {
        var theme = App.CurrentTheme;
        DarkGlyph.IsVisible = theme == Avalonia.Styling.ThemeVariant.Dark;
        SystemGlyph.IsVisible = theme == Avalonia.Styling.ThemeVariant.Default;
        LightGlyph.IsVisible = theme == Avalonia.Styling.ThemeVariant.Light;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (DataContext is MainWindowViewModel vm)
        {
            vm.EnsureDefaultSession();
            _ = vm.AutoCheckForUpdatesAsync();
        }
    }

    protected override async void OnClosed(EventArgs e)
    {
        App.ThemeChanged -= UpdateThemeGlyph;
        if (DataContext is IAsyncDisposable disposable)
        {
            await disposable.DisposeAsync();
        }

        base.OnClosed(e);
    }
}
