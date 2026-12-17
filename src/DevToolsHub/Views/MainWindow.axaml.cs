using Avalonia.Controls;
using Avalonia.Input;
using DevToolsHub.ViewModels;

namespace DevToolsHub.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        SearchBox.KeyDown += SearchBox_OnKeyDown;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Key == Key.K && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    private void SearchBox_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            vm.OpenFirstResult();
            e.Handled = true;
        }
        else if (e.Key == Key.Down && ToolList.ItemCount > 0)
        {
            ToolList.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.SearchText = string.Empty;
            e.Handled = true;
        }
    }
}
