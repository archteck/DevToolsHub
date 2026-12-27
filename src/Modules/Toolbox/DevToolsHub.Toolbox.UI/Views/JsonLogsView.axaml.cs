using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using DevToolsHub.Toolbox.Core;
using DevToolsHub.Toolbox.UI.ViewModels;

namespace DevToolsHub.Toolbox.UI.Views;

public partial class JsonLogsView : UserControl
{
    /// <summary>The saved filter in use stands out.</summary>
    public static readonly IValueConverter ActiveWeight = new FuncValueConverter<bool, FontWeight>(active => active ? FontWeight.SemiBold : FontWeight.Normal);

    /// <summary>Is the event one of the marked ones?</summary>
    public static readonly IMultiValueConverter IsMarked = new FuncMultiValueConverter<object?, bool>(
        values => values.ToList() is [LogEntry entry, IReadOnlySet<LogEntry> marked] && marked.Contains(entry));

    private const int RowsAfter = 5;

    private JsonLogsViewModel? _vm;

    public JsonLogsView()
    {
        InitializeComponent();
        Chart.Picked += (_, range) => _vm?.ShowBetween(range.Start, range.End);
        SilenceChart.Picked += (_, range) =>
        {
            if (_vm is not null)
            {
                _vm.View = LogView.Events;
                _vm.ShowBetween(range.Start, range.End);
            }
        };
        DeployChart.Picked += (_, range) => _vm?.DeployWasAt(range.Start);
    }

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
            _vm.ShowPicked -= OnShowPicked;
        }

        _vm = vm;
        if (_vm is not null)
        {
            _vm.EntriesAppended += OnEntriesAppended;
            _vm.ShowPicked += OnShowPicked;
        }
    }

    private void OnEntriesAppended(object? sender, EventArgs e)
    {
        if (_vm is not { Follow: true, IsResults: true, SortBy: LogSort.Time, Entries.Count: > 0 } vm)
        {
            return;
        }

        // After the list has its new items: show the newest event.
        Dispatcher.UIThread.Post(() => EntryList.ScrollIntoView(vm.IsDescending ? 0 : vm.Entries.Count - 1), DispatcherPriority.Background);
    }

    private void OnUseFilter(object? sender, RoutedEventArgs e) =>
        Dispatcher.UIThread.Post(() => SavedFiltersButton.Flyout?.Hide()); // After the button did its work.

    private void OnShowPicked(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (_vm is { IsRequest: true, SelectedStep: { } step })
        {
            StepList.ScrollIntoView(step);
        }
        else if (_vm?.Selected is { } picked)
        {
            if (_vm.IsAround)
            {
                // What came next has to be seen too: after a silence, it is all there is to see.
                var at = 0;
                while (at < _vm.Entries.Count && !ReferenceEquals(_vm.Entries[at], picked))
                {
                    at++;
                }

                EntryList.ScrollIntoView(Math.Min(at + RowsAfter, _vm.Entries.Count - 1));
            }

            EntryList.ScrollIntoView(picked);
        }
        else if (_vm is { Entries.Count: > 0 })
        {
            EntryList.ScrollIntoView(0);
        }
    }, DispatcherPriority.Background);
}
