namespace DevToolsHub.DotnetEnv.Core.Models;

public enum ComponentKind
{
    Sdk,
    Runtime,
}

/// <summary>An SDK or runtime picked for removal.</summary>
public sealed record RemovalTarget(ComponentKind Kind, string Name, DotnetVersion Version, string BasePath)
{
    public string Directory => Path.Combine(BasePath, Version.ToString());

    public string Label => Kind == ComponentKind.Sdk ? $".NET SDK {Version}" : $"{Name} {Version}";

    public static RemovalTarget From(InstalledSdk sdk)
    {
        ArgumentNullException.ThrowIfNull(sdk);
        return new RemovalTarget(ComponentKind.Sdk, "Microsoft.NET.Sdk", sdk.Version, sdk.BasePath);
    }

    public static RemovalTarget From(InstalledRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        return new RemovalTarget(ComponentKind.Runtime, runtime.Name, runtime.Version, runtime.BasePath);
    }
}

/// <summary>
/// How one target goes away: the app deletes its folder itself, starts the uninstaller Windows has for it, or
/// the user runs <see cref="Command"/> (a package manager owns it, or the folder needs admin rights).
/// When none of these works, only <see cref="Note"/> is set.
/// </summary>
public sealed record RemovalStep(
    RemovalTarget Target,
    bool CanDeleteDirectly,
    string? Command,
    string Note,
    Uninstaller? Uninstaller = null)
{
    public string ActionText => CanDeleteDirectly ? "The app deletes"
        : Uninstaller is not null ? "Windows uninstaller"
        : Command is not null ? "Run yourself"
        : "Can't remove from here";

    public bool HasCommand => !string.IsNullOrEmpty(Command);

    public bool HasUninstaller => Uninstaller is not null;
}

public sealed record RemovalPlan(IReadOnlyList<RemovalStep> Steps, IReadOnlyList<string> Warnings)
{
    public IEnumerable<RemovalStep> DirectSteps => Steps.Where(s => s.CanDeleteDirectly);

    public IEnumerable<RemovalStep> ManualSteps => Steps.Where(s => !s.CanDeleteDirectly);

    public IEnumerable<RemovalStep> UninstallerSteps => Steps.Where(s => s.Uninstaller is not null);

    public int DirectCount => Steps.Count(s => s.CanDeleteDirectly);

    public bool HasDirectSteps => DirectCount > 0;

    public bool HasWarnings => Warnings.Count > 0;

    public bool HasManualScript => ManualScript.Length > 0;

    /// <summary>All the commands to run by hand, one per line, ready to paste in a terminal.</summary>
    public string ManualScript => string.Join(Environment.NewLine,
        ManualSteps.Select(s => s.Command).Where(c => !string.IsNullOrEmpty(c)).Distinct(StringComparer.Ordinal));
}
