using Avalonia;
using Avalonia.Controls;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.Controls;

/// <summary>A unified diff: line numbers of both sides, removed and added lines in colour, changed words stronger.</summary>
public sealed partial class DiffView : UserControl
{
    public static readonly StyledProperty<IReadOnlyList<DiffLine>?> LinesProperty =
        AvaloniaProperty.Register<DiffView, IReadOnlyList<DiffLine>?>(nameof(Lines));

    public DiffView() => InitializeComponent();

    public IReadOnlyList<DiffLine>? Lines
    {
        get => GetValue(LinesProperty);
        set => SetValue(LinesProperty, value);
    }
}
