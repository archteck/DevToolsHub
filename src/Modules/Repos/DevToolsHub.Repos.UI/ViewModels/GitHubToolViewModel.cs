using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>Whose repositories to show.</summary>
/// <param name="Login">Null for everyone's.</param>
public sealed record OwnerChoice(string? Login, string Text)
{
    public static OwnerChoice Everyone { get; } = new(null, "Every owner");

    public override string ToString() => Text;

    /// <summary>The owners of the repositories (one for each thing listed, so they count), the user first.</summary>
    public static IReadOnlyList<OwnerChoice> Of(IReadOnlyList<string> repositories, string login)
    {
        ArgumentNullException.ThrowIfNull(repositories);
        var owners = repositories.GroupBy(OwnerOf, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => IsMe(g.Key)).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
        return [Everyone with { Text = repositories.Count > 0 ? $"Every owner ({repositories.Count})" : "Every owner" }, .. owners.Select(g => new OwnerChoice(g.Key, $"{g.Key}{(IsMe(g.Key) ? ", yours" : string.Empty)} ({g.Count()})"))];

        bool IsMe(string owner) => string.Equals(owner, login, StringComparison.OrdinalIgnoreCase);
    }

    public bool Has(string repository) => Login is null || string.Equals(OwnerOf(repository), Login, StringComparison.OrdinalIgnoreCase);

    private static string OwnerOf(string repository) => repository.Split('/')[0];
}

/// <summary>What the tools of the GitHub group share: gh has to be there and signed in, and its pages open in the browser.</summary>
public abstract partial class GitHubToolViewModel(IToolHost host) : ObservableObject
{
    protected IToolHost Host { get; } = host ?? throw new ArgumentNullException(nameof(host));

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(NeedsSetup), nameof(SetupText), nameof(SetupTitle), nameof(SetupCommand))]
    private GitHubProblemKind? _setup;

    /// <summary>gh has to be installed or signed in first.</summary>
    public bool NeedsSetup => Setup is not null;

    public string SetupTitle => Setup == GitHubProblemKind.NotInstalled ? "Install the GitHub CLI" : "Sign in to GitHub";

    public string SetupCommand => Setup == GitHubProblemKind.NotInstalled ? InstallCommand : "gh auth login";

    private static string InstallCommand => OperatingSystem.IsWindows() ? "winget install --id GitHub.cli" : OperatingSystem.IsMacOS() ? "brew install gh" : "sudo apt install gh";

    public string SetupText => Setup == GitHubProblemKind.NotInstalled
        ? "This tool works through gh, GitHub's own command line. It isn't on this computer, or isn't on PATH. Install it, sign in with gh auth login, and open the app again."
        : "gh is installed but not signed in. Run this in a terminal and follow its steps: the app uses that login and never sees your token.";

    /// <summary>What the user has to do about gh before anything works, or null.</summary>
    protected static GitHubProblemKind? SetupFor(GitHubProblem? problem) =>
        problem is { Kind: GitHubProblemKind.NotInstalled or GitHubProblemKind.NotSignedIn } ? problem.Kind : null;

    public abstract Task LoadAsync();

    [RelayCommand]
    private Task CheckSetupAsync() => LoadAsync();

    [RelayCommand]
    private Task OpenSetupAsync() => OpenAsync("https://cli.github.com");

    [RelayCommand]
    private async Task CopySetupAsync()
    {
        await Host.Clipboard.SetTextAsync(SetupCommand).ConfigureAwait(true);
        Host.Notifier.ShowInfo($"Copied {SetupCommand}");
    }

    protected async Task OpenAsync(string? url)
    {
        // The address of a check comes from whoever reported it: only web pages open.
        if (url?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) == true && !await Host.Dialogs.OpenInSystemAsync(url).ConfigureAwait(true))
        {
            Host.Notifier.ShowError($"Couldn't open {url}");
        }
    }

    protected static CancellationToken Restart(ref CancellationTokenSource? source)
    {
        source?.Cancel();
        source?.Dispose();
        source = new CancellationTokenSource();
        return source.Token;
    }
}
