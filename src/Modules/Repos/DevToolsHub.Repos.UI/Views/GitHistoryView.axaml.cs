using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace DevToolsHub.Repos.UI.Views;

public partial class GitHistoryView : UserControl
{
    public GitHistoryView() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // The button that opened the history is hidden now: without a new focus, Esc and F5 would go nowhere.
        Dispatcher.UIThread.Post(() => CommitList.Focus(), DispatcherPriority.Loaded);
    }
}
