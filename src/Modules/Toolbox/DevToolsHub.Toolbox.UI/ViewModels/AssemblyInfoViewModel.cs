using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed partial class AssemblyInfoViewModel(IToolHost host) : SmallToolViewModel(host), IAcceptsFiles, IDisposable
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(ShowsFile))]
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
        return paths.Count == 0 ? Task.CompletedTask : LoadAnyAsync(paths[0]);
    }

    public void Load(string path)
    {
        CloseFolder();
        Show(path);
    }

    private void Show(string path)
    {
        Path = path;
        var report = AssemblyInspector.Read(path);
        Error = report.Error;
        Report = report.Success ? report : null;
        Filter();
    }

    private static readonly Lazy<string?> ExampleAssembly = new(FindExampleAssembly);

    protected override string? Example => ExampleAssembly.Value;

    /// <summary>
    /// A managed .dll that is on disk: one of the app's own when it runs from a build folder,
    /// otherwise one from an installed .NET runtime (a single-file release has no .dll beside it).
    /// </summary>
    internal static string? FindExampleAssembly()
    {
        var own = System.IO.Path.Combine(AppContext.BaseDirectory, "DevToolsHub.Toolbox.Core.dll");
        if (File.Exists(own))
        {
            return own;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string?[] roots =
        [
            Environment.GetEnvironmentVariable("DOTNET_ROOT"),
            string.IsNullOrEmpty(programFiles) ? null : System.IO.Path.Combine(programFiles, "dotnet"),
            string.IsNullOrEmpty(home) ? null : System.IO.Path.Combine(home, ".dotnet"),
            "/usr/share/dotnet",
            "/usr/lib/dotnet",
            "/usr/local/share/dotnet",
        ];

        foreach (var root in roots)
        {
            if (string.IsNullOrEmpty(root))
            {
                continue;
            }

            var shared = System.IO.Path.Combine(root, "shared", "Microsoft.NETCore.App");
            if (!Directory.Exists(shared))
            {
                continue;
            }

            var found = Directory.EnumerateDirectories(shared)
                .Select(folder => System.IO.Path.Combine(folder, "System.Text.Json.dll"))
                .Where(File.Exists)
                .OrderByDescending(file => file, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    protected override void OnPaste(string text)
    {
        var path = text.Trim().Trim('"');
        if (File.Exists(path) || Directory.Exists(path))
        {
            _ = LoadAnyAsync(path);
        }
        else
        {
            Host.Notifier.ShowError("Paste the path of a .dll, an .exe or a folder with them, or drop it here.");
        }
    }

    private void Filter() =>
        References = Report is null
            ? []
            : [.. Report.References.Where(r => r.Name.Contains(ReferenceFilter.Trim(), StringComparison.OrdinalIgnoreCase))];
}
