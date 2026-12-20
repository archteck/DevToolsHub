using CommunityToolkit.Mvvm.ComponentModel;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

/// <summary>A piece of the input text, marked when it is part of a match.</summary>
public sealed record TextSegment(string Text, bool IsMatch);

public sealed partial class RegexViewModel(IToolHost host) : SmallToolViewModel(host)
{
    [ObservableProperty]
    private string _pattern = string.Empty;

    [ObservableProperty]
    private string _input = string.Empty;

    [ObservableProperty]
    private string _replacement = string.Empty;

    [ObservableProperty]
    private bool _useReplacement;

    [ObservableProperty]
    private bool _ignoreCase;

    [ObservableProperty]
    private bool _multiline;

    [ObservableProperty]
    private bool _singleline;

    [ObservableProperty]
    private bool _ignoreWhitespace;

    [ObservableProperty]
    private IReadOnlyList<RegexMatchInfo> _matches = [];

    [ObservableProperty]
    private IReadOnlyList<TextSegment> _segments = [];

    [ObservableProperty]
    private string _replaced = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    [ObservableProperty]
    private string _summary = string.Empty;

    public bool HasError => Error is not null;

    /// <summary>The same pattern as a C# string literal, ready to paste in code.</summary>
    public string CSharpLiteral => Pattern.Length == 0 ? string.Empty :
        Pattern.Contains('"', StringComparison.Ordinal) ? "\"\"\"" + Pattern + "\"\"\"" : "@\"" + Pattern + "\"";

    partial void OnPatternChanged(string value)
    {
        OnPropertyChanged(nameof(CSharpLiteral));
        Run();
    }

    partial void OnInputChanged(string value) => Run();

    partial void OnReplacementChanged(string value) => Run();

    partial void OnUseReplacementChanged(bool value) => Run();

    partial void OnIgnoreCaseChanged(bool value) => Run();

    partial void OnMultilineChanged(bool value) => Run();

    partial void OnSinglelineChanged(bool value) => Run();

    partial void OnIgnoreWhitespaceChanged(bool value) => Run();

    protected override bool HasCustomExample => true;

    public override void LoadExample()
    {
        Pattern = ToolExamples.RegexPattern;
        Input = ToolExamples.RegexInput;
    }

    protected override void OnPaste(string text) => Input = text;

    private void Run()
    {
        var flags = new RegexFlags(IgnoreCase, Multiline, Singleline, IgnoreWhitespace);
        var run = RegexTester.Run(Pattern, Input, flags, UseReplacement ? Replacement : null);
        Error = run.Error;
        Matches = run.Matches;
        Replaced = run.Replaced ?? string.Empty;
        Segments = Split(Input, run.Matches);
        Summary = Pattern.Length == 0 || run.Error is not null
            ? string.Empty
            : run.Matches.Count switch
            {
                0 => "No match",
                1 => "1 match",
                RegexTester.MaxMatches => $"First {RegexTester.MaxMatches} matches",
                var n => $"{n} matches",
            };
    }

    private static List<TextSegment> Split(string input, IReadOnlyList<RegexMatchInfo> matches)
    {
        var segments = new List<TextSegment>();
        var at = 0;
        foreach (var match in matches.Where(m => m.Length > 0))
        {
            if (match.Index > at)
            {
                segments.Add(new(input[at..match.Index], false));
            }

            segments.Add(new(match.Value, true));
            at = match.Index + match.Length;
        }

        if (at < input.Length)
        {
            segments.Add(new(input[at..], false));
        }

        return segments;
    }
}

/// <summary>Small converters for the regex view.</summary>
public static class RegexTexts
{
    public static Avalonia.Data.Converters.FuncValueConverter<bool, string> ResultTitle { get; } =
        new(replace => replace ? "RESULT AFTER REPLACE" : "MATCHES IN THE TEXT");
}
