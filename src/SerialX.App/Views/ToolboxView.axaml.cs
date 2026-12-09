using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using SerialX.App.ViewModels;

namespace SerialX.App.Views;

public partial class ToolboxView : UserControl
{
    public ToolboxView() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is not ToolboxViewModel vm)
            return;

        var window = this.FindAncestorOfType<Window>();
        if (window?.DataContext is MainWindowViewModel main)
        {
            vm.AttachSessionManager(main.SessionManager);
            vm.AttachTimeline(main.SessionManager, main.Timeline);
            vm.Gps.AttachTimeline(main.Timeline);
        }
    }
}
