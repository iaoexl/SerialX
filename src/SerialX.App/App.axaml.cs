using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using SerialX.App.ViewModels;

namespace SerialX.App;

/// <summary>应用入口。</summary>
public partial class App : Application
{
    /// <summary>主题模式变更事件，供标题栏与设置窗口同步图标/选中态。</summary>
    public static event Action? ThemeChanged;

    /// <summary>当前主题模式（Dark / Default 跟随系统 / Light）。</summary>
    public static ThemeVariant CurrentTheme =>
        Current?.RequestedThemeVariant ?? ThemeVariant.Default;

    /// <inheritdoc />
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    /// <inheritdoc />
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow
            {
                DataContext = new MainWindowViewModel(),
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>设置主题并通知各窗口刷新。</summary>
    public static void SetTheme(ThemeVariant variant)
    {
        if (Current is { } app)
            app.RequestedThemeVariant = variant;
        ThemeChanged?.Invoke();
    }

    /// <summary>按 深色 → 跟随系统 → 浅色 循环切换。</summary>
    public static void CycleTheme()
    {
        var next = CurrentTheme == ThemeVariant.Dark
            ? ThemeVariant.Default
            : CurrentTheme == ThemeVariant.Default
                ? ThemeVariant.Light
                : ThemeVariant.Dark;
        SetTheme(next);
    }
}
