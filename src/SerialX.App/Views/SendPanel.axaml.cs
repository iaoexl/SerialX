using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SerialX.App.ViewModels;

namespace SerialX.App.Views;

public partial class SendPanel : UserControl
{
    public SendPanel() => InitializeComponent();

    private SendPanelViewModel? ViewModel => DataContext as SendPanelViewModel;

    private async void OnLoadFile(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return;

        IReadOnlyList<IStorageFile> files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "载入发送文件",
            AllowMultiple = false,
        }).ConfigureAwait(true);
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { Length: > 0 } path)
            return;

        await vm.LoadFileAsync(path).ConfigureAwait(true);
    }

    private async void OnSendFile(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
            await vm.SendFileAsync().ConfigureAwait(true);
    }
}
