using DevToolsHub.Abstractions;
using DevToolsHub.Packages.Core.Services;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;

namespace DevToolsHub.Repos.UI;

/// <summary>The tools that look at every repository in the workspace folder.</summary>
public static class RepoToolModules
{
    public static IReadOnlyList<IToolModule> All { get; } = [new GitReposTool(), new PullRequestsTool(), new RepositoryCheckupTool(), new MassUpgradeTool(), new WhoUsesTool(), new PrCheckTool(), new SecretScanTool(), new ProjectInventoryTool(), new SolutionConvertTool(), new CentralPackagesTool(),
        new LaunchSettingsTool(), new GitIgnoreTool(), new EditorConfigTool(), new SettingsMatrixTool(), new TranslationsTool(), new StackTraceTool(), new BuildOutputTool(), new DependabotTool(),
        new DotnetUpgradeTool(), new FrameworkMigrationTool(), new NuGetConfigTool(), new AzurePipelinesTool(), new EndpointMapTool(), new InjectionCheckTool()];
}

public sealed class GitReposTool : IToolModule
{
    public string Id => "git-repos";

    public string Title => "Git repositories";

    public string Description => "Branches, changes, ahead and behind of every repository in the workspace; switch, pull, and see what each commit did";

    public ToolGroup Group => ToolGroup.Repositories;

    public string Icon => "GitRepos";

    public IReadOnlyList<string> Keywords { get; } = ["git", "repository", "repo", "branch", "pull", "fetch", "status", "changes", "commit", "history", "log", "diff"];

    public object CreateViewModel(IToolHost host) => new GitReposViewModel(host, new GitRepositories(new GitRunner()));
}

public sealed class PullRequestsTool : IToolModule
{
    public string Id => PullRequestsViewModel.ToolId;

    public string Title => "Pull requests";

    public string Description => "Approve and merge pull requests on GitHub, one or a hundred at a time: Dependabot's grouped by package, and the others with their diff";

    public ToolGroup Group => ToolGroup.GitHub;

    public string Icon => "PullRequests";

    public IReadOnlyList<string> Keywords { get; } =
        ["pull request", "pr", "github", "gh", "approve", "review", "merge", "squash", "dependabot", "bulk", "delete branch", "code review", "checks"];

    public object CreateViewModel(IToolHost host) => new PullRequestsViewModel(host, new GitHubCli(), new GitRunner());
}

public sealed class RepositoryCheckupTool : IToolModule
{
    public string Id => RepositoryCheckupViewModel.ToolId;

    public string Title => "Repository check-up";

    public string Description => "What needs a look in all your repositories on GitHub: security alerts, main branches that fail, no Dependabot, and merged branches to delete";

    public ToolGroup Group => ToolGroup.GitHub;

    public string Icon => "RepositoryCheckup";

    public IReadOnlyList<string> Keywords { get; } =
        ["github", "gh", "security", "alerts", "vulnerabilities", "vulnerable", "dependabot", "build", "failing", "ci", "pipeline", "delete branch", "merged branches", "stale", "health", "organization"];

    public object CreateViewModel(IToolHost host) => new RepositoryCheckupViewModel(host, new GitHubCli(), new GitRunner());
}

public sealed class MassUpgradeTool : IToolModule
{
    public string Id => MassUpgradeViewModel.ToolId;

    public string Title => "Upgrade all repositories";

    public string Description => "Moves the branches of every repository of an organization to a newer .NET: clones, upgrades, builds, tests and opens the pull requests";

    public ToolGroup Group => ToolGroup.GitHub;

    public string Icon => "MassUpgrade";

    public IReadOnlyList<string> Keywords { get; } =
        ["upgrade", "github", "gh", "bulk", "mass", "organization", "net11", "net12", "target framework", "global.json", "nuget", "pull request", "branches", "all repositories", "version"];

    public object CreateViewModel(IToolHost host) =>
        new MassUpgradeViewModel(host, new GitHubCli(), new GitRunner(), new DevToolsHub.DotnetEnv.Core.Services.DotnetCli(), new NuGetClient(credentialProvider: new AzureArtifactsCredentialProvider()));
}

public sealed class WhoUsesTool : IToolModule
{
    public string Id => WhoUsesViewModel.ToolId;

    public string Title => "Who uses a package";

