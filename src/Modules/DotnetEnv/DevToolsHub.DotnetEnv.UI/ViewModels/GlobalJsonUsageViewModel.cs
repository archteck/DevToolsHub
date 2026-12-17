using DevToolsHub.DotnetEnv.Core.Models;

namespace DevToolsHub.DotnetEnv.UI.ViewModels;

/// <summary>One global.json found by a scan, and what it resolves to.</summary>
public sealed class GlobalJsonUsageViewModel(GlobalJsonFile file, SdkResolution resolution, string root)
{
    public GlobalJsonFile File { get; } = file;

    public SdkResolution Resolution { get; } = resolution;

    /// <summary>Path shown in the list, relative to the scanned folder.</summary>
    public string DisplayPath { get; } = Path.GetRelativePath(root, file.FilePath);

    public string Requested => File.VersionText is null
        ? "any (newest)"
        : $"{File.VersionText} · {Resolution.Policy}";

    public string Resolved => Resolution.Selected?.ToString() ?? "missing";

    public bool Succeeded => Resolution.Succeeded;

    public string Details => Resolution.Warnings.Count == 0
        ? Resolution.Explanation
        : Resolution.Explanation + Environment.NewLine + string.Join(Environment.NewLine, Resolution.Warnings);
}
