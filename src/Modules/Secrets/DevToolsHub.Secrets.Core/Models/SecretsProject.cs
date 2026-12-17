namespace DevToolsHub.Secrets.Core.Models;

/// <summary>A project file found by a scan, with the UserSecretsId it uses (if any).</summary>
/// <param name="ProjectPath">Full path of the .csproj, .fsproj or .vbproj.</param>
/// <param name="UserSecretsId">The id, or null when the project has none.</param>
/// <param name="IdSourcePath">The file the id comes from: the project file or a Directory.Build.props.</param>
/// <param name="Problem">Why the id can't be used, e.g. it is an MSBuild expression.</param>
public sealed record SecretsProject(string ProjectPath, string? UserSecretsId, string? IdSourcePath, string? Problem = null)
{
    public string Name => Path.GetFileNameWithoutExtension(ProjectPath);

    public bool HasUsableId => UserSecretsId is not null && Problem is null;

    public bool IdFromProps => IdSourcePath is not null &&
                               !string.Equals(IdSourcePath, ProjectPath, StringComparison.OrdinalIgnoreCase);
}
