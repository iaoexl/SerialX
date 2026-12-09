using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using SerialX.App.Models;
using SerialX.App.ViewModels;

namespace SerialX.App.Views;

public partial class AsciiTablePanel : UserControl
{
    public AsciiTablePanel() => InitializeComponent();

    private void OnApplyFilter(object? sender, RoutedEventArgs e)
    {
        (DataContext as AsciiTableViewModel)?.ApplyFilter();
    }

    private async void OnCopy(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AsciiEntryModel entry })
            return;

        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            return;

        await clipboard.SetTextAsync(AsciiTableViewModel.BuildClipboardText(entry));
        if (DataContext is AsciiTableViewModel vm)
            vm.StatusMessage = $"已复制 {entry.Hex}";
    }
}
