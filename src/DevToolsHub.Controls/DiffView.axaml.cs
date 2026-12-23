using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using DevToolsHub.Abstractions;
using DevToolsHub.Controls.Syntax;

namespace DevToolsHub.Controls;

/// <summary>A line of the diff on screen, with the colours of its code.</summary>
public sealed record DiffRow(DiffLine Line, IReadOnlyList<SyntaxSpan> Spans)
{
    /// <summary>Where lines were left out.</summary>
    public bool IsGap => Line is { Kind: DiffKind.Same, OldNumber: null, NewNumber: null };
}

/// <summary>
/// A unified diff: line numbers of both sides, removed and added lines in colour, changed words stronger, and the code
/// coloured like in the editors, by the name of the file.
/// </summary>
public sealed partial class DiffView : UserControl
{
    public static readonly StyledProperty<IReadOnlyList<DiffLine>?> LinesProperty =
        AvaloniaProperty.Register<DiffView, IReadOnlyList<DiffLine>?>(nameof(Lines));

    public static readonly StyledProperty<string?> FileNameProperty = AvaloniaProperty.Register<DiffView, string?>(nameof(FileName));

    public static readonly StyledProperty<SyntaxLanguage> LanguageProperty =
        AvaloniaProperty.Register<DiffView, SyntaxLanguage>(nameof(Language));

    public static readonly StyledProperty<bool> ShowNumbersProperty =
        AvaloniaProperty.Register<DiffView, bool>(nameof(ShowNumbers), defaultValue: true);

    public static readonly DirectProperty<DiffView, IReadOnlyList<DiffRow>> RowsProperty =
        AvaloniaProperty.RegisterDirect<DiffView, IReadOnlyList<DiffRow>>(nameof(Rows), v => v.Rows);

    public DiffView() => InitializeComponent();

    public static FuncValueConverter<DiffKind, string> Marker { get; } =
        new(kind => kind switch { DiffKind.Added => "+", DiffKind.Removed => "−", _ => string.Empty });

    public IReadOnlyList<DiffLine>? Lines
    {
        get => GetValue(LinesProperty);
        set => SetValue(LinesProperty, value);
    }

    /// <summary>The file the lines are of: its extension says the language.</summary>
    public string? FileName
    {
        get => GetValue(FileNameProperty);
        set => SetValue(FileNameProperty, value);
    }

    /// <summary>The language, when there is no file to tell it.</summary>
    public SyntaxLanguage Language
    {
        get => GetValue(LanguageProperty);
        set => SetValue(LanguageProperty, value);
    }

    /// <summary>False when the lines aren't the ones of a file on disk.</summary>
    public bool ShowNumbers
    {
        get => GetValue(ShowNumbersProperty);
        set => SetValue(ShowNumbersProperty, value);
    }

    public IReadOnlyList<DiffRow> Rows
    {
        get;
        private set => SetAndRaise(RowsProperty, ref field, value);
    } = [];

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);
        if (change.Property == LinesProperty || change.Property == FileNameProperty || change.Property == LanguageProperty)
        {
            Rows = RowsOf(Lines ?? [], FileName is { Length: > 0 } name ? SyntaxLanguages.OfFile(name) : Language);
        }
    }

    /// <summary>Each side is coloured as one text, so a comment or a string of several lines keeps its colour.</summary>
    internal static IReadOnlyList<DiffRow> RowsOf(IReadOnlyList<DiffLine> lines, SyntaxLanguage language)
    {
        var spans = new IReadOnlyList<SyntaxSpan>?[lines.Count];
        if (language != SyntaxLanguage.None)
        {
            Colour(lines, spans, language, DiffKind.Removed);
            Colour(lines, spans, language, DiffKind.Added);
        }

        return [.. lines.Select((line, i) => new DiffRow(line, spans[i] ?? []))];
    }

    private static void Colour(IReadOnlyList<DiffLine> lines, IReadOnlyList<SyntaxSpan>?[] spans, SyntaxLanguage language, DiffKind side)
    {
        var text = new System.Text.StringBuilder();
        var starts = new List<(int Line, int Start)>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Kind == DiffKind.Same || lines[i].Kind == side)
            {
                starts.Add((i, text.Length));
                text.Append(lines[i].Text).Append('\n');
            }
        }

        var found = SyntaxHighlighter.Highlight(text.ToString(), language);
        var next = 0;
        var open = new List<SyntaxSpan>();
        foreach (var (line, start) in starts)
        {
            var end = start + lines[line].Text.Length;
            while (next < found.Count && found[next].Start < end)
            {
                open.Add(found[next++]);
            }

            open.RemoveAll(s => s.End <= start);
            if (open.Count > 0)
            {
                spans[line] =
                [
                    .. open.Select(s => new SyntaxSpan(Math.Max(s.Start, start) - start, Math.Min(s.End, end) - Math.Max(s.Start, start), s.Kind))
                        .Where(s => s.Length > 0),
                ];
            }
        }
    }
}
