using CommunityToolkit.Mvvm.ComponentModel;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed partial class JsonToCSharpViewModel(IToolHost host) : SmallToolViewModel(host)
{
    [ObservableProperty]
    private string _input = string.Empty;

    [ObservableProperty]
    private string _output = string.Empty;

    [ObservableProperty]
    private string _rootName = "Root";

    [ObservableProperty]
    private string _namespace = string.Empty;

    [ObservableProperty]
    private bool _records;

    [ObservableProperty]
    private bool _attributes = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool HasError => Error is not null;

    partial void OnInputChanged(string value) => Generate();

    partial void OnRootNameChanged(string value) => Generate();

    partial void OnNamespaceChanged(string value) => Generate();

    partial void OnRecordsChanged(bool value) => Generate();

    partial void OnAttributesChanged(bool value) => Generate();

    protected override string? Example => ToolExamples.Json;

    protected override void OnPaste(string text) => Input = text;

    private void Generate()
    {
        var result = JsonToCSharp.Generate(Input, new JsonToCSharpOptions(RootName, Namespace, Records, Attributes));
        Error = result.Error;
        if (result.Success)
        {
            Output = result.Text;
        }
    }
}
