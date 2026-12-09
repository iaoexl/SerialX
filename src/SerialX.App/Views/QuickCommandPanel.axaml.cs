using Avalonia.Controls;
using Avalonia.Interactivity;
using SerialX.App.Models;
using SerialX.App.ViewModels;

namespace SerialX.App.Views;

public partial class QuickCommandPanel : UserControl
{
    public QuickCommandPanel()
    {
        InitializeComponent();
        CommandList.SelectionChanged += (_, _) =>
            (DataContext as QuickCommandViewModel)?.LoadSelected(CommandList.SelectedItem as QuickCommandModel);
    }
}
