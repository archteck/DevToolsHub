using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using DevToolsHub.DotnetEnv.UI.ViewModels;

namespace DevToolsHub.DotnetEnv.UI.Views;

public partial class DotnetUpdatesView : UserControl
{
    private DotnetUpdatesViewModel? _subscribed;

    public DotnetUpdatesView()
    {
        InitializeComponent();
    }

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is not DotnetUpdatesViewModel vm)
        {
            return;
        }

        _subscribed = vm;
        vm.Output.CollectionChanged += OnOutputChanged;
        await vm.InitializeAsync();
    }

    // The view model outlives this view: don't let it hold on to it.
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_subscribed is { } vm)
        {
            vm.Output.CollectionChanged -= OnOutputChanged;
            _subscribed = null;
        }
    }

    private void OnOutputChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        Dispatcher.UIThread.Post(OutputScroller.ScrollToEnd, DispatcherPriority.Background);
}
