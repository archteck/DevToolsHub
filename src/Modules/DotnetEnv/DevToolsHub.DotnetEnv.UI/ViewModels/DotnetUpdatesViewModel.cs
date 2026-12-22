using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.DotnetEnv.Core.Models;
using DevToolsHub.DotnetEnv.Core.Services;

namespace DevToolsHub.DotnetEnv.UI.ViewModels;

/// <summary>Lists the global tools and the <c>dotnet new</c> templates of this machine and updates them, showing what dotnet writes.</summary>
public sealed partial class DotnetUpdatesViewModel : ViewModelBase, IClosingGuard, IDisposable
{
    private const int MaxOutputLines = 2000;
    private readonly IToolHost _host;
    private readonly PackageUpdater _updater;
    private readonly PackageUpdatesSettings _settings;
    private readonly CancellationTokenSource _closed = new();
    private readonly CancellationToken _closedToken;
    private bool _initialized;
    private bool _stopRequested;

    public DotnetUpdatesViewModel(IToolHost host, PackageUpdater updater)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
        _updater = updater;
        _closedToken = _closed.Token;
        _settings = PackageUpdatesSettings.Load(host.Settings);
        _includePrerelease = _settings.IncludePrerelease;
    }

    public ObservableCollection<PackageRowViewModel> Tools { get; } = [];

    public ObservableCollection<PackageRowViewModel> Templates { get; } = [];

    public ObservableCollection<UpdateOutputLine> Output { get; } = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsIdle), nameof(CanUpdateSelected))]
    private bool _isBusy;

    [ObservableProperty] private bool _isUpdating;
    [ObservableProperty] private string _title = "Reading what is installed...";
    [ObservableProperty] private string? _problem;
    [ObservableProperty] private bool _includePrerelease;
    [ObservableProperty] private bool _hasOutput;
    [ObservableProperty] private string _updateText = "Update";

    public bool IsIdle => !IsBusy;

    public bool HasTools => Tools.Count > 0;

    public bool HasTemplates => Templates.Count > 0;

    public bool CanUpdateSelected => IsIdle && ToUpdate().Any();

    private IEnumerable<PackageRowViewModel> Rows => Tools.Concat(Templates);

    private IEnumerable<PackageRowViewModel> ToUpdate() => Rows.Where(r => r is { IsSelected: true, CanUpdate: true });

    /// <summary>The first time the tool shows: reads what is installed and checks it.</summary>
    public async Task InitializeAsync()
    {
        if (!_initialized)
        {
            _initialized = true;
            await CheckCommand.ExecuteAsync(null);
        }
    }

    [RelayCommand]
    private async Task CheckAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        Title = "Reading what is installed...";
        try
        {
            _updater.Forget();
            var installed = await _updater.ListAsync(_closedToken);
            Show(installed.Items, []);
            Problem = installed.Error is { } error ? $"dotnet couldn't list everything: {error}" : null;
            await FindNewestAsync();
        }
        catch (OperationCanceledException)
        {
            // The tool was closed.
        }
        finally
        {
            IsBusy = false;
            Refresh();
        }
    }

    private void Show(IReadOnlyList<InstalledPackage> packages, Dictionary<string, PackageRowViewModel> before)
    {
        Tools.Clear();
        Templates.Clear();
        // A package that failed and is gone stays in the list, so it can be tried again.
        var gone = before.Values.Where(r => r.State == PackageState.Failed && !packages.Any(p => string.Equals(Key(p), Key(r.Package), StringComparison.OrdinalIgnoreCase)));
        foreach (var package in packages.Concat(gone.Select(r => r.Package)).OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase))
        {
            var row = new PackageRowViewModel(package, !_settings.Skipped.Contains(package.Id, StringComparer.OrdinalIgnoreCase), OnSelectionChanged);
            if (before.TryGetValue(Key(package), out var old))
            {
                // After an update the list is read again: what is installed decides, not what the command said.
                row.Latest = old.Latest;
                row.Detail = old.Detail;
                row.UpdatedFrom = old.UpdatedFrom;
                row.State = old.State is not (PackageState.Updating or PackageState.Updated) ? old.State
                    : package.Version != old.Package.Version || package.Version == old.Latest ? PackageState.Updated : PackageState.Failed;
            }

            (package.Kind == InstalledPackageKind.Tool ? Tools : Templates).Add(row);
        }

        OnPropertyChanged(nameof(HasTools));
        OnPropertyChanged(nameof(HasTemplates));
        Refresh();
    }

    private static string Key(InstalledPackage package) => $"{package.Kind}:{package.Id}";

    private async Task FindNewestAsync()
    {
        var rows = Rows.Where(r => r.Package.FromFeed).ToList();
        if (rows.Count > 0)
        {
            Title = "Checking for newer versions...";
        }

        var errors = await Task.WhenAll(rows.Select(async row =>
        {
            row.State = PackageState.Checking;
            var newest = await _updater.FindNewestAsync(row.Package, IncludePrerelease, _closedToken);
            row.Latest = newest.Version;
            row.Detail = newest.Version is not null ? null
                : newest.Found ? "Your feeds have it, but no stable version: tick Include previews."
                : newest.Errors.Count > 0 ? string.Join(Environment.NewLine, newest.Errors)
                : "None of your NuGet feeds has this package.";
            row.State = newest.Version is null ? PackageState.Unknown
                : newest.Version > row.Package.Version ? PackageState.Outdated : PackageState.UpToDate;
            return newest.Errors;
        }));

        var failed = errors.SelectMany(e => e).Distinct(StringComparer.Ordinal).ToList();
        if (failed.Count > 0)
        {
            var feeds = $"Some feeds didn't answer, so newer versions may be missing. {string.Join(" · ", failed.Take(3))}";
            Problem = Problem is null ? feeds : Problem + Environment.NewLine + feeds;
        }
    }

    [RelayCommand]
    private Task UpdateSelectedAsync() => UpdateAsync(ToUpdate().ToList());

    [RelayCommand]
    private Task UpdateOneAsync(PackageRowViewModel? row) => row is { CanUpdate: true } ? UpdateAsync([row]) : Task.CompletedTask;

    private async Task UpdateAsync(List<PackageRowViewModel> rows)
    {
        if (IsBusy || rows.Count == 0)
        {
            return;
        }

        IsBusy = true;
        IsUpdating = true;
        _stopRequested = false;
        var worked = 0;
        var failed = 0;
        try
        {
            foreach (var row in rows)
            {
                if (_stopRequested)
                {
                    break;
                }

                Title = $"Updating {row.Id} ({worked + failed + 1} of {rows.Count})...";
                if (await UpdateRowAsync(row))
                {
                    worked++;
                }
                else
                {
                    failed++;
                }
            }

            if (!_closedToken.IsCancellationRequested)
            {
                var installed = await _updater.ListAsync(_closedToken);
                if (installed.Error is null)
                {
                    Show(installed.Items, Rows.ToDictionary(r => Key(r.Package), StringComparer.OrdinalIgnoreCase));
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The tool was closed.
        }
        finally
        {
            IsUpdating = false;
            IsBusy = false;
            Refresh();
        }

        var left = rows.Count - worked - failed;
        var message = $"Updated {worked} of {rows.Count}." + (left > 0 ? $" Stopped with {left} to go." : string.Empty);
        if (failed > 0)
        {
            _host.Notifier.ShowError($"{message} {failed} failed: the output says why.");
        }
        else
        {
            _host.Notifier.ShowInfo(message);
        }
    }

    private async Task<bool> UpdateRowAsync(PackageRowViewModel row)
    {
        var latest = row.Latest!;
        row.State = PackageState.Updating;
        Write($"> dotnet {string.Join(' ', _updater.UpdateArguments(row.Package, latest))}", isCommand: true);

        var errors = new List<string>();
        var context = SynchronizationContext.Current;
        void OnLine(string line, bool isError)
        {
            if (isError && !string.IsNullOrWhiteSpace(line))
            {
                errors.Add(line.Trim());
            }

            if (context is null)
            {
                Write(line, isError: isError);
            }
            else
            {
                context.Post(_ => Write(line, isError: isError), null);
            }
        }

        var worked = await _updater.UpdateAsync(row.Package, latest, OnLine);
        if (!worked && OperatingSystem.IsWindows() && row.Package.Kind == InstalledPackageKind.Tool)
        {
            Write("If the tool is running, close it and try again: Windows doesn't replace files in use.");
        }

        row.Detail = worked ? null : errors.Count > 0 ? string.Join(Environment.NewLine, errors.Take(6)) : "dotnet said it failed: see the output.";
        row.UpdatedFrom = worked ? row.Installed : null;
        row.State = worked ? PackageState.Updated : PackageState.Failed;
        HubLog.Write(worked ? HubLogLevel.Information : HubLogLevel.Warning, PackageUpdatesSettings.ModuleId,
            $"{row.Id} {row.Installed} -> {latest}: {(worked ? "updated" : "failed")}");
        return worked;
    }

    /// <summary>The package being updated finishes: stopping dotnet halfway could leave a tool broken.</summary>
    [RelayCommand]
    private void Stop()
    {
        _stopRequested = true;
        Title = "Stopping after this one...";
    }

    [RelayCommand]
    private async Task CopyOutputAsync()
    {
        await _host.Clipboard.SetTextAsync(string.Join(Environment.NewLine, Output.Select(l => l.Text)));
        _host.Notifier.ShowInfo("Copied the output.");
    }

    [RelayCommand]
    private void ClearOutput()
    {
        Output.Clear();
        HasOutput = false;
    }

    private void Write(string text, bool isCommand = false, bool isError = false)
    {
        if (Output.Count >= MaxOutputLines)
        {
            Output.RemoveAt(0);
        }

        Output.Add(new UpdateOutputLine(text, isCommand, isError));
        HasOutput = true;
    }

    private void OnSelectionChanged(PackageRowViewModel row)
    {
        _settings.Skipped.RemoveAll(id => string.Equals(id, row.Id, StringComparison.OrdinalIgnoreCase));
        if (!row.IsSelected)
        {
            _settings.Skipped.Add(row.Id);
        }

        _settings.Save(_host.Settings);
        Refresh();
    }

    async partial void OnIncludePrereleaseChanged(bool value)
    {
        _settings.IncludePrerelease = value;
        _settings.Save(_host.Settings);
        await CheckCommand.ExecuteAsync(null);
    }

    private void Refresh()
    {
        var count = ToUpdate().Count();
        UpdateText = count == 0 ? "Update" : $"Update {count}";
        OnPropertyChanged(nameof(CanUpdateSelected));
        if (IsBusy)
        {
            return;
        }

        var outdated = Rows.Count(r => r.CanUpdate);
        Title = !Rows.Any() ? "No global tools or templates installed"
            : outdated == 1 ? "1 update available"
            : outdated > 1 ? $"{outdated} updates available"
            : Rows.Any(r => r.State == PackageState.Unknown) ? "No updates found"
            : "Everything is up to date";
    }

    /// <summary>Closing the app in the middle of an update could cut dotnet short.</summary>
    public async Task<bool> CanCloseAsync() => !IsUpdating
        || await _host.Dialogs.ConfirmAsync("Close while updating?",
            "dotnet is still updating a tool or template. The one in progress may finish on its own, and the rest won't be updated.",
            "Close anyway");

    public void Dispose()
    {
        _stopRequested = true;
        _closed.Cancel();
        _closed.Dispose();
        _updater.Dispose();
    }
}
