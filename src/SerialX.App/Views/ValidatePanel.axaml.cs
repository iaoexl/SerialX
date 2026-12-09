using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SerialX.App.ViewModels;

namespace SerialX.App.Views;

public partial class ValidatePanel : UserControl
{
    public ValidatePanel() => InitializeComponent();

    private async void Browse_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ValidateViewModel vm)
            return;

        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
            return;

        IReadOnlyList<IStorageFile> files = await topLevel.StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions
            {
                Title = "选择 YAML 用例",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("YAML 用例") { Patterns = ["*.yaml", "*.yml"] },
                ],
            });
        if (files.Count > 0)
            vm.CasePath = files[0].TryGetLocalPath() ?? string.Empty;
    }
}
