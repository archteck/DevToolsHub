using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using DevToolsHub.Toolbox.UI.ViewModels;

namespace DevToolsHub.Toolbox.UI.Views;

public partial class JsonLogsView : UserControl
{
    private JsonLogsViewModel? _vm;

    public JsonLogsView() => InitializeComponent();

    // The view model lives as long as the app and the view is made again at each visit: subscribe only while shown.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Attach(DataContext as JsonLogsViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Attach(null);
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (VisualRoot is not null)
        {
            Attach(DataContext as JsonLogsViewModel);
        }
    }

    private void Attach(JsonLogsViewModel? vm)
    {
        if (_vm is not null)
        {
            _vm.EntriesAppended -= OnEntriesAppended;
        }

        _vm = vm;
        if (_vm is not null)
        {
            _vm.EntriesAppended += OnEntriesAppended;
        }
    }

    private void OnEntriesAppended(object? sender, EventArgs e)
    {
        if (_vm is not { Follow: true, Entries.Count: > 0 } vm)
        {
            return;
        }

        // After the list has its new items: show the newest event.
        Dispatcher.UIThread.Post(() => EntryList.ScrollIntoView(vm.Entries.Count - 1), DispatcherPriority.Background);
    }
}
