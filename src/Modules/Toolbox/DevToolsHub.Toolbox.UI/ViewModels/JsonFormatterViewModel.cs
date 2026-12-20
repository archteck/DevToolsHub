using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed partial class JsonFormatterViewModel(IToolHost host) : SmallToolViewModel(host)
{
    public IReadOnlyList<string> Layouts { get; } = ["2 spaces", "4 spaces", "Minified"];

    [ObservableProperty]
    private string _input = string.Empty;

    [ObservableProperty]
    private string _output = string.Empty;

    [ObservableProperty]
    private string _selectedLayout = "2 spaces";

    [ObservableProperty]
    private bool _sortKeys;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    [ObservableProperty]
    private string _summary = string.Empty;

    [ObservableProperty]
    private string _path = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<JsonPathHit> _hits = [];

    [ObservableProperty]
    private string _pathSummary = PathHint;

    private const string PathHint = "JSONPath: try $..id, $.items[0].name or $..items[?@.price < 10]";

    public bool HasError => Error is not null;

    partial void OnInputChanged(string value)
    {
        Refresh();
        Query();
    }

    partial void OnPathChanged(string value) => Query();

    [RelayCommand]
    private Task CopyHitsAsync() => CopyCommand.ExecuteAsync(JsonPath.ToJsonArray(Hits));

    private void Query()
    {
        if (string.IsNullOrWhiteSpace(Path))
        {
            Hits = [];
            PathSummary = PathHint;
            return;
        }

        if (HasError)
        {
            Hits = [];
            PathSummary = "Fix the JSON first.";
            return;
        }

        var result = JsonPath.Query(Input, Path);
        Hits = result.Hits;
        PathSummary = result.Error ?? $"{result.Hits.Count} match{(result.Hits.Count == 1 ? string.Empty : "es")}";
    }

    partial void OnSelectedLayoutChanged(string value) => Refresh();

    partial void OnSortKeysChanged(bool value) => Refresh();

    [RelayCommand]
    private void UseOutput()
    {
        if (!HasError && Output.Length > 0)
        {
            Input = Output;
        }
    }

    [RelayCommand]
    private void Clear() => Input = string.Empty;

    protected override string? Example => ToolExamples.Json;

    protected override void OnPaste(string text) => Input = text;

    private void Refresh()
    {
        var result = SelectedLayout switch
        {
            "Minified" => JsonTool.Minify(Input, SortKeys),
            "4 spaces" => JsonTool.Format(Input, 4, SortKeys),
            _ => JsonTool.Format(Input, 2, SortKeys),
        };
        Error = result.Error;
        if (result.Success)
        {
            Output = result.Text;
            Summary = Output.Length == 0 ? string.Empty : $"Valid JSON · {Output.Length:N0} characters";
        }
        else
        {
            Summary = string.Empty;
        }
    }
}
