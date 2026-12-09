using Avalonia.Controls;

namespace SerialX.App;

/// <summary>主窗口。承载统一时间轴视图，业务逻辑在 ViewModel 内。</summary>
public partial class MainWindow : Window
{
    /// <summary>初始化窗口与 XAML 组件。</summary>
    public MainWindow() => InitializeComponent();

    protected override async void OnClosed(EventArgs e)
    {
        if (DataContext is IAsyncDisposable disposable)
        {
            await disposable.DisposeAsync();
        }

        base.OnClosed(e);
    }
}