    public string Description => "Which of your repositories on GitHub have a NuGet package, at which version and in which branches, and which ones still need the fix";

    public ToolGroup Group => ToolGroup.GitHub;

    public string Icon => "WhoUses";

    public IReadOnlyList<string> Keywords { get; } =
        ["package", "nuget", "github", "gh", "version", "vulnerability", "security", "cve", "advisory", "dependency", "transitive", "packages.lock.json", "packagereference", "central packages", "search", "organization"];

    public object CreateViewModel(IToolHost host) => new WhoUsesViewModel(host, new GitHubCli(), new NuGetClient(credentialProvider: new AzureArtifactsCredentialProvider()));
}

public sealed class PrCheckTool : IToolModule
{
    public string Id => "pr-check";

    public string Title => "Ready for a PR";

    public string Description => "Build, tests, formatting, vulnerable packages and forgotten secrets of a repository in one go, before you open the pull request";

    public ToolGroup Group => ToolGroup.Repositories;

    public string Icon => "PrCheck";

    public IReadOnlyList<string> Keywords { get; } =
        ["pull request", "pr", "check", "verify", "ci", "build", "test", "dotnet format", "vulnerable", "vulnerabilities", "secrets", "before commit"];

    public object CreateViewModel(IToolHost host) =>
        new PrCheckViewModel(host, new PrChecker(new GitRunner(), new DevToolsHub.DotnetEnv.Core.Services.DotnetCli()));
}

public sealed class SecretScanTool : IToolModule
{
    public string Id => "secret-scan";

    public string Title => "Forgotten secrets";

    public string Description => "Passwords, keys and tokens left in appsettings, web.config and .env files of your repositories";

    public ToolGroup Group => ToolGroup.Repositories;

    public string Icon => "SecretScan";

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

    public string Icon => "ProjectInventory";

    public IReadOnlyList<string> Keywords { get; } =
        ["tfm", "target framework", "net8", "upgrade", "end of support", "csproj", "inventory", "sdk", "references", "projects"];

    public object CreateViewModel(IToolHost host) => new ProjectInventoryViewModel(host, TimeProvider.System);
}

public sealed class SolutionConvertTool : IToolModule
{
    public string Id => "sln-to-slnx";

    public string Title => ".sln to .slnx";

    public string Description => "Every classic .sln in the workspace, converted to the XML .slnx with dotnet sln migrate";

    public ToolGroup Group => ToolGroup.Upgrade;

    public string Icon => "SolutionConvert";

    public IReadOnlyList<string> Keywords { get; } = ["sln", "slnx", "solution", "migrate", "convert", "visual studio", "xml"];

    public object CreateViewModel(IToolHost host) => new SolutionConvertViewModel(host, new DotnetSolutionMigrator());
}

public sealed class CentralPackagesTool : IToolModule
{
    public string Id => "central-packages";

    public string Title => "Central package versions";

    public string Description => "Move package versions to Directory.Packages.props and shared properties to Directory.Build.props, change the target framework, write global.json";

    public ToolGroup Group => ToolGroup.PackagesAndSdks;

    public string Icon => "CentralPackages";

    public IReadOnlyList<string> Keywords { get; } =
        ["central package management", "cpm", "directory.packages.props", "directory.build.props", "packageversion", "versions", "csproj", "nuget", "props",
         "target framework", "targetframework", "retarget", "upgrade", "net11", "global.json", "sdk"];

    public object CreateViewModel(IToolHost host) => new CentralPackagesViewModel(host, new DotnetCli());
}

public sealed class LaunchSettingsTool : IToolModule
{
    public string Id => "launch-settings";

    public string Title => "Launch settings";

    public string Description => "Profiles, URLs, environment and environment variables of each project's launchSettings.json";

    public ToolGroup Group => ToolGroup.Configuration;

    public string Icon => "LaunchSettings";

    public IReadOnlyList<string> Keywords { get; } =
        ["launchsettings", "launch settings", "profile", "environment variables", "aspnetcore_environment", "dotnet run", "iis express", "applicationurl", "env"];

    public object CreateViewModel(IToolHost host) => new LaunchSettingsViewModel(host);
}

public sealed class GitIgnoreTool : IToolModule
{
    public string Id => "gitignore";

    public string Title => ".gitignore";

    public string Description => "Create and edit the .gitignore of each repository, from dotnet new gitignore or ready blocks";

