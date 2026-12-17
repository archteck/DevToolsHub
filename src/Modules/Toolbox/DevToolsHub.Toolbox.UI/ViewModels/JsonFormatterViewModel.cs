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

    public bool HasError => Error is not null;

    partial void OnInputChanged(string value) => Refresh();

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
