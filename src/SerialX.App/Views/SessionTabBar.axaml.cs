using Avalonia.Controls;
using Avalonia.Input;
using SerialX.App.ViewModels;

namespace SerialX.App.Views;

public partial class SessionTabBar : UserControl
{
    public SessionTabBar() => InitializeComponent();

    private void OnTabPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control control &&
            control.DataContext is SessionTabViewModel tab &&
            DataContext is SessionTabBarViewModel vm)
        {
            vm.SelectCommand.Execute(tab);
        }
    }
}
