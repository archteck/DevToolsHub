using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed record TextCaseOption(TextCase Case, string Name);

public sealed partial class TextToolsViewModel(IToolHost host) : SmallToolViewModel(host)
{
    public IReadOnlyList<TextCaseOption> Cases { get; } =
    [
        new(TextCase.Camel, "camelCase"),
        new(TextCase.Pascal, "PascalCase"),
        new(TextCase.Snake, "snake_case"),
        new(TextCase.Kebab, "kebab-case"),
        new(TextCase.Constant, "CONSTANT_CASE"),
        new(TextCase.Title, "Title Case"),
        new(TextCase.Sentence, "Sentence case"),
        new(TextCase.Lower, "lower case"),
        new(TextCase.Upper, "UPPER CASE"),
    ];

    private readonly TextHistory _history = new();
    private bool _restoring;

    [ObservableProperty]
    private string _text = string.Empty;

    [ObservableProperty]
    private int _caret;

    [ObservableProperty]
    private bool _ignoreCase;

    [ObservableProperty]
    private string _stats = "0 characters · 0 words · 0 lines";

    [ObservableProperty]
    private string _listA = string.Empty;

    [ObservableProperty]
    private string _listB = string.Empty;

    [ObservableProperty]
    private string _onlyInA = string.Empty;

    [ObservableProperty]
    private string _onlyInB = string.Empty;

    [ObservableProperty]
    private string _inBoth = string.Empty;

    [ObservableProperty]
    private string _listSummary = "One item per line in each list.";

    partial void OnTextChanged(string value)
    {
        if (!_restoring)
        {
            // From the text box; what the buttons change is already in the history.
            _history.Type(value);
            HistoryChanged();
        }

        var s = TextUtilities.Stats(value);
        static string N(int n, string word) => $"{n:N0} {word}{(n == 1 ? string.Empty : "s")}";
        Stats = $"{N(s.Characters, "character")} · {N(s.Words, "word")} · {N(s.Lines, "line")} · {N(s.Paragraphs, "paragraph")} · {N(s.Bytes, "byte")} (UTF-8)";
    }

    partial void OnListAChanged(string value) => Compare();

    partial void OnListBChanged(string value) => Compare();

    partial void OnIgnoreCaseChanged(bool value) => Compare();

    [RelayCommand]
    private void ToCase(TextCaseOption option) => Replace(TextUtilities.ConvertCase(Text, option.Case));

    [RelayCommand]
    private void Lines(string operation) => Replace(TextUtilities.ApplyToLines(Text, Enum.Parse<LineOperation>(operation), IgnoreCase));

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo() => Restore(_history.Undo());

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo() => Restore(_history.Redo());

    private bool CanUndo => _history.CanUndo;

    private bool CanRedo => _history.CanRedo;

    protected override bool HasCustomExample => true;

    public override void LoadExample()
    {
        Replace(ToolExamples.Text);
        ListA = ToolExamples.Text;
        ListB = "Refactoring\nClean Architecture\nDomain-Driven Design\nThe Mythical Man-Month";
    }

    protected override void OnPaste(string text) => Replace(text);

    private void Replace(string text)
    {
        // The buttons write \n where Windows types \r\n: alone, that would be a step in which nothing is seen to change.
        if (text != Text.Replace("\r\n", "\n", StringComparison.Ordinal))
        {
            _history.Replace(text);
            Show(text);
        }
    }

    private void Restore(RestoredText? restored)
    {
        if (restored is not null)
        {
            Show(restored.Text);
            Caret = restored.Caret;
        }
    }

    private void Show(string text)
    {
        _restoring = true;
        Text = text;
        _restoring = false;
        HistoryChanged();
    }

    private void HistoryChanged()
    {
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }

    private void Compare()
    {
        var result = TextUtilities.CompareLists(ListA, ListB, IgnoreCase);
        OnlyInA = string.Join('\n', result.OnlyInFirst);
        OnlyInB = string.Join('\n', result.OnlyInSecond);
        InBoth = string.Join('\n', result.InBoth);
        ListSummary = $"{result.OnlyInFirst.Count} only in A · {result.OnlyInSecond.Count} only in B · {result.InBoth.Count} in both";
    }
}
