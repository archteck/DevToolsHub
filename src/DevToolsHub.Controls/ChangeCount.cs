using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Threading;

namespace DevToolsHub.Controls;

/// <summary>
/// "+12 −3" in the button that opens a <see cref="FileDiff"/>, so that a change shows without going there to look.
/// Nothing while the file is as it was.
/// </summary>
public sealed class ChangeCount : TextBlock
{
    public static readonly StyledProperty<string?> BeforeProperty = AvaloniaProperty.Register<ChangeCount, string?>(nameof(Before));

    public static readonly StyledProperty<string?> AfterProperty = AvaloniaProperty.Register<ChangeCount, string?>(nameof(After));

    private readonly DispatcherTimer _timer;

    public ChangeCount()
    {
        IsVisible = false;

        // Typing changes the text at every key: count once it pauses.
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += (_, _) => Count();
    }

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

    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);
        if (change.Property == BeforeProperty || change.Property == AfterProperty)
        {
            _timer.Stop();
            _timer.Start();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _timer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _timer.Stop();
    }

    private void Count()
    {
        _timer.Stop();
        var (_, added, removed) = FileDiff.Changes(Before, After);
        Inlines?.Clear();
        Add("+", added, "GoodBrush");
        Add("−", removed, "BadBrush");
        IsVisible = added + removed > 0;
        AutomationProperties.SetName(this, $"{added} lines added, {removed} removed");
    }

    private void Add(string sign, int lines, string brush)
    {
        if (lines == 0)
        {
            return;
        }

        var run = new Run((Inlines is { Count: > 0 } ? " " : string.Empty) + sign + lines.ToString(CultureInfo.InvariantCulture));
        run.Bind(TextElement.ForegroundProperty, this.GetResourceObservable(brush));
        run.FontWeight = FontWeight.SemiBold;
        Inlines?.Add(run);
    }
}
