using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;

namespace DevToolsHub.Repos.UI;

/// <summary>The tools that look at every repository in the workspace folder.</summary>
public static class RepoToolModules
{
    public static IReadOnlyList<IToolModule> All { get; } = [new GitReposTool(), new SecretScanTool(), new ProjectInventoryTool(), new SolutionConvertTool(), new CentralPackagesTool()];
}

public sealed class GitReposTool : IToolModule
{
    public string Id => "git-repos";

    public string Title => "Git repositories";

    public string Description => "Branch, uncommitted changes, ahead and behind of every repository in the workspace, and pull them all";

    public ToolGroup Group => ToolGroup.Repositories;

    public string Badge => "GIT";

    public IReadOnlyList<string> Keywords { get; } = ["git", "repository", "repo", "branch", "pull", "fetch", "status", "changes", "commit"];

    public object CreateViewModel(IToolHost host) => new GitReposViewModel(host, new GitRepositories(new GitRunner()));
}

public sealed class SecretScanTool : IToolModule
{
    public string Id => "secret-scan";

    public string Title => "Forgotten secrets";

    public string Description => "Passwords, keys and tokens left in appsettings, web.config and .env files of your repositories";

    public ToolGroup Group => ToolGroup.Repositories;

    public string Badge => "PWD";

    public IReadOnlyList<string> Keywords { get; } =
        ["secret", "password", "connection string", "key", "token", "leak", "scan", "appsettings", "web.config", "security"];

    public object CreateViewModel(IToolHost host) => new SecretScanViewModel(host, new TrackedFiles(new GitRunner()));
}

public sealed class ProjectInventoryTool : IToolModule
{
    public string Id => "project-inventory";

    public string Title => "Project inventory";

    public string Description => "Every project in the workspace: target framework and its support, SDK, references and packages";

    public ToolGroup Group => ToolGroup.Repositories;

    public string Badge => "INV";

    public IReadOnlyList<string> Keywords { get; } =
        ["tfm", "target framework", "net8", "upgrade", "end of support", "csproj", "inventory", "sdk", "references", "projects"];

    public object CreateViewModel(IToolHost host) => new ProjectInventoryViewModel(host, TimeProvider.System);
}

public sealed class SolutionConvertTool : IToolModule
{
    public string Id => "sln-to-slnx";

    public string Title => ".sln to .slnx";

    public string Description => "Every classic .sln in the workspace, converted to the XML .slnx with dotnet sln migrate";

    public ToolGroup Group => ToolGroup.DotnetProject;

    public string Badge => "SLN";

    public IReadOnlyList<string> Keywords { get; } = ["sln", "slnx", "solution", "migrate", "convert", "visual studio", "xml"];

    public object CreateViewModel(IToolHost host) => new SolutionConvertViewModel(host, new DotnetSolutionMigrator());
}

public sealed class CentralPackagesTool : IToolModule
{
    public string Id => "central-packages";

    public string Title => "Central package versions";

    public string Description => "Move package versions to Directory.Packages.props and shared properties to Directory.Build.props";

    public ToolGroup Group => ToolGroup.DotnetProject;

    public string Badge => "CPM";

    public IReadOnlyList<string> Keywords { get; } =
        ["central package management", "cpm", "directory.packages.props", "directory.build.props", "packageversion", "versions", "csproj", "nuget", "props"];

    public object CreateViewModel(IToolHost host) => new CentralPackagesViewModel(host);
}
