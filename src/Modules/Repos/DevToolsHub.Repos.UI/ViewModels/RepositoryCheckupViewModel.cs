using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

public sealed class CheckupSettings
{
    public string? Tab { get; set; }

    public string? Owner { get; set; }

    /// <summary>By list, the column that orders it.</summary>
    public Dictionary<string, string> Sorts { get; set; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(CheckupSettings))]
internal sealed partial class CheckupJsonContext : JsonSerializerContext;

/// <summary>
/// What needs a look in the repositories of the user and of their organizations: known vulnerabilities, main branches that fail,
/// repositories without Dependabot, and branches that were merged and are still there.
/// </summary>
public sealed partial class RepositoryCheckupViewModel : GitHubToolViewModel, IClosingGuard, IDisposable
{
    public const string ToolId = "repository-checkup";

    private readonly RepositoryCheckupClient _client;
    private readonly PullRequestClient _pullRequests;
    private readonly BranchCleaner _cleaner;
    private readonly IGitRunner _git;
    private readonly CheckupSettings _settings;
    private CancellationTokenSource? _loading;
    private bool _isStarted;
    private bool _isClosed;
    private bool _isFilling;

    public RepositoryCheckupViewModel(IToolHost host, IGitHubCli gh, IGitRunner git, TimeProvider? clock = null, Func<TimeSpan, CancellationToken, Task>? wait = null)
        : base(host)
    {
        clock ??= TimeProvider.System;
        _git = git;
        _client = new RepositoryCheckupClient(gh);
        _pullRequests = new PullRequestClient(gh);
        _cleaner = new BranchCleaner(_pullRequests, wait);
        _settings = host.Settings.Load(ToolId, CheckupJsonContext.Default.CheckupSettings) ?? new CheckupSettings();
        Alerts = new CheckupAlertsViewModel(this, clock);
        Builds = new CheckupBuildsViewModel(this, clock);
        NoDependabot = new CheckupNoDependabotViewModel(this, clock);
        Branches = new CheckupBranchesViewModel(this, clock);
        Tabs = [Alerts, Builds, NoDependabot, Branches];
        _owners = [OwnerChoice.Everyone];
        _selectedOwner = OwnerChoice.Everyone;
        _selectedTab = Tabs.FirstOrDefault(t => t.Title == _settings.Tab) ?? Alerts;
    }

    public CheckupAlertsViewModel Alerts { get; }

    public CheckupBuildsViewModel Builds { get; }

    public CheckupNoDependabotViewModel NoDependabot { get; }

    public CheckupBranchesViewModel Branches { get; }

