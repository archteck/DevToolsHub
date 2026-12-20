using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed record UrlPartRow(string Name, string Value);

/// <summary>One query parameter, editable; editing it rebuilds the URL.</summary>
public sealed partial class QueryRow(UrlParserViewModel owner, string name, string value, bool hasValue) : ObservableObject
{
    [ObservableProperty]
    private string _name = name;

    [ObservableProperty]
    private string _value = value;

    public bool HasValue { get; } = hasValue;

    public bool IsUrl => UrlParser.LooksLikeUrl(Value);

    partial void OnNameChanged(string value) => owner.Rebuild();

    partial void OnValueChanged(string value)
    {
        OnPropertyChanged(nameof(IsUrl));
        owner.Rebuild();
    }

    [RelayCommand]
    private void Remove() => owner.RemoveRow(this);

    [RelayCommand]
    private void Open() => owner.Input = Value;

    [RelayCommand]
    private Task CopyValueAsync() => owner.CopyCommand.ExecuteAsync(Value);
}

public sealed partial class UrlParserViewModel(IToolHost host) : SmallToolViewModel(host)
{
    private UrlParts? _parts;
    private bool _loading;

    [ObservableProperty]
    private string _input = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<UrlPartRow> _partRows = [];

    [ObservableProperty]
    private string _segments = string.Empty;

    [ObservableProperty]
    private string _rebuilt = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    [ObservableProperty]
    private string _querySummary = string.Empty;

    public ObservableCollection<QueryRow> Query { get; } = [];

    public bool HasError => Error is not null;

    public bool HasUrl => _parts is not null;

    partial void OnInputChanged(string value) => Parse();

    [RelayCommand]
    private void Clear() => Input = string.Empty;

    [RelayCommand]
    private void AddParameter()
    {
        if (_parts is null)
        {
            return;
        }

        Query.Add(new QueryRow(this, "name", "value", true));
        Rebuild();
    }

    /// <summary>Puts the rebuilt URL in the input (it is parsed again).</summary>
    [RelayCommand]
    private void UseRebuilt()
    {
        if (Rebuilt.Length > 0)
        {
            Input = Rebuilt;
        }
    }

    protected override string? Example => ToolExamples.Url;

    protected override void OnPaste(string text) => Input = text.Trim();

    internal void RemoveRow(QueryRow row)
    {
        Query.Remove(row);
        Rebuild();
    }

    internal void Rebuild()
    {
        if (_loading || _parts is null)
        {
            return;
        }

        Rebuilt = UrlParser.WithQuery(_parts, Query.Select(q => new QueryParameter(q.Name, q.Value, q.HasValue)));
        QuerySummary = Query.Count == 0 ? "No query parameters" : $"{Query.Count} parameter{(Query.Count == 1 ? string.Empty : "s")} · edit them and the URL below follows";
    }

    private void Parse()
    {
        var result = UrlParser.Parse(Input);
        _parts = result.Parts;
        Error = result.Error;
        OnPropertyChanged(nameof(HasUrl));
        _loading = true;
        Query.Clear();
        if (_parts is null)
        {
            PartRows = [];
            Segments = string.Empty;
            Rebuilt = string.Empty;
            QuerySummary = string.Empty;
            _loading = false;
            return;
        }

        var p = _parts;
        var rows = new List<UrlPartRow>();
        void Add(string name, string value)
        {
            if (value.Length > 0)
            {
                rows.Add(new UrlPartRow(name, value));
            }
        }

        Add("Scheme", p.Scheme);
        Add("User", p.UserInfo);
        Add("Host", p.Host);
        Add("Host (IDN)", p.IdnHost != p.Host ? p.IdnHost : string.Empty);
        Add("Port", p.Port is { } port ? port.ToString(CultureInfo.InvariantCulture) + (p.DefaultPort ? " (default)" : string.Empty) : string.Empty);
        Add("Origin", p.Origin);
        Add("Path", p.Path);
        Add("Fragment", p.Fragment);
        PartRows = rows;
        Segments = p.Segments.Count == 0 ? string.Empty : string.Join("  ›  ", p.Segments);
        foreach (var q in p.Query)
        {
            Query.Add(new QueryRow(this, q.Name, q.Value, q.HasValue));
        }

        _loading = false;
        Rebuild();
    }
}
