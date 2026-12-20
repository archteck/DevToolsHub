using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed partial class TextDiffViewModel(IToolHost host) : SmallToolViewModel(host), IAcceptsFiles
{
    [ObservableProperty]
    private string _oldText = string.Empty;

    [ObservableProperty]
    private string _newText = string.Empty;

    [ObservableProperty]
    private bool _ignoreCase;

    [ObservableProperty]
    private bool _ignoreWhitespace;

    [ObservableProperty]
    private bool _onlyChanges;

    [ObservableProperty]
    private IReadOnlyList<DiffLine> _lines = [];

    [ObservableProperty]
    private string _summary = "Paste, open or drop the two versions above.";

    [ObservableProperty]
    private string? _oldFile;

    [ObservableProperty]
    private string? _newFile;

    private const long MaxFileBytes = 20 * 1024 * 1024;

    partial void OnOldTextChanged(string value) => Compare();

    partial void OnNewTextChanged(string value) => Compare();

    partial void OnIgnoreCaseChanged(bool value) => Compare();

    partial void OnIgnoreWhitespaceChanged(bool value) => Compare();

    partial void OnOnlyChangesChanged(bool value) => Compare();

    [RelayCommand]
    private void Swap()
    {
        (OldFile, NewFile) = (NewFile, OldFile);
        (OldText, NewText) = (NewText, OldText);
    }

    [RelayCommand]
    private async Task PasteNewAsync()
    {
        var text = await Host.Clipboard.GetTextAsync().ConfigureAwait(true);
        if (!string.IsNullOrEmpty(text))
        {
            NewFile = null;
            NewText = text;
        }
    }

    [RelayCommand]
    private async Task OpenOldAsync()
    {
        if (await Host.Dialogs.OpenFileAsync("Open the original file").ConfigureAwait(true) is { } path)
        {
            await LoadFileAsync(path, changed: false).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task OpenNewAsync()
    {
        if (await Host.Dialogs.OpenFileAsync("Open the changed file").ConfigureAwait(true) is { } path)
        {
            await LoadFileAsync(path, changed: true).ConfigureAwait(true);
        }
    }

    /// <summary>Loads a text file into one side. Binary and huge files are refused with a message.</summary>
    public async Task LoadFileAsync(string path, bool changed)
    {
        try
        {
            if (new FileInfo(path).Length > MaxFileBytes)
            {
                Host.Notifier.ShowError($"{Path.GetFileName(path)} is over 20 MB: too big to compare here.");
                return;
            }

            var text = await File.ReadAllTextAsync(path).ConfigureAwait(true);
            if (text.Contains('\0', StringComparison.Ordinal))
            {
                Host.Notifier.ShowError($"{Path.GetFileName(path)} isn't a text file.");
                return;
            }

            if (changed)
            {
                NewFile = path;
                NewText = text;
            }
            else
            {
                OldFile = path;
                OldText = text;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't read the file: " + ex.Message);
        }
    }

    /// <summary>Two files: the first is the original. One file: the empty side, else the changed side.</summary>
    public async Task OpenFilesAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count >= 2)
        {
            await LoadFileAsync(paths[0], changed: false).ConfigureAwait(true);
            await LoadFileAsync(paths[1], changed: true).ConfigureAwait(true);
        }
        else if (paths.Count == 1)
        {
            await LoadFileAsync(paths[0], changed: OldText.Length > 0 && NewText.Length == 0).ConfigureAwait(true);
        }
    }

    protected override bool HasCustomExample => true;

    public override void LoadExample()
    {
        OldFile = null;
        NewFile = null;
        OldText = ToolExamples.DiffOld;
        NewText = ToolExamples.DiffNew;
    }

    protected override void OnPaste(string text)
    {
        OldFile = null;
        OldText = text;
    }

    private void Compare()
    {
        if (OldText.Length == 0 && NewText.Length == 0)
        {
            Lines = [];
            Summary = "Paste the two versions above.";
            return;
        }

        var result = TextDiff.Compare(OldText, NewText, new DiffOptions(IgnoreCase, IgnoreWhitespace));
        Summary = result.Identical ? "The texts are the same." : $"{result.Removed} lines removed, {result.Added} added";
        Lines = OnlyChanges ? OnlyChangesWithContext(result.Lines) : result.Lines;
    }

    // Changed lines with two lines of context around them.
    private static List<DiffLine> OnlyChangesWithContext(IReadOnlyList<DiffLine> lines)
    {
        var keep = new bool[lines.Count];
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Kind != DiffKind.Same)
            {
                for (var j = Math.Max(0, i - 2); j <= Math.Min(lines.Count - 1, i + 2); j++)
                {
                    keep[j] = true;
                }
            }
        }

        var list = new List<DiffLine>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (keep[i])
            {
                list.Add(lines[i]);
            }
            else if (i > 0 && keep[i - 1])
            {
                list.Add(new DiffLine(DiffKind.Same, null, null, "⋯"));
            }
        }

        return list;
    }
}

public static class DiffTexts
{
    public static Avalonia.Data.Converters.FuncValueConverter<DiffKind, string> Marker { get; } =
        new(kind => kind switch { DiffKind.Added => "+", DiffKind.Removed => "−", _ => string.Empty });
}
