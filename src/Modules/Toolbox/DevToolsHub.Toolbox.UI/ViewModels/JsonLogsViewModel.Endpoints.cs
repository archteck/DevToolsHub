using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

// The requests of each endpoint: how many, how long they took and how many failed.
public sealed partial class JsonLogsViewModel
{
    /// <summary>The only endpoint that the list shows, when it was picked here.</summary>
    private string? _endpoint;

    /// <summary>The endpoints of the events that fit the filter.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEndpoints), nameof(EndpointsText))]
    private IReadOnlyList<EndpointGroup> _endpoints = [];

    [ObservableProperty]
    private EndpointGroup? _selectedEndpoint;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountTitle), nameof(AverageTitle), nameof(SlowestTitle), nameof(FailedTitle))]
    private EndpointSort _endpointsBy;

    public bool HasEndpoints => Endpoints.Count > 0;

    public string EndpointsText => !HasEndpoints ? string.Empty
        : $"{Endpoints.Sum(e => e.Count):N0} requests to {Endpoints.Count:N0} endpoint{(Endpoints.Count == 1 ? string.Empty : "s")}"
            + (Endpoints.Sum(e => e.Failed) is > 0 and var failed ? $" · {failed:N0} failed with a 5xx" : string.Empty);

    public string CountTitle => Title("TIMES", EndpointSort.Count);

    public string AverageTitle => Title("AVERAGE", EndpointSort.Average);

    public string SlowestTitle => Title("SLOWEST", EndpointSort.Slowest);

    public string FailedTitle => Title("5XX", EndpointSort.Failed);

    private string Title(string name, EndpointSort sort) => EndpointsBy == sort ? name + " ↓" : name;

    partial void OnSelectedEndpointChanged(EndpointGroup? value)
    {
        if (value is not null)
        {
            Selected = value.SlowestEntry;
        }
    }

    [RelayCommand]
    private void SortEndpoints(EndpointSort by)
    {
        EndpointsBy = by;
        ShowEndpoints(Endpoints);
    }

    private void ShowEndpoints(IReadOnlyList<EndpointGroup> endpoints)
    {
        var picked = SelectedEndpoint?.Endpoint;
        Endpoints = LogEndpoints.Sort(endpoints, EndpointsBy);
        SelectedEndpoint = Endpoints.FirstOrDefault(e => e.Endpoint.Equals(picked, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The list with only the requests of the endpoint.</summary>
    [RelayCommand]
    private void ShowEndpoint(EndpointGroup? endpoint)
    {
        if (endpoint is not null)
        {
            View = LogView.Events;
            (_group, _endpoint) = (null, endpoint.Endpoint);
            Refilter();
        }
    }
}
