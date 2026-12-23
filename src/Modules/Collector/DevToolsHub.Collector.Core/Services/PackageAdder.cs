namespace DevToolsHub.Collector.Core.Services;

public interface IPackageAdder
{
    /// <summary>Adds the newest stable version of a package to a project. Null when it worked, else why not.</summary>
    Task<string?> AddAsync(string projectPath, string packageId, CancellationToken cancellationToken = default);
}

/// <summary>
/// <c>dotnet add package</c>: picks the version from the project's feeds, writes it in Directory.Packages.props when the
/// repository has central versions, and leaves the files as they were when the package doesn't restore.
/// </summary>
public sealed class DotnetPackageAdder : IPackageAdder
{
    public async Task<string?> AddAsync(string projectPath, string packageId, CancellationToken cancellationToken = default)
    {
        var result = await ReportGeneratorService.RunProcessAsync("dotnet", ["add", projectPath, "package", packageId], cancellationToken,
            Path.GetDirectoryName(projectPath)).ConfigureAwait(false);
        return result.ExitCode == 0 ? null : ReportGeneratorService.GetFailureDetails(result).Trim();
    }
}