    public ToolGroup Group => ToolGroup.Repositories;

    public string Icon => "GitIgnore";

    public IReadOnlyList<string> Keywords { get; } =
        ["gitignore", "ignore", "git", "dotnet new gitignore", "visual studio", "bin", "obj", "untrack", "rm --cached"];

    public object CreateViewModel(IToolHost host) => new GitIgnoreViewModel(host, new GitRunner(), new DotnetCli());
}

public sealed class EditorConfigTool : IToolModule
{
    public string Id => "editorconfig";

    public string Title => ".editorconfig";

    public string Description => "Formatting, code style, naming and analyzer severities of .NET, with the values each rule takes and an example";

    public ToolGroup Group => ToolGroup.Configuration;

    public string Icon => "EditorConfig";

    public IReadOnlyList<string> Keywords { get; } =
        ["editorconfig", "code style", "formatting", "indent", "naming", "analyzers", "severity", "dotnet_diagnostic", "ide0055", "csharp_style", "dotnet format", "rules"];

    public object CreateViewModel(IToolHost host) => new EditorConfigViewModel(host, new DotnetCli());
}

public sealed class SettingsMatrixTool : IToolModule
{
    public string Id => "settings-matrix";

    public string Title => "Settings matrix";

    public string Description => "Every appsettings file of a project next to what its code reads and the Azure DevOps Library: what each environment lacks, and what nothing uses";

    public ToolGroup Group => ToolGroup.Configuration;

    public string Icon => "SettingsMatrix";

    public IReadOnlyList<string> Keywords { get; } = ["appsettings", "environment", "library", "variable group", "missing", "unused", "compare", "azure devops", "configuration", "matrix",
         "ioptions", "iconfiguration", "getconnectionstring", "production"];

    public object CreateViewModel(IToolHost host) => new SettingsMatrixViewModel(host);
}

public sealed class TranslationsTool : IToolModule
{
    public string Id => "translations";

    public string Title => "Translations";

    public string Description => "The .resx files of your projects with the languages side by side: what each one lacks, and placeholders that don't match";

    public ToolGroup Group => ToolGroup.Configuration;

    public string Icon => "Translations";

    public IReadOnlyList<string> Keywords { get; } =
        ["resx", "resources", "language", "culture", "localization", "localisation", "translate", "missing", "strings", "istringlocalizer", "i18n", "l10n", "satellite"];

    public object CreateViewModel(IToolHost host) => new TranslationsViewModel(host);
}

public sealed class StackTraceTool : IToolModule
{
    public string Id => "stack-trace";

    public string Title => "Stack trace";

    public string Description => "Paste a .NET exception: real method names without the async noise, and each line opens in your editor";

    public ToolGroup Group => ToolGroup.BuildAndDiagnose;

    public string Icon => "StackTrace";

    public IReadOnlyList<string> Keywords { get; } = ["exception", "stack trace", "stacktrace", "error", "async", "crash", "callstack"];

    public object CreateViewModel(IToolHost host) => new StackTraceViewModel(host);
}

public sealed class BuildOutputTool : IToolModule
{
    public string Id => "clean-output";

    public string Title => "Clean bin and obj";

    public string Description => "How much the bin and obj folders of the workspace take, and delete the ones you pick";

    public ToolGroup Group => ToolGroup.BuildAndDiagnose;

    public string Icon => "CleanOutput";

    public IReadOnlyList<string> Keywords { get; } = ["clean", "bin", "obj", "disk", "space", "delete", "build", "output"];

    public object CreateViewModel(IToolHost host) => new BuildOutputViewModel(host, new BuildOutput(new GitRunner()));
}

public sealed class DotnetUpgradeTool : IToolModule
{
    public string Id => "dotnet-upgrade";

    public string Title => ".NET upgrade";

    public string Description => "What to change to move a repository to a newer .NET, written for you, and the breaking changes that touch your code";

    public ToolGroup Group => ToolGroup.Upgrade;

    public string Icon => "DotnetUpgrade";

    public IReadOnlyList<string> Keywords { get; } =
        ["upgrade", "migrate", "net8", "net11", "target framework", "breaking changes", "end of support", "global.json", "dotnet-ef", "version"];

