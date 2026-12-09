using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using SerialX.App.ViewModels;

namespace SerialX.App.Views;

public partial class ReplayPanel : UserControl
{
    public ReplayPanel() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is not ReplayViewModel vm)
            return;

        var window = this.FindAncestorOfType<Window>();
        if (window?.DataContext is MainWindowViewModel main)
            vm.AttachTimeline(main.Timeline);
    }

    private async void Browse_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ReplayViewModel vm)
            return;

        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
            return;

        IReadOnlyList<IStorageFile> files = await topLevel.StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions
            {
                Title = "选择抓包文件",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("SerialX 抓包") { Patterns = ["*.sxcap"] }],
            });
        if (files.Count > 0)
            vm.FilePath = files[0].TryGetLocalPath() ?? string.Empty;
    }

    private async void Export_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || DataContext is not ReplayViewModel vm)
            return;

        string format = button.Tag as string ?? "csv";
        (string title, string fileName, string pattern) = format switch
        {
            "pcapng" => ("导出 PCAPNG", "capture.pcapng", "*.pcapng"),
            "hex" => ("导出 HEX", "capture.txt", "*.txt"),
            _ => ("导出 CSV", "capture.csv", "*.csv"),
        };

        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is not { } storage)
            return;

        IStorageFile? file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = fileName,
            FileTypeChoices = [new FilePickerFileType(title) { Patterns = [pattern] }],
        });
        if (file?.TryGetLocalPath() is { Length: > 0 } path)
            vm.Export(path, format);
    }
}
