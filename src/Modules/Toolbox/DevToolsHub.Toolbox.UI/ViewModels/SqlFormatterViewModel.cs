using CommunityToolkit.Mvvm.ComponentModel;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed partial class SqlFormatterViewModel(IToolHost host) : SmallToolViewModel(host)
{
    [ObservableProperty]
    private string _input = string.Empty;

    [ObservableProperty]
    private string _output = string.Empty;

    [ObservableProperty]
    private bool _uppercase = true;

    [ObservableProperty]
    private bool _inlineParameters = true;

    [ObservableProperty]
    private string _notes = string.Empty;

    partial void OnInputChanged(string value) => Run();

    partial void OnUppercaseChanged(bool value) => Run();

    partial void OnInlineParametersChanged(bool value) => Run();

    protected override string? Example => ToolExamples.EfCoreLog;

    protected override void OnPaste(string text) => Input = text;

    private void Run()
    {
        var result = SqlFormatter.Format(Input, new SqlFormatOptions(Uppercase, 4, InlineParameters));
        Output = result.Text;
        Notes = string.Join("  ", result.Notes);
    }
}
