using DevToolsHub.DotnetEnv.Core.Models;
using DevToolsHub.Packages.Core.Models;
using DevToolsHub.Packages.Core.Services;

namespace DevToolsHub.DotnetEnv.Core.Services;

/// <summary>What is installed, or why it couldn't be read.</summary>
public sealed record InstalledPackages(IReadOnlyList<InstalledPackage> Items, string? Error);

/// <summary>The newest version the feeds have (null: no feed has the package) and the feeds that didn't answer.</summary>
public sealed record NewestVersion(NuGetVersion? Version, IReadOnlyList<string> Errors)
{
    /// <summary>True when a feed has the package, whichever its versions.</summary>
    public bool Found { get; init; }
}

/// <summary>
/// Global tools and <c>dotnet new</c> templates of this user: lists them and updates them with the <c>dotnet</c>
/// CLI, one package and one exact version at a time. The newest versions come from the feeds of NuGet.Config.
/// Everything runs in the user's folder, so no repository's nuget.config or global.json changes the answer.
/// </summary>
public sealed class PackageUpdater(IDotnetCli cli, IPackageSource feeds, NuGetConfigReader? config = null, string? folder = null,
    string? templateFolder = null) : IDisposable
{
    private static readonly TimeSpan s_updateTimeout = TimeSpan.FromMinutes(10);
    private readonly NuGetConfigReader _config = config ?? new NuGetConfigReader();
    private readonly string _folder = folder ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private readonly string _templateFolder = templateFolder ?? TemplateBackup.DefaultFolder();
    private int _sdkMajor;

    public async Task<InstalledPackages> ListAsync(CancellationToken ct = default)
    {
        try
        {
            var version = await cli.RunAsync(_folder, ["--version"], ct).ConfigureAwait(false);
            _sdkMajor = version.Succeeded && DotnetVersion.TryParse(version.Output, out var sdk) ? sdk.Major : 0;
            if (_sdkMajor == 0)
            {
                return new InstalledPackages([], version.Message.Length > 0 ? version.Message : "No .NET SDK found.");
            }

            var tools = await cli.RunAsync(_folder, ["tool", "list", "--global"], ct).ConfigureAwait(false);
            var templates = await cli.RunAsync(_folder, ["new", "uninstall"], ct).ConfigureAwait(false);
            return new InstalledPackages(
                [
                    .. tools.Succeeded ? InstalledPackageParser.ParseTools(tools.Output) : [],
                    .. templates.Succeeded ? InstalledPackageParser.ParseTemplates(templates.Output) : [],
                ],
                !tools.Succeeded ? tools.Message : !templates.Succeeded ? templates.Message : null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new InstalledPackages([], "dotnet took too long to answer.");
        }
    }

    /// <summary>Asks the feeds again the next time, and reads NuGet.Config again.</summary>
    public void Forget()
    {
        feeds.ClearCache();
        _config.ClearCache();
    }

    public async Task<NewestVersion> FindNewestAsync(InstalledPackage package, bool includePrerelease, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        var sources = await Task.Run(() => _config.ForDirectory(_folder).For(package.Id), ct).ConfigureAwait(false);
        var lookup = await feeds.GetPackageAsync(package.Id, sources, ct).ConfigureAwait(false);
        return new NewestVersion(
            lookup.Info is null ? null : VersionPicker.Newest(lookup.Info, includePrerelease, package.Version.IsPrerelease),
            lookup.Errors) { Found = lookup.Info is not null };
    }

    /// <summary>The arguments that take the package to exactly that version.</summary>
    public IReadOnlyList<string> UpdateArguments(InstalledPackage package, NuGetVersion version)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(version);
        return package.Kind == InstalledPackageKind.Tool
            ? ["tool", "update", "--global", package.Id, "--version", version.ToString()]
            // "::" is deprecated since the .NET 10 SDK, and older ones don't all know "@".
            : ["new", "install", package.Id + (_sdkMajor >= 10 ? "@" : "::") + version];
    }

    /// <summary>
    /// True when dotnet says it worked. Not cancellable: stopping it halfway could leave a tool broken. A failed update
    /// leaves what was there: dotnet does that for tools, and <see cref="TemplateBackup"/> for templates.
    /// </summary>
    public async Task<bool> UpdateAsync(InstalledPackage package, NuGetVersion version, Action<string, bool> onLine)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(onLine);
        var isTemplate = package.Kind == InstalledPackageKind.Template;
        var backup = isTemplate ? await Task.Run(() => TemplateBackup.Take(_templateFolder, package.Id)).ConfigureAwait(false) : null;
        if (await cli.StreamAsync(_folder, UpdateArguments(package, version), s_updateTimeout, onLine).ConfigureAwait(false) == 0)
        {
            return true;
        }

        if (isTemplate && await IsTemplateMissingAsync(package.Id).ConfigureAwait(false))
        {
            var restored = backup?.Restore() == true && !await IsTemplateMissingAsync(package.Id).ConfigureAwait(false);
            onLine(restored
                ? $"dotnet had removed {package.Id} {package.Version} before the new version failed: put back."
                : $"dotnet removed {package.Id} {package.Version} before the new version failed. To get it back: dotnet {string.Join(' ', UpdateArguments(package, package.Version))}",
                !restored);
        }

        return false;
    }

    private async Task<bool> IsTemplateMissingAsync(string id)
    {
        try
        {
            var list = await cli.RunAsync(_folder, ["new", "uninstall"]).ConfigureAwait(false);
            return list.Succeeded && !InstalledPackageParser.ParseTemplates(list.Output).Any(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    public void Dispose() => (feeds as IDisposable)?.Dispose();
}
