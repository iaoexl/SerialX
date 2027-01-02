using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using SerialX.App.Services;

namespace SerialX.App.Views;

/// <summary>设置窗口：左侧「常规 / 关于」，右侧为对应内容（参照 pingviewer 设置样式）。</summary>
public partial class SettingsWindow : Window
{
    private AppSettings _settings;

    public SettingsWindow()
    {
        InitializeComponent();
        App.ThemeChanged += UpdateThemeSelection;
        AboutVersion.Text = $"版本 {BuildStamp.Version}";
        AboutBuild.Text = $"构建 {BuildStamp.Commit} · {BuildStamp.Date}";
        UpdateHint.Text = $"当前版本 {BuildStamp.Version}　点击「检查更新」获取远端版本";
        _settings = AppSettings.Load();
        AutoCheckUpdateOption.IsChecked = _settings.AutoCheckUpdate;
        UpdateSource.SelectedIndex = _settings.UpdateFeed == UpdateFeed.Cnb ? 1 : 0;
        UpdateThemeSelection();
        ShowGeneral();
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    private void OnTitleBarDoubleTapped(object? sender, TappedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void ShowGeneral()
    {
        SectionTitle.Text = "常规";
        GeneralSection.IsVisible = true;
        AboutSection.IsVisible = false;
        Highlight(GeneralNav);
    }

    private void ShowAbout()
    {
        SectionTitle.Text = "关于";
        GeneralSection.IsVisible = false;
        AboutSection.IsVisible = true;
        Highlight(AboutNav);
    }

    private void Highlight(Button active)
    {
        GeneralNav.Classes.Set("active", active == GeneralNav);
        AboutNav.Classes.Set("active", active == AboutNav);
    }

    private void OnGeneralClick(object? sender, RoutedEventArgs e) => ShowGeneral();

    private void OnAboutClick(object? sender, RoutedEventArgs e) => ShowAbout();

    private void OnDarkThemeClick(object? sender, RoutedEventArgs e) => App.SetTheme(ThemeVariant.Dark);

    private void OnSystemThemeClick(object? sender, RoutedEventArgs e) => App.SetTheme(ThemeVariant.Default);

    private void OnLightThemeClick(object? sender, RoutedEventArgs e) => App.SetTheme(ThemeVariant.Light);

    private void UpdateThemeSelection()
    {
        var theme = App.CurrentTheme;
        DarkThemeOption.IsChecked = theme == ThemeVariant.Dark;
        SystemThemeOption.IsChecked = theme == ThemeVariant.Default;
        LightThemeOption.IsChecked = theme == ThemeVariant.Light;
        CurrentThemeText.Text = theme == ThemeVariant.Dark
            ? "当前：暗黑模式"
            : theme == ThemeVariant.Light
                ? "当前：亮色模式"
                : "当前：跟随系统";
    }

    private void OnRestoreDefaultsClick(object? sender, RoutedEventArgs e)
    {
        if (GeneralSection.IsVisible)
            App.SetTheme(ThemeVariant.Default);
    }

    private void OnRepoClick(object? sender, RoutedEventArgs e) => OpenUrl("https://github.com/iaoexl/SerialX");

    private UpdateFeed SelectedFeed => UpdateSource.SelectedIndex == 1 ? UpdateFeed.Cnb : UpdateFeed.GitHub;

    private void PersistUpdateSettings() =>
        _settings = _settings.WithAutoCheck(AutoCheckUpdateOption.IsChecked == true, SelectedFeed).SaveAndReturn();

    private void OnAutoCheckUpdateClick(object? sender, RoutedEventArgs e) => PersistUpdateSettings();

    private void OnUpdateSourceChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
            PersistUpdateSettings();
    }

    private async void OnCheckUpdateClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button)
            button.IsEnabled = false;
        UpdateHint.Text = "正在检查远端版本…";

        var source = SelectedFeed;
        var result = await UpdateService.CheckAsync(source);
        _settings = _settings.MarkChecked(DateTime.UtcNow).SaveAndReturn();

        if (result.Error is not null)
        {
            UpdateHint.Text = $"{result.Error}，可手动打开发布页核对";
        }
        else if (result.IsNewerThan(BuildStamp.Version))
        {
            UpdateHint.Text = $"发现新版本 {result.Version}，已打开发布页";
            OpenUrl(UpdateService.ReleaseUrl(source));
        }
        else
        {
            UpdateHint.Text = $"当前已是最新版本 {BuildStamp.Version}";
        }

        if (sender is Button b)
            b.IsEnabled = true;
    }

    private static void OpenUrl(string url) =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    protected override void OnClosed(EventArgs e)
    {
        App.ThemeChanged -= UpdateThemeSelection;
        base.OnClosed(e);
    }
}
