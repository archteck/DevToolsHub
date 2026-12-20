using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

/// <summary>JSON to YAML and YAML to JSON; the direction follows what was pasted unless chosen.</summary>
public sealed partial class JsonYamlViewModel(IToolHost host) : SmallToolViewModel(host), IAcceptsFiles
{
    private static readonly JsonDocumentOptions s_json = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public IReadOnlyList<string> Directions { get; } = ["Automatic", "JSON → YAML", "YAML → JSON"];

    [ObservableProperty]
    private string _direction = "Automatic";

    [ObservableProperty]
    private string _input = string.Empty;

    [ObservableProperty]
    private string _output = string.Empty;

    [ObservableProperty]
    private string _inputLabel = "JSON OR YAML";

    [ObservableProperty]
    private string _outputLabel = "RESULT";

    [ObservableProperty]
    private string _summary = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool HasError => Error is not null;

    partial void OnInputChanged(string value) => Convert();

    partial void OnDirectionChanged(string value) => Convert();

    [RelayCommand]
    private void Swap()
    {
        if (HasError || Output.Length == 0)
        {
            return;
        }

        var output = Output;
        Direction = Direction switch
        {
            "JSON → YAML" => "YAML → JSON",
            "YAML → JSON" => "JSON → YAML",
            _ => Direction,
        };
        Input = output;
    }

    [RelayCommand]
    private void Clear() => Input = string.Empty;

    [RelayCommand]
    private async Task OpenAsync()
    {
        var path = await Host.Dialogs.OpenFileAsync("Open a JSON or YAML file",
            [new FileFilter("JSON and YAML", ["*.json", "*.yml", "*.yaml"]), new FileFilter("All files", ["*"])]).ConfigureAwait(true);
        if (path is not null)
        {
            await OpenFilesAsync([path]).ConfigureAwait(true);
        }
    }

    public async Task OpenFilesAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            return;
        }

        try
        {
            Input = await File.ReadAllTextAsync(paths[0]).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't read the file: " + ex.Message);
        }
    }

    protected override string? Example => ToolExamples.AppSettings;

    protected override void OnPaste(string text) => Input = text;

    private void Convert()
    {
        Error = null;
        Summary = string.Empty;
        if (string.IsNullOrWhiteSpace(Input))
        {
            Output = string.Empty;
            InputLabel = "JSON OR YAML";
            OutputLabel = "RESULT";
            return;
        }

        var toYaml = Direction switch
        {
            "JSON → YAML" => true,
            "YAML → JSON" => false,
            _ => IsJson(Input),
        };

        InputLabel = toYaml ? "JSON" : "YAML";
        OutputLabel = toYaml ? "YAML" : "JSON";
        var result = toYaml ? Yaml.FromJson(Input) : Yaml.ToJson(Input);
        Error = result.Error;
        if (!result.Success)
        {
            return;
        }

        Output = result.Text;
        if (!toYaml)
        {
            var docs = Yaml.ParseDocuments(Input);
            Summary = docs.Count > 1 ? $"{docs.Count} documents, written as one JSON array" : "The YAML is " + Yaml.Describe(docs.Count == 0 ? null : docs[0]);
        }
        else
        {
            Summary = $"{Output.Split('\n').Length - 1:N0} lines of YAML";
        }
    }

    private static bool IsJson(string text)
    {
        var t = text.TrimStart();
        if (t.Length == 0 || t[0] is not '{' and not '[' and not '"')
        {
            return false;
        }

        try
        {
            JsonNode.Parse(t, documentOptions: s_json);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
