using Avalonia.Controls;
using Avalonia.Interactivity;

namespace DevToolsHub.Toolbox.UI.Views;

public partial class TextToolsView : UserControl
{
    public TextToolsView() => InitializeComponent();

    /// <summary>Back to the text: the button may have just been disabled, and the keys would go nowhere.</summary>
    private void OnHistoryClick(object? sender, RoutedEventArgs e) => Input.Focus();
}
