using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using DevToolsHub.Abstractions;

namespace DevToolsHub.Controls;

/// <summary>
/// What a tool changes, or changed, in a file: the lines before and after it with a few around them, in the colours of
/// the file, and how many. For every tool that writes files. It compares only while it is on screen.
/// </summary>
public sealed partial class FileDiff : UserControl
{
    public static readonly StyledProperty<string?> BeforeProperty = AvaloniaProperty.Register<FileDiff, string?>(nameof(Before));

    public static readonly StyledProperty<string?> AfterProperty = AvaloniaProperty.Register<FileDiff, string?>(nameof(After));

    public static readonly StyledProperty<string?> FileNameProperty = AvaloniaProperty.Register<FileDiff, string?>(nameof(FileName));

    public static readonly StyledProperty<string?> CaptionProperty = AvaloniaProperty.Register<FileDiff, string?>(nameof(Caption));

    public static readonly StyledProperty<string> EmptyTextProperty =
        AvaloniaProperty.Register<FileDiff, string>(nameof(EmptyText), "Nothing changed yet.");

    private readonly DispatcherTimer _timer;
    private bool _stale = true;

    public FileDiff()
    {
        InitializeComponent();

        // Typing changes the text at every key: compare once it pauses.
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _timer.Tick += (_, _) => Compare();
    }

    /// <summary>The file as it was; empty for a new one.</summary>
    public string? Before
    {
        get => GetValue(BeforeProperty);
        set => SetValue(BeforeProperty, value);
    }

    public string? After
    {
        get => GetValue(AfterProperty);
        set => SetValue(AfterProperty, value);
    }

    public string? FileName
    {
        get => GetValue(FileNameProperty);
        set => SetValue(FileNameProperty, value);
    }

    /// <summary>What it is compared with ("Against the file on disk").</summary>
    public string? Caption
    {
        get => GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }

    public string EmptyText
    {
        get => GetValue(EmptyTextProperty);
        set => SetValue(EmptyTextProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);
        if (change.Property == BeforeProperty || change.Property == AfterProperty || change.Property == FileNameProperty
            || change.Property == CaptionProperty || change.Property == EmptyTextProperty)
        {
            _stale = true;
            InvalidateMeasure();
            if (IsEffectivelyVisible && VisualRoot is not null)
            {
                _timer.Stop();
                _timer.Start();
            }
        }
    }

    /// <summary>Laid out only when it shows: a view that was hidden catches up here, before it is drawn.</summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        if (_stale && !_timer.IsEnabled)
        {
            Compare();
        }

        return base.MeasureOverride(availableSize);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _timer.Stop();
    }

    private void Compare()
    {
        _timer.Stop();
        _stale = false;
        var (lines, added, removed) = Changes(Before, After);
        Diff.FileName = FileName;
        Diff.Lines = lines;
        Diff.IsVisible = lines.Count > 0;
        Nothing.IsVisible = lines.Count == 0;
        NothingText.Text = EmptyText;
        CaptionText.Text = Caption;
        AddedText.Text = "+" + added.ToString(CultureInfo.InvariantCulture);
        RemovedText.Text = "−" + removed.ToString(CultureInfo.InvariantCulture);
        AddedText.IsVisible = added > 0;
        RemovedText.IsVisible = removed > 0;
        Header.IsVisible = !string.IsNullOrEmpty(Caption) || added + removed > 0;
    }

    /// <summary>Line endings and a missing last one aren't changes to look at.</summary>
    internal static (IReadOnlyList<DiffLine> Lines, int Added, int Removed) Changes(string? before, string? after)
    {
        var diff = TextDiff.Compare(Text(before), Text(after));
        return diff.Identical ? ([], 0, 0) : (TextDiff.OnlyChanges(diff.Lines, context: 3), diff.Added, diff.Removed);

        static string Text(string? text) => (text ?? string.Empty).ReplaceLineEndings("\n").TrimEnd('\n');
    }
}