    public IReadOnlyList<CheckupTabViewModel> Tabs { get; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowsDelete))]
    private CheckupTabViewModel? _selectedTab;

    [ObservableProperty]
    private IReadOnlyList<OwnerChoice> _owners;

    [ObservableProperty]
    private OwnerChoice? _selectedOwner;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _summary = string.Empty;

    /// <summary>What is missing from the lists, and why.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasWarning))]
    private string? _warning;

    public bool HasWarning => !string.IsNullOrEmpty(Warning);

    partial void OnSelectedTabChanged(CheckupTabViewModel? value)
    {
        if (value is not null)
        {
            Save(s => s.Tab = value.Title);
        }
    }

    partial void OnSelectedOwnerChanged(OwnerChoice? value)
    {
        if (!_isFilling && value is not null)
        {
            Save(s => s.Owner = value.Login);
            foreach (var tab in Tabs)
            {
                tab.Show();
            }
        }
    }

    /// <summary>The first time the tool is shown.</summary>
    public async Task StartAsync()
    {
        if (!_isStarted)
        {
            _isStarted = true;
            await LoadAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    public override async Task LoadAsync()
    {
        if (_isClosed || Run is not null)
        {
            return;
        }

        var token = Restart(ref _loading);
        IsBusy = true;
        Setup = null;
        Warning = null;
        Summary = "Asking GitHub...";
        foreach (var tab in Tabs)
        {
            (tab.IsReading, tab.HasFailed, tab.CountText) = (true, false, string.Empty);
            tab.Show();
        }

        try
        {
            var local = GitHubWorkspace.FindAsync(Host.Workspace.Folder, _git, token);
            var page = await _client.ReadAsync(Counting(n => $"Asking GitHub... {n:N0} repositories so far", token), token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            Setup = SetupFor(page.Problem);
            if (NeedsSetup)
            {
                Summary = "gh isn't ready.";
                return;
            }

            List<string?> missing = [Missing(page.Problem, page.Warning)];
            var folder = Host.Workspace.Folder;
            var here = await local.ConfigureAwait(true);

            // Dependabot's own pull requests often solve an alert, and GitHub only links the ones it opened for that.
            Summary = $"{page.Repositories.Count:N0} repositories. Reading the pull requests of Dependabot...";
            PullRequestPage? updates = null;
            if (page.Problem is null && page.Repositories.Any(r => r.Alerts.Count > 0))
            {
                updates = await _pullRequests.ListAsync(PullRequestList.Dependabot, [], null, token).ConfigureAwait(true);
                missing.Add(Missing(updates.Problem, null));
            }

            token.ThrowIfCancellationRequested();
            FillOwners(page);
            foreach (var tab in Tabs)
            {
                (tab.IsReading, tab.HasFailed) = (tab == Branches && page.Problem is null, page.Problem is not null);
            }

            Alerts.Load(page.Repositories, updates is { Problem: null } || updates is { Items.Count: > 0 } ? updates.Items : page.Repositories.Any(r => r.Alerts.Count > 0) ? null : []);
            Builds.Load(page.Repositories);
            NoDependabot.Load(page.Repositories, here, folder);

            // The slow part: the rest is on screen by now.
            var writable = page.Repositories.Where(r => r is { CanWrite: true, Main: not null }).Select(r => r.Name).ToList();
            Branches.Load([]);
            if (page.Problem is null)
            {
                var (branches, warning, problem) = await _client.BranchesAsync(writable, Counting(n => $"Looking for merged branches... {n:N0} of {writable.Count:N0} repositories", token), token).ConfigureAwait(true);
                token.ThrowIfCancellationRequested();
                missing.Add(Missing(problem, warning));
                (Branches.IsReading, Branches.HasFailed) = (false, problem is not null);
                Branches.Load(branches);
            }

            Warning = missing.OfType<string>().Distinct().ToList() is { Count: > 0 } texts ? string.Join(" ", texts) : null;
            var organizations = page.Owners.Count - 1;
            Summary = $"{SolutionRowViewModel.Plural(page.Repositories.Count, "repository", "repositories")} of yours"
                + (organizations > 0 ? $" and of {SolutionRowViewModel.Plural(organizations, "organization")}" : string.Empty) + $" · signed in as {page.Login}";
        }
        catch (OperationCanceledException)
        {
            // It was asked for again, or the tool was closed.
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                IsBusy = false;
            }
        }
    }

    private Progress<int> Counting(Func<int, string> text, CancellationToken token) => new(n =>
    {
        if (IsBusy && !token.IsCancellationRequested)
        {
            Summary = text(n);
        }
    });

    private static string? Missing(GitHubProblem? problem, string? warning) =>
        problem is not null ? "Not everything could be read: " + problem.Message : warning is not null ? $"GitHub left something out: {warning}." : null;

    private void FillOwners(CheckupPage page)
    {
        _isFilling = true;
        Owners = OwnerChoice.Of([.. page.Repositories.Select(r => r.Name)], page.Login);
        SelectedOwner = Owners.FirstOrDefault(o => string.Equals(o.Login, _settings.Owner, StringComparison.OrdinalIgnoreCase)) ?? Owners[0];
        _isFilling = false;
    }

    internal string? SortOf(string tab) => _settings.Sorts.GetValueOrDefault(tab);

    internal void KeepSort(CheckupTabViewModel tab) => Save(s =>
    {
        s.Sorts.Remove(tab.Title);
        if (tab.Sort.Text is { } text)
        {
            s.Sorts[tab.Title] = text;
        }
    });

    internal Task OpenPageAsync(string? url) => OpenAsync(url);

    internal Task ShowInAsync(ToolTarget target) => Host.Tools.OpenAsync(target);

    // ---------------------------------------------------------------- deleting branches

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowsLists), nameof(ShowsDelete))]
    private CheckupBranchRunViewModel? _run;

    public bool ShowsLists => Run is null;

    public bool ShowsDelete => ShowsLists && SelectedTab == Branches;

    /// <summary>The question about the picked ones. Nothing is sent before it is answered.</summary>
    [RelayCommand]
    private void AskToDelete()
    {
        if (Run is null && !IsBusy && Branches.Picked is { Count: > 0 } picked)
        {
            Run = new CheckupBranchRunViewModel(picked, _cleaner, Host.Notifier);
        }
    }

    [RelayCommand]
    private void CloseRun()
    {
        if (Run is { IsRunning: false } run)
        {
            Run = null;
            Branches.Forget(run.Deleted);
            run.Dispose();
        }
    }

    // ----------------------------------------------------------------

    private void Save(Action<CheckupSettings> change)
    {
        change(_settings);
        Host.Settings.Save(ToolId, _settings, CheckupJsonContext.Default.CheckupSettings);
    }

    public async Task<bool> CanCloseAsync() => Run is not { IsRunning: true }
        || await Host.Dialogs.ConfirmAsync("Stop deleting?", "Branches are still being deleted on GitHub. The others stay.", "Stop and close").ConfigureAwait(true);

    public void Dispose()
    {
        _isClosed = true;
        _loading?.Cancel();
        _loading?.Dispose();
        _loading = null;
        Run?.Dispose();
    }
}
