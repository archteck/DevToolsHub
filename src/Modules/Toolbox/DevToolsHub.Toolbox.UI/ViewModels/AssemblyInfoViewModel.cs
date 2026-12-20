using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed partial class AssemblyInfoViewModel(IToolHost host) : SmallToolViewModel(host), IAcceptsFiles
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private AssemblyReport? _report;

    [ObservableProperty]
    private string? _path;

    [ObservableProperty]
    private string _referenceFilter = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<AssemblyReferenceInfo> _references = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool IsEmpty => Report is null || !Report.Success;

    public bool HasError => Error is not null;

    partial void OnReferenceFilterChanged(string value) => Filter();

    [RelayCommand]
    private async Task OpenAsync()
    {
        var path = await Host.Dialogs.OpenFileAsync("Open a .NET assembly",
            [new FileFilter(".NET assemblies", ["*.dll", "*.exe"]), new FileFilter("All files", ["*"])]).ConfigureAwait(true);
        if (path is not null)
        {
            Load(path);
        }
    }

    [RelayCommand]
    private Task CopySummaryAsync() =>
        Report is { Success: true } r
            ? CopyCommand.ExecuteAsync(string.Join(Environment.NewLine, r.Fields.Select(f => $"{f.Name}: {f.Value}")))
            : Task.CompletedTask;

    public Task OpenFilesAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count > 0)
        {
            Load(paths[0]);
        }

        return Task.CompletedTask;
    }

    public void Load(string path)
    {
        Path = path;
        var report = AssemblyInspector.Read(path);
        Error = report.Error;
        Report = report.Success ? report : null;
        Filter();
    }

    protected override string? Example => typeof(ToolExamples).Assembly.Location;

    protected override void OnPaste(string text)
    {
        var path = text.Trim().Trim('"');
        if (File.Exists(path))
        {
            Load(path);
        }
        else
        {
            Host.Notifier.ShowError("Paste the path of a .dll or .exe, or drop the file here.");
        }
    }

    private void Filter() =>
        References = Report is null
            ? []
            : [.. Report.References.Where(r => r.Name.Contains(ReferenceFilter.Trim(), StringComparison.OrdinalIgnoreCase))];
}
