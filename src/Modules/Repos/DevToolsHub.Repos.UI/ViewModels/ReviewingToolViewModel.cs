using System.Collections;
using System.Globalization;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>What was marked as fine, in one tool: a text that says what it is, and the day it was marked.</summary>
public sealed class ReviewedSettings
{
    public Dictionary<string, DateOnly> Fine { get; set; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ReviewedSettings))]
internal sealed partial class ReviewedJsonContext : JsonSerializerContext;

/// <summary>
/// The findings of a tool that the user looked at and said are fine. They are known by what they are, not by their line, and
/// what makes them a problem is part of it: when that changes, the finding is a new one and shows again.
/// </summary>
public sealed class ReviewedFindings
{
    private readonly ISettingsStore _settings;
    private readonly string _section;
    private Dictionary<string, DateOnly> _fine = [];

    public ReviewedFindings(ISettingsStore settings, string toolId)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _section = toolId + "-reviewed";
        Read();
    }

    /// <summary>What is kept now: the solution page marks the findings of the tools too. True when it isn't what was read before.</summary>
    public bool Read()
    {
        // On Windows the same file can come with another case.
        var now = new Dictionary<string, DateOnly>(_settings.Load(_section, ReviewedJsonContext.Default.ReviewedSettings)?.Fine ?? [], StringComparer.OrdinalIgnoreCase);
        var changed = now.Count != _fine.Count || now.Any(f => Since(f.Key) != f.Value);
        _fine = now;
        return changed;
    }

    public DateOnly? Since(string key) => _fine.TryGetValue(key, out var day) ? day : null;

    public void Mark(IEnumerable<string> keys, bool fine)
    {
        ArgumentNullException.ThrowIfNull(keys);
        Read();
        var today = DateOnly.FromDateTime(DateTime.Now);
        foreach (var key in keys)
        {
            if (fine)
            {
                _fine[key] = today;
            }
            else
            {
                _fine.Remove(key);
            }
        }

        _settings.Save(_section, new ReviewedSettings { Fine = new(_fine) }, ReviewedJsonContext.Default.ReviewedSettings);
    }

    /// <summary>The secret itself is never kept: a number from 0 to 255 made from it is enough to notice, nearly always, that it changed.</summary>
    public static string KeyOf(SecretFinding finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        return string.Create(CultureInfo.InvariantCulture, $"{finding.File}|{finding.Kind}|{finding.Name}|{finding.Check}");
    }
}

/// <summary>A row that can be marked as fine.</summary>
public abstract class ReviewedRow
{
    /// <summary>What it is known by; null when there is nothing in it to look at.</summary>
    public abstract string? ReviewKey { get; }

    public DateOnly? FineSince { get; internal set; }

    public bool IsFine => FineSince is not null;

    public bool CanMark => ReviewKey is not null && !IsFine;

    public string FineText => FineSince is { } day ? $"You marked it as fine on {day.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}. It shows again if it changes." : string.Empty;
}

/// <summary>A tool whose findings can be marked as fine: those leave the list and the counts, and have a list of their own.</summary>
public abstract partial class ReviewingToolViewModel : WorkspaceToolViewModel, IShowsTarget
{
    private readonly ReviewedFindings _reviewed;

    protected ReviewingToolViewModel(IToolHost host, string toolId)
        : base(host) => _reviewed = new ReviewedFindings(Host.Settings, toolId);

    /// <summary>Shows the ones marked as fine, and only those.</summary>
    [ObservableProperty]
    private bool _showFine;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasFine), nameof(FineTitle))]
    private int _fineCount;

    /// <summary>The list is empty because everything that needed a look got it.</summary>
    [ObservableProperty]
    private bool _isAllFine;

    public bool HasFine => FineCount > 0;

    public string FineTitle => $"Marked as fine  {FineCount}";

    protected abstract IEnumerable<ReviewedRow> Rows { get; }

    /// <summary>What the list shows now, in its order.</summary>
    protected abstract IReadOnlyList<ReviewedRow> Shown { get; }

    protected abstract void ApplyFilter();

    protected abstract void ShowSummary();

    protected abstract void PickRow(ReviewedRow? row);

    /// <summary>Shows every row again, whatever the user had filtered.</summary>
    protected abstract void ClearFilters();

    /// <summary>Another page sends the user here to look at a finding: the item is its <see cref="ReviewedRow.ReviewKey"/>.</summary>
    public Task ShowAsync(ToolTarget target) => ShowTargetAsync(target);

    protected override bool TryShow(ToolTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        ReadMarks();
        ClearFilters();
        if (Rows.FirstOrDefault(r => r.ReviewKey is { } key && key.Equals(target.Item, StringComparison.OrdinalIgnoreCase)) is not { } row)
        {
            ApplyFilter();
            return false;
        }

        ShowFine = row.IsFine;
        ApplyFilter();
        ShowSummary();
        PickRow(row);
        return true;
    }

    /// <summary>What was marked on the solution page since this tool was last on screen.</summary>
    protected override void OnShownAgain()
    {
        if (HasScanned && !IsBusy && _reviewed.Read())
        {
            ReadMarks();
            ApplyFilter();
            ShowSummary();
        }
    }

    protected string FineSummary => FineCount == 0 ? string.Empty : $" · {FineCount} marked as fine";

    partial void OnShowFineChanged(bool value) => ApplyFilter();

    [RelayCommand]
    private void MarkFine(IList? rows) => Mark(rows, true);

    [RelayCommand]
    private void LookAgain(IList? rows) => Mark(rows, false);

    private void Mark(IList? rows, bool fine)
    {
        var chosen = rows?.OfType<ReviewedRow>().Where(r => fine ? r.CanMark : r.IsFine).ToList() ?? [];
        if (chosen.Count == 0)
        {
            return;
        }

        var place = Shown.ToList().FindIndex(chosen.Contains);
        _reviewed.Mark(chosen.Select(r => r.ReviewKey!), fine);
        ReadMarks();
        ApplyFilter();
        ShowSummary();

        // On to the next one, to go through a long list.
        PickRow(Shown.Count == 0 ? null : Shown[Math.Clamp(place, 0, Shown.Count - 1)]);
    }

    /// <summary>After a scan, before the list is filtered.</summary>
    protected void ReadMarks()
    {
        _reviewed.Read();
        foreach (var row in Rows)
        {
            row.FineSince = row.ReviewKey is { } key ? _reviewed.Since(key) : null;
        }

        FineCount = Rows.Count(r => r.IsFine);
        if (FineCount == 0)
        {
            ShowFine = false;
        }
    }

    protected bool IsInView(ReviewedRow row) => row.IsFine == ShowFine;
}
