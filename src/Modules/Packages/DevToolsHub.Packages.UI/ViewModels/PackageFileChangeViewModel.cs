using DevToolsHub.Packages.Core.Services;

namespace DevToolsHub.Packages.UI.ViewModels;

/// <summary>A project file that an update changes, or changed.</summary>
public sealed class PackageFileChangeViewModel(VersionFileChange change, string name)
{
    public string Path => change.Path;

    public string Name { get; } = name;

    public string FileName => System.IO.Path.GetFileName(Path);

    public string Folder => System.IO.Path.GetDirectoryName(Name) ?? string.Empty;

    public string Before => change.Before;

    public string After => change.After;
}
