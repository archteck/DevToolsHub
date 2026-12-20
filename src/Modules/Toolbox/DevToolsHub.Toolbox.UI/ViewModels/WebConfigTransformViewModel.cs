using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed partial class WebConfigTransformViewModel(IToolHost host) : SmallToolViewModel(host), IAcceptsFiles
{
    [ObservableProperty]
    private string _source = string.Empty;

    [ObservableProperty]
    private string _transform = string.Empty;

    [ObservableProperty]
    private string? _sourceFile;

    [ObservableProperty]
    private string? _transformFile;

    [ObservableProperty]
    private string _result = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<string> _log = [];

    [ObservableProperty]
    private IReadOnlyList<DiffLine> _changes = [];

    [ObservableProperty]
    private string _summary = "Paste or open a web.config and its transform (Web.Release.config...).";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    [ObservableProperty]
    private bool _showChanges = true;

    public bool HasError => Error is not null;

    partial void OnSourceChanged(string value) => Run();

    partial void OnTransformChanged(string value) => Run();

    [RelayCommand]
    private async Task OpenSourceAsync()
    {
        if (await PickAsync("Open web.config").ConfigureAwait(true) is { } path && await ReadAsync(path).ConfigureAwait(true) is { } text)
        {
            SourceFile = Path.GetFileName(path);
            Source = text;
            await TryOpenSiblingTransformAsync(path).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task OpenTransformAsync()
    {
        if (await PickAsync("Open the transform (Web.Release.config...)").ConfigureAwait(true) is { } path
            && await ReadAsync(path).ConfigureAwait(true) is { } text)
        {
            TransformFile = Path.GetFileName(path);
            Transform = text;
        }
    }

    [RelayCommand]
    private async Task PasteTransformAsync()
    {
        if (await Host.Clipboard.GetTextAsync().ConfigureAwait(true) is { Length: > 0 } text)
        {
            TransformFile = null;
            Transform = text;
        }
    }

    [RelayCommand]
    private async Task SaveResultAsync()
    {
        if (string.IsNullOrEmpty(Result))
        {
            return;
        }

        var path = await Host.Dialogs.SaveFileAsync("Save the transformed web.config", "web.config",
            [new FileFilter("Config", ["*.config"])]).ConfigureAwait(true);
        if (path is null)
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(path, Result).ConfigureAwait(true);
            Host.Notifier.ShowInfo("Saved to " + path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't save: " + ex.Message);
        }
    }

    /// <summary>Loads a dropped file: a file with xdt: in it is the transform, any other the web.config.</summary>
    public async Task OpenFilesAsync(IReadOnlyList<string> paths)
    {
        foreach (var path in paths.Take(2))
        {
            await LoadFileAsync(path).ConfigureAwait(true);
        }
    }

    public async Task LoadFileAsync(string path)
    {
        if (await ReadAsync(path).ConfigureAwait(true) is not { } text)
        {
            return;
        }

        if (text.Contains(XdtTransform.Xdt.NamespaceName, StringComparison.Ordinal))
        {
            TransformFile = Path.GetFileName(path);
            Transform = text;
        }
        else
        {
            SourceFile = Path.GetFileName(path);
            Source = text;
            await TryOpenSiblingTransformAsync(path).ConfigureAwait(true);
        }
    }

    protected override bool HasCustomExample => true;

    public override void LoadExample()
    {
        SourceFile = null;
        TransformFile = null;
        Source = ToolExamples.WebConfig;
        Transform = ToolExamples.WebConfigTransform;
    }

    protected override void OnPaste(string text)
    {
        if (text.Contains("XML-Document-Transform", StringComparison.Ordinal))
        {
            TransformFile = null;
            Transform = text;
        }
        else
        {
            SourceFile = null;
            Source = text;
        }
    }

    /// <summary>With web.config opened and no transform yet, picks Web.Release.config next to it if there is one.</summary>
    private async Task TryOpenSiblingTransformAsync(string path)
    {
        if (!string.IsNullOrWhiteSpace(Transform))
        {
            return;
        }

        var folder = Path.GetDirectoryName(path) ?? ".";
        var stem = Path.GetFileNameWithoutExtension(path);
        var sibling = Path.Combine(folder, stem + ".Release.config");
        if (File.Exists(sibling) && await ReadAsync(sibling).ConfigureAwait(true) is { } text)
        {
            TransformFile = Path.GetFileName(sibling);
            Transform = text;
        }
    }

    private void Run()
    {
        var result = XdtTransform.Apply(Source, Transform);
        Error = result.Error;
        Log = result.Log;
        Result = result.Text;
        if (!result.Success || result.Text.Length == 0)
        {
            Changes = [];
            Summary = result.Success ? "Paste or open a web.config and its transform (Web.Release.config...)." : "The transform couldn't be applied.";
            return;
        }

        var diff = TextDiff.Compare(Normalize(Source), Normalize(result.Text), new DiffOptions(false, true));
        Changes = diff.Identical ? [] : [.. diff.Lines.Where(l => l.Kind != DiffKind.Same)];
        Summary = diff.Identical
            ? "The transform changes nothing."
            : $"{diff.Added} line{(diff.Added == 1 ? string.Empty : "s")} added, {diff.Removed} removed";
    }

    private static string Normalize(string xml) => xml.Replace("\r\n", "\n", StringComparison.Ordinal);

    private Task<string?> PickAsync(string title) =>
        Host.Dialogs.OpenFileAsync(title, [new FileFilter("Config", ["*.config", "*.xml"]), new FileFilter("All files", ["*"])]);

    private async Task<string?> ReadAsync(string path)
    {
        try
        {
            return await File.ReadAllTextAsync(path).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't read the file: " + ex.Message);
            return null;
        }
    }
}
