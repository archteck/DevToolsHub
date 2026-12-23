using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed partial class SqlFormatterViewModel(IToolHost host) : SmallToolViewModel(host)
{
    private const int MostQueries = 2000;
    private bool _filling;

    /// <summary>The queries of a piece of log, when it has more than one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQueries))]
    private IReadOnlyList<LoggedQuery> _queries = [];

    [ObservableProperty]
    private LoggedQuery? _selectedQuery;

    [ObservableProperty]
    private string _queriesSummary = string.Empty;

    public bool HasQueries => Queries.Count > 0;

    [ObservableProperty]
    private string _input = string.Empty;

    [ObservableProperty]
    private string _output = string.Empty;

    [ObservableProperty]
    private bool _uppercase = true;

    [ObservableProperty]
    private bool _inlineParameters = true;

    [ObservableProperty]
    private string _notes = string.Empty;

    partial void OnInputChanged(string value) => ReadInput();

    partial void OnSelectedQueryChanged(LoggedQuery? value)
    {
        if (!_filling)
        {
            Run();
        }
    }

    partial void OnUppercaseChanged(bool value) => Run();

    partial void OnInlineParametersChanged(bool value) => Run();

    protected override string? Example => ToolExamples.EfCoreLog;

    protected override void OnPaste(string text) => Input = text;

    private void ReadInput()
    {
        var found = SqlLog.Read(Input);
        _filling = true;
        Queries = found.Count > 1 ? [.. found.Take(MostQueries)] : [];
        SelectedQuery = Queries.Count > 0 ? Queries[0] : null;
        _filling = false;
        QueriesSummary = Describe(found);
        Run();
    }

    private static string Describe(IReadOnlyList<LoggedQuery> found)
    {
        if (found.Count < 2)
        {
            return string.Empty;
        }

        var text = $"{found.Count:N0} queries";
        if (found.Any(q => q.Milliseconds is not null))
        {
            text += $", {found.Sum(q => q.Milliseconds ?? 0):N0} ms in all, the slowest {found.Max(q => q.Milliseconds ?? 0):N0} ms";
        }

        var most = found.CountBy(q => SqlLog.ShapeOf(q.Sql)).Max(q => q.Value);
        text += most == 1 ? ", all different." : $". The same one ran {most:N0} times" + (most >= QueryGroup.BurstFrom ? ": maybe a query inside a loop (N+1)." : ".");
        return found.Count > MostQueries ? $"{text} The list has the first {MostQueries:N0}." : text;
    }

    /// <summary>Every query of the log, formatted, one after the other.</summary>
    [RelayCommand]
    private Task CopyAllAsync() => CopyCommand.ExecuteAsync(string.Join("\n\n", Queries.Select((q, i) =>
        $"-- {i + 1}{(q.Time.Length > 0 ? " · " + q.Time : string.Empty)}{(q.Milliseconds is null ? string.Empty : " · " + q.DurationText)}\n{Format(q.Text).Text.Trim()}")));

    private SqlFormatResult Format(string text) => SqlFormatter.Format(text, new SqlFormatOptions(Uppercase, 4, InlineParameters));

    private void Run()
    {
        var result = Format(SelectedQuery?.Text ?? Input);
        Output = result.Text;
        Notes = string.Join("  ", result.Notes);
    }
}
