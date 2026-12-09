using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using SerialX.App.ViewModels;

namespace SerialX.App.Views;

public partial class ChecksumPanel : UserControl
{
    public ChecksumPanel() => InitializeComponent();

    private async void OnCopyResult(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || DataContext is not ChecksumViewModel vm)
            return;

        string text = vm.BuildClipboardText(button.Tag as string ?? "all");
        if (string.IsNullOrEmpty(text))
            return;

        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(text).ConfigureAwait(true);
    }
}
