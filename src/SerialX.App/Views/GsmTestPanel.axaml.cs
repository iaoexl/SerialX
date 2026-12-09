using Avalonia.Controls;
using Avalonia.Input;
using SerialX.App.Models;
using SerialX.App.ViewModels;

namespace SerialX.App.Views;

public partial class GsmTestPanel : UserControl
{
    public GsmTestPanel() => InitializeComponent();

    private void OnCommandPointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is Button { DataContext: AtCommandTemplate command } &&
            DataContext is GsmTestViewModel vm)
        {
            vm.HelpText = $"{command.Name}\r\n命令：{command.Command.Trim()}\r\n说明：{command.Help}";
        }
    }

    private void OnCommandPointerExited(object? sender, PointerEventArgs e)
    {
        if (DataContext is GsmTestViewModel vm)
            vm.HelpText = "鼠标悬浮到指令上可查看命令与说明。";
    }
}
