using CommunityToolkit.Mvvm.ComponentModel;
using DevToolsHub.Secrets.Core.Models;

namespace DevToolsHub.Secrets.UI.ViewModels;

/// <summary>
/// An entry in the left list: a scanned project, or a secrets store under the user secrets folder that no scanned
/// project uses.
/// </summary>
public sealed partial class StoreItemViewModel : ViewModelBase
{
    public StoreItemViewModel(SecretsProject? project, string? userSecretsId, string? secretsPath, string? root)
    {
        Project = project;
        UserSecretsId = userSecretsId;
        SecretsPath = secretsPath;
        Title = project?.Name ?? userSecretsId ?? "?";
        Subtitle = project is null
            ? "No scanned project uses this store"
            : root is null ? project.ProjectPath : Path.GetRelativePath(root, project.ProjectPath);
    }

    public SecretsProject? Project { get; }

    public string? UserSecretsId { get; }

    /// <summary>Path of the store's secrets.json; null when the project has no usable UserSecretsId.</summary>
    public string? SecretsPath { get; }

    public string Title { get; }

    public string Subtitle { get; }

    /// <summary>What shows under the name: the folder, since the project file has the name shown above.</summary>
    public string Folder => Project is not null && Path.GetDirectoryName(Subtitle) is { Length: > 0 } folder ? folder : Subtitle;

    public bool IsOrphan => Project is null;

    public bool CanHoldSecrets => SecretsPath is not null;

    /// <summary>Shows the "Other stores" header above the first store that no project uses.</summary>
    [ObservableProperty] private bool _isFirstOrphan;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CountText), nameof(HasSecrets))]
    private int _secretCount;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CountText))]
    private bool _fileExists;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CountText))]
    private string? _fileProblem;

    /// <summary>Other scanned projects with the same UserSecretsId: they all read the same secrets.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SharedText))]
    private int _sharedWith;

    public bool HasSecrets => SecretCount > 0;

    public string CountText =>
        Project is { Problem: { } problem } ? problem
        : !CanHoldSecrets ? "No UserSecretsId"
        : FileProblem is not null ? "secrets.json can't be read"
        : !FileExists ? "No secrets yet"
        : SecretCount == 1 ? "1 secret" : $"{SecretCount} secrets";

    public string SharedText => SharedWith == 0 ? string.Empty
        : SharedWith == 1 ? "Shared with 1 other project" : $"Shared with {SharedWith} other projects";

    public bool Matches(string? filter) =>
        string.IsNullOrWhiteSpace(filter)
        || Title.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase)
        || Subtitle.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase)
        || (UserSecretsId?.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase) ?? false);
}
