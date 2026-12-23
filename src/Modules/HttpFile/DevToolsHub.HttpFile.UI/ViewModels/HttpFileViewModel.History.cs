using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.HttpFile.Core.Models;
using DevToolsHub.HttpFile.Core.Services;

namespace DevToolsHub.HttpFile.UI.ViewModels;

/// <summary>A request that was sent since the app opened, and what came back.</summary>
/// <param name="key">The same for every time the same request of the same file is sent.</param>
public sealed class HistoryEntryViewModel(Exchange exchange, string title, string key)
{
    public Exchange Exchange { get; } = exchange;

    public string Title { get; } = title;

    public string Key { get; } = key;

    public string Time { get; } = exchange.At.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    public string Status { get; } = exchange.Response is { } response ? response.StatusCode.ToString(CultureInfo.InvariantCulture) : "Failed";

    public bool IsGood { get; } = exchange.Response is { StatusCode: < 400 };

    public bool IsBad => !IsGood;

    public string Duration { get; } = exchange.Response is { } response ? HttpFileViewModel.FormatDuration(response.Elapsed) : string.Empty;

    /// <summary>The request in one line, with its secrets hidden.</summary>
    public string Request { get; } = $"{exchange.Request.Method} {RequestPreparer.Mask(exchange.Request.Url, exchange.Request.SecretValues)}";

    public string Label => $"{Time} · {Status} · {Title}";

    internal int Size => Exchange.Response?.Body.Length ?? 0;

    /// <summary>What two responses are compared by: the headers have dates and ids that are never the same.</summary>
    internal string Text() => Exchange.Response is { } response
        ? $"{response.StatusCode} {response.ReasonPhrase}\n\n{BodyDecoder.Decode(response) switch { { Kind: BodyKind.Binary } => $"Binary content, {response.Body.Length:N0} bytes.", var body => body.Display }}"
        : Exchange.Error ?? string.Empty;
}

/// <summary>The responses since the app opened. Like every response, they are only in memory: closing the app forgets them.</summary>
public sealed partial class HttpFileViewModel
{
    internal const int MostHistory = 50;
    internal const int MostHistoryBytes = 50 * 1024 * 1024;
    private const int CompareTab = 5;

    private HistoryEntryViewModel? _shown;
    private bool _picking;

    public ObservableCollection<HistoryEntryViewModel> History { get; } = [];

    /// <summary>What the shown response can be compared with: all the others.</summary>
    public ObservableCollection<HistoryEntryViewModel> CompareChoices { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResponsePane), nameof(HistoryTitle))]
    private bool _hasHistory;

    public bool HasResponsePane => HasResponse || HasHistory;

    public string HistoryTitle => HasHistory ? $"History ({History.Count})" : "History";

    [ObservableProperty]
    private HistoryEntryViewModel? _selectedHistory;

    [ObservableProperty]
    private HistoryEntryViewModel? _compareWith;

    [ObservableProperty]
    private int _responseTab;

    [ObservableProperty]
    private string _compareBefore = string.Empty;

    [ObservableProperty]
    private string _compareAfter = string.Empty;

    [ObservableProperty]
    private string _compareEmptyText = string.Empty;

    [ObservableProperty]
    private string _compareFileName = string.Empty;

    partial void OnHasResponseChanged(bool value) => OnPropertyChanged(nameof(HasResponsePane));

    partial void OnSelectedHistoryChanged(HistoryEntryViewModel? value)
    {
        if (!_picking && value is not null && value != _shown)
        {
            Show(value);
        }
    }

    partial void OnCompareWithChanged(HistoryEntryViewModel? value) => Compare();

    partial void OnResponseTabChanged(int value) => Compare();

    [RelayCommand]
    private void ClearHistory()
    {
        History.Clear();
        CompareChoices.Clear();
        _shown = null;
        HasHistory = false;
        Compare();
        if (!HasResponse)
        {
            ResponseTab = 0;
        }
    }

    private void Remember(HttpRequestBlock block, Exchange exchange)
    {
        var entry = new HistoryEntryViewModel(exchange, ResponseTitle, $"{FilePath}\n{block.Name ?? $"{block.Method} {block.Url}"}");
        History.Insert(0, entry);
        while (History.Count > MostHistory || (History.Count > 1 && History.Sum(h => (long)h.Size) > MostHistoryBytes))
        {
            History.RemoveAt(History.Count - 1);
        }

        HasHistory = true;
        OnPropertyChanged(nameof(HistoryTitle));
        Mark(entry);
    }

    private void Show(HistoryEntryViewModel entry)
    {
        ShowPrepared(entry.Title, entry.Exchange.Request);
        if (entry.Exchange.Response is { } response)
        {
            ShowResponse(response);
            ResponseMeta = $"{entry.Time} · {ResponseMeta}";
        }
        else
        {
            ShowProblem(entry.Exchange.Error ?? string.Empty);
            ResponseMeta = entry.Time;
        }

        Mark(entry);
    }

    /// <summary>This is the response that shows, next to the one before it of the same request.</summary>
    private void Mark(HistoryEntryViewModel? entry)
    {
        _shown = entry;
        _picking = true;
        SelectedHistory = entry;
        CompareChoices.Clear();
        foreach (var other in History.Where(h => h != entry))
        {
            CompareChoices.Add(other);
        }

        _picking = false;
        var older = entry is null ? [] : History.Skip(History.IndexOf(entry) + 1);
        CompareWith = entry is null ? null : older.FirstOrDefault(h => h.Key == entry.Key) ?? CompareChoices.FirstOrDefault(h => h.Key == entry.Key);
        Compare();
    }

    private void Compare()
    {
        // A large body takes a moment to format: only when someone is looking.
        if (_picking || ResponseTab != CompareTab)
        {
            return;
        }

        var ready = _shown is not null && CompareWith is not null;
        CompareEmptyText = ready ? "The same status and the same body."
            : _shown is null ? "Pick a response in History to compare it."
            : CompareChoices.Count == 0 ? "Send the request again to see what changed."
            : "Pick above which response to compare this one with.";
        CompareFileName = ResponseLanguage switch
        {
            Controls.Syntax.SyntaxLanguage.Json => "response.json",
            Controls.Syntax.SyntaxLanguage.Xml => "response.xml",
            _ => "response.txt",
        };
        CompareBefore = ready ? CompareWith!.Text() : string.Empty;
        CompareAfter = ready ? _shown!.Text() : string.Empty;
    }
}
