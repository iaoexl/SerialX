using Avalonia.Controls;
using Avalonia.Interactivity;
using SerialX.App.ViewModels;

namespace SerialX.App.Views;

public partial class SendHistoryPanel : UserControl
{
    public SendHistoryPanel() => InitializeComponent();

    private async void OnResend(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: SendHistoryEntryViewModel entry })
            return;
        if (DataContext is SendHistoryViewModel vm)
            await vm.ResendCommand.ExecuteAsync(entry);
    }
}
