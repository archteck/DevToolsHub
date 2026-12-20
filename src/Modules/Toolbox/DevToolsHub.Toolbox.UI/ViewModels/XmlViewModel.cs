using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed partial class XmlViewModel(IToolHost host) : SmallToolViewModel(host), IAcceptsFiles
{
    [ObservableProperty]
    private string _input = string.Empty;

    [ObservableProperty]
    private string _output = string.Empty;

    [ObservableProperty]
    private bool _minify;

    [ObservableProperty]
    private bool _attributesOnNewLines;

    [ObservableProperty]
    private string _xPath = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<XPathHit> _hits = [];

    [ObservableProperty]
    private string _xPathSummary = "Try //PackageReference/@Include or count(//add)";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool HasError => Error is not null;

    partial void OnInputChanged(string value) => Run();

    partial void OnMinifyChanged(bool value) => Run();

    partial void OnAttributesOnNewLinesChanged(bool value) => Run();

    partial void OnXPathChanged(string value) => Query();

    [RelayCommand]
    private async Task OpenAsync()
    {
        var path = await Host.Dialogs.OpenFileAsync("Open an XML file",
            [new FileFilter("XML", ["*.xml", "*.config", "*.csproj", "*.props", "*.targets", "*.resx", "*.xsd", "*.nuspec"]), new FileFilter("All files", ["*"])]).ConfigureAwait(true);
        if (path is not null)
        {
            await LoadFileAsync(path).ConfigureAwait(true);
        }
    }

    public Task OpenFilesAsync(IReadOnlyList<string> paths) => paths.Count > 0 ? LoadFileAsync(paths[0]) : Task.CompletedTask;

    public async Task LoadFileAsync(string path)
    {
        try
        {
            Input = await File.ReadAllTextAsync(path).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't read the file: " + ex.Message);
        }
    }

    protected override string? Example => ToolExamples.Xml;

    protected override void OnPaste(string text) => Input = text;

    private void Run()
    {
        var result = Minify ? XmlTools.Minify(Input) : XmlTools.Format(Input, 2, AttributesOnNewLines);
        Error = result.Error;
        if (result.Success)
        {
            Output = result.Text;
        }

        Query();
    }

    private void Query()
    {
        var result = XmlTools.Query(Input, XPath);
        Hits = result.Hits;
        XPathSummary = result.Error is { } e ? e
            : result.Scalar is { } s ? "= " + s
            : string.IsNullOrWhiteSpace(XPath) ? "Try //PackageReference/@Include or count(//add)"
            : $"{result.Hits.Count} match{(result.Hits.Count == 1 ? string.Empty : "es")}" + (result.Prefixes.Count > 0 ? "   ·   " + string.Join(", ", result.Prefixes) : string.Empty);
    }
}
