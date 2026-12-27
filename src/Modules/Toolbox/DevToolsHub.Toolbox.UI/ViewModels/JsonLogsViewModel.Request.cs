using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

// One request from start to end, whatever the filter.
public sealed partial class JsonLogsViewModel
{
    private const int MostSameIds = 10;

    private Func<LogRequest?> _readRequest = () => null;
    private LogView _requestFrom;

    /// <summary>The request that takes the place of the list of events; null when none does.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRequest), nameof(IsEventList), nameof(IsDetour), nameof(IsResults), nameof(IsFilterShown), nameof(CanShowRequest), nameof(IsNothingShown))]
    private LogRequest? _request;

    /// <summary>The step of the picked event.</summary>
    [ObservableProperty]
    private LogStep? _selectedStep;

    public bool IsRequest => Request is not null;

    /// <summary>The list with the events as they are filtered, or all of them around one.</summary>
    public bool IsEventList => IsEvents && !IsRequest;

    /// <summary>What is shown isn't what the filters ask for, and there is a way back.</summary>
    public bool IsDetour => IsAround || IsRequest;

    public bool IsResults => !IsDetour;

    /// <summary>Also for an event of a log without any id, to say what is missing.</summary>
    public bool CanShowRequest => !IsRequest && Selected is { } picked && !_isPickedElsewhere && (!HasSameIds || LogRequests.HasId(picked));

    /// <summary>What else the picked event can be followed by: the JobId of a service, the OrderId of an order.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSameIds), nameof(CanShowRequest))]
    private IReadOnlyList<LogChoice> _sameIds = [];

    public bool HasSameIds => SameIds.Count > 0;

    private IReadOnlyList<LogChoice> SameIdsOf(LogEntry entry) => [.. LogRequests.OtherIdsOf(entry).Take(MostSameIds)
        .Select(p => new LogChoice($"{p.Key} = {(p.Value.Length > 50 ? p.Value[..50] + "…" : p.Value)}", () => ShowSame(() => LogRequest.Of(_all, p.Key, p.Value))))];

    partial void OnSelectedStepChanged(LogStep? value)
    {
        if (value is not null)
        {
            Selected = value.Entry;
        }
    }

    /// <summary>All the events of the request that the picked one is of, in every file that is open.</summary>
    [RelayCommand]
    private void ShowRequest()
    {
        if (Selected is not { } picked)
        {
            return;
        }

        var ids = LogRequests.IdsOf(picked);
        if (ids.Count == 0)
        {
            Host.Notifier.ShowInfo(_all.Exists(LogRequests.HasId)
                ? "This event isn't of a request: it has no RequestId, TraceId or CorrelationId."
                : "This log doesn't say which request each event is of. In a text log of Serilog, add {TraceId} (Serilog 3.1 or later) or {RequestId} to the outputTemplate. In a service, an id of your own such as {JobId} does too.");
            return;
        }

        var all = ids.ToHashSet();
        ShowSame(() => LogRequest.Of(_all, all));
    }

    private void ShowSame(Func<LogRequest?> read)
    {
        var picked = Selected;
        var from = IsRequest ? _requestFrom : View;
        View = LogView.Events;
        IsAround = false;
        (_readRequest, _requestFrom) = (read, from);
        ReadRequest();
        Selected ??= Entries.FirstOrDefault(e => ReferenceEquals(e, picked)); // The list dropped it if the filter hid it.
        ShowPicked?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Also when more of the log was read: the request may have gone on.</summary>
    private void ReadRequest()
    {
        Request = _readRequest();
        if (Request is null)
        {
            Arrange(); // The oldest events left the list, and these with them.
            return;
        }

        SetEntries([.. Request.Steps.Select(s => s.Entry)]);
        PickStep();
    }

    private void PickStep() => SelectedStep = Request?.Steps.FirstOrDefault(s => ReferenceEquals(s.Entry, Selected));
}
