using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed partial class TextDiffViewModel(IToolHost host) : SmallToolViewModel(host)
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
    private string _summary = "Paste the two versions above.";

    partial void OnOldTextChanged(string value) => Compare();

    partial void OnNewTextChanged(string value) => Compare();

    partial void OnIgnoreCaseChanged(bool value) => Compare();

    partial void OnIgnoreWhitespaceChanged(bool value) => Compare();

    partial void OnOnlyChangesChanged(bool value) => Compare();

    [RelayCommand]
    private void Swap() => (OldText, NewText) = (NewText, OldText);

    protected override void OnPaste(string text) => OldText = text;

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
