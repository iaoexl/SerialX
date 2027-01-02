using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SerialX.App.ViewModels;

namespace SerialX.App.Views;

public partial class SessionTabBar : UserControl
{
    private const double ScrollStep = 220;

    public SessionTabBar()
    {
        InitializeComponent();
        UpdateScrollButtons();
    }

    private void OnTabPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control control &&
            control.DataContext is SessionTabViewModel tab &&
            DataContext is SessionTabBarViewModel vm)
        {
            vm.SelectCommand.Execute(tab);
        }
    }

    private void OnTabsScrollChanged(object? sender, ScrollChangedEventArgs e) => UpdateScrollButtons();

    private void UpdateScrollButtons()
    {
        double max = Math.Max(0, TabsScrollViewer.Extent.Width - TabsScrollViewer.Viewport.Width);
        double offset = TabsScrollViewer.Offset.X;
        ScrollLeftButton.IsEnabled = offset > 1;
        ScrollRightButton.IsEnabled = max - offset > 1;
    }

    private void OnScrollLeftClick(object? sender, RoutedEventArgs e) =>
        TabsScrollViewer.Offset = new Vector(Math.Max(0, TabsScrollViewer.Offset.X - ScrollStep), TabsScrollViewer.Offset.Y);

    private void OnScrollRightClick(object? sender, RoutedEventArgs e) =>
        TabsScrollViewer.Offset = new Vector(TabsScrollViewer.Offset.X + ScrollStep, TabsScrollViewer.Offset.Y);
}