    public object CreateViewModel(IToolHost host) =>
        new DotnetUpgradeViewModel(host, new DotnetCli(), new NuGetClient(credentialProvider: new AzureArtifactsCredentialProvider()), TimeProvider.System);
}

public sealed class FrameworkMigrationTool : IToolModule
{
    public string Id => "framework-migration";

    public string Title => ".NET Framework migration";

    public string Description => "What keeps a .NET Framework solution from modern .NET, project by project, and which one to move first";

    public ToolGroup Group => ToolGroup.Upgrade;

    public string Icon => "FrameworkMigration";

    public IReadOnlyList<string> Keywords { get; } =
        ["migrate", "migration", "port", "porting", "net48", "net472", "legacy", "system.web", "web forms", "webforms", "wcf", "asmx", "packages.config", "web.config", "mvc 5", "modernize"];

    public object CreateViewModel(IToolHost host) => new FrameworkMigrationViewModel(host);
}

public sealed class NuGetConfigTool : IToolModule
{
    public string Id => "nuget-config";

    public string Title => "nuget.config";

    public string Description => "Package sources of each repository, which packages may come from each one, and how long new versions wait";

    public ToolGroup Group => ToolGroup.PackagesAndSdks;

    public string Icon => "NuGetConfig";

    public IReadOnlyList<string> Keywords { get; } =
        ["nuget.config", "nuget", "feed", "source", "package source mapping", "packagesourcemapping", "dependency confusion", "supply chain", "azure artifacts", "minpublishagehours", "security"];

    public object CreateViewModel(IToolHost host) => new NuGetConfigViewModel(host);
}

public sealed class AzurePipelinesTool : IToolModule
{
    public string Id => "azure-pipelines";

    public string Title => "Azure Pipelines";

    public string Description => "Create an azure-pipelines.yml for build, tests and deployment, and read what the ones you have do";

    public ToolGroup Group => ToolGroup.BuildAndDiagnose;

    public string Icon => "AzurePipelines";

    public IReadOnlyList<string> Keywords { get; } =
        ["azure-pipelines.yml", "azure devops", "pipeline", "yaml", "ci", "cd", "build", "deploy", "library", "variable group", "iis", "windows service", "app service"];

    public object CreateViewModel(IToolHost host) => new AzurePipelinesViewModel(host);
}

public sealed class DependabotTool : IToolModule
{
    public string Id => "dependabot";

    public string Title => "Dependabot";

    public string Description => "Create and edit the dependabot.yml of each repository with plain options, and see on a calendar when it runs";

    public ToolGroup Group => ToolGroup.Repositories;

    public string Icon => "Dependabot";

    public IReadOnlyList<string> Keywords { get; } =
        ["dependabot", "dependabot.yml", "github", "update packages", "nuget", "github actions", "schedule", "calendar", "pull requests", "yaml"];

    public object CreateViewModel(IToolHost host) => new DependabotViewModel(host, new GitRunner(), TimeProvider.System);
}

public sealed class EndpointMapTool : IToolModule
{
    public string Id => "endpoint-map";

    public string Title => "Endpoint map";

    public string Description => "Every route and page of your ASP.NET Core and Blazor apps, and the ones with no authorization defined";

    public ToolGroup Group => ToolGroup.HttpAndApis;

    public string Icon => "EndpointMap";

    public IReadOnlyList<string> Keywords { get; } =
        ["endpoints", "routes", "routing", "authorize", "authorization", "allowanonymous", "requireauthorization", "minimal api", "controller", "blazor", "razor pages", "signalr", "security", "asp.net core"];

    public object CreateViewModel(IToolHost host) => new EndpointMapViewModel(host, new GitRunner());
}

public sealed class InjectionCheckTool : IToolModule
{
    public string Id => "dependency-injection";

    public string Title => "Dependency injection";

    public string Description => "Services nobody registered and scoped services kept by singletons, before they fail while the app runs";

    public ToolGroup Group => ToolGroup.BuildAndDiagnose;

    public string Icon => "DependencyInjection";

    public IReadOnlyList<string> Keywords { get; } =
        ["dependency injection", "di", "ioc", "services", "addscoped", "addsingleton", "addtransient", "lifetime", "captive dependency", "scoped", "singleton", "unable to resolve service", "hosted service", "worker", "windows service"];

    public object CreateViewModel(IToolHost host) => new InjectionCheckViewModel(host);
}
