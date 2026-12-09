using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SerialX.App.ViewModels;

namespace SerialX.App.Views;

public partial class HexBinPanel : UserControl
{
    public HexBinPanel() => InitializeComponent();

    private async void OnPickInput(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not HexBinViewModel vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return;

        IReadOnlyList<IStorageFile> files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = false });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { Length: > 0 } path)
            vm.InputPath = path;
    }

    private async void OnPickOutput(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not HexBinViewModel vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return;

        IStorageFile? file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "选择输出文件",
            SuggestedFileName = vm.Direction == "HEX→BIN" ? "output.bin" : "output.hex",
        });
        if (file?.TryGetLocalPath() is { Length: > 0 } path)
            vm.OutputPath = path;
    }

    private async void OnConvert(object? sender, RoutedEventArgs e)
    {
        if (DataContext is HexBinViewModel vm)
            await vm.ConvertAsync();
    }
}
