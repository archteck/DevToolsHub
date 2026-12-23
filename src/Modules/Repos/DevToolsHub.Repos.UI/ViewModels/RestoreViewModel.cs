using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>
/// Offered after a tool wrote versions or sources: runs dotnet restore on the repository, and shows what it says.
/// Never runs by itself.
/// </summary>
public sealed partial class RestoreViewModel(IToolHost host, PackageRestore restore) : ObservableObject, IDisposable
{
    private const int MaxProblems = 5;

    private string? _repository;
    private CancellationTokenSource? _run;

    [ObservableProperty]
    private bool _isOffered;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanRestore))]
    private bool _isRunning;

    [ObservableProperty]
    private string _text = string.Empty;

    [ObservableProperty]
    private bool _isProblem;

    /// <summary>What dotnet wrote, when it failed.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasOutput))]
    private string _output = string.Empty;

    public bool HasOutput => Output.Length > 0;

    public bool CanRestore => !IsRunning;

    /// <summary>The files of this repository were just written.</summary>
    public void Offer(string repository, string written)
    {
        Close();
        _repository = repository;
        Text = $"{written} Restore the packages to check that it works.";
        IsOffered = true;
    }

    /// <summary>Nothing to check any more: the files went back, or the user closed it.</summary>
    [RelayCommand]
    public void Close()
    {
        _run?.Cancel();
        _repository = null;
        IsOffered = false;
        IsProblem = false;
        Output = string.Empty;
    }

    [RelayCommand]
    private void Stop() => _run?.Cancel();

    [RelayCommand]
    private async Task RestoreAsync()
    {
        if (_repository is not { } repository || IsRunning)
        {
            return;
        }

        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(repository));
        using var run = new CancellationTokenSource();
        _run = run;
        IsRunning = true;
        IsProblem = false;
        Output = string.Empty;
        Text = $"Restoring {name}...";
        try
        {
            var result = await restore.RunAsync(repository, cancellationToken: run.Token).ConfigureAwait(true);
            if (_repository != repository)
            {
                return;
            }

            IsProblem = !result.Success;
            Text = result.Success ? $"{name} restores: its packages were found."
                : $"{name} doesn't restore.{Environment.NewLine}{string.Join(Environment.NewLine, result.Problems.Take(MaxProblems))}"
                  + (result.Problems.Count > MaxProblems ? $"{Environment.NewLine}and {result.Problems.Count - MaxProblems} more." : string.Empty);
            Output = result.Success ? string.Empty : result.Output;
            if (result.Success)
            {
                host.Notifier.ShowInfo(Text);
            }
            else
            {
                host.Notifier.ShowError($"{name} doesn't restore. Undo puts the files back.");
            }
        }
        catch (OperationCanceledException)
        {
            if (_repository == repository)
            {
                Text = "Stopped before the restore ended.";
            }
        }
        finally
        {
            if (_run == run)
            {
                _run = null;
            }

            IsRunning = false;
        }
    }

    public void Dispose() => _run?.Cancel();
}
