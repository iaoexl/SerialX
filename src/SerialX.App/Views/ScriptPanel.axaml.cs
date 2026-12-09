using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using SerialX.App.ViewModels;

namespace SerialX.App.Views;

public partial class ScriptPanel : UserControl
{
    public ScriptPanel() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is not ScriptViewModel vm)
            return;

        var window = this.FindAncestorOfType<Window>();
        if (window?.DataContext is MainWindowViewModel main)
            vm.AttachTimeline(main.Timeline);
    }

    private async void Browse_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ScriptViewModel vm)
            return;

        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
            return;

        IReadOnlyList<IStorageFile> files = await topLevel.StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions
            {
                Title = "选择 Python 脚本",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Python 脚本") { Patterns = ["*.py"] }],
            });
        if (files.Count > 0)
            vm.ScriptPath = files[0].TryGetLocalPath() ?? string.Empty;
    }
}
