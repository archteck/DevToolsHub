using System.Globalization;
using System.Text;

namespace DevToolsHub.Repos.Core;

/// <summary>How the test projects of a repository collect coverage: it changes what dotnet test is told.</summary>
public enum CoverageKind
{
    None,

    /// <summary>Microsoft.NET.Test.Sdk's own collector (VSTest).</summary>
    CodeCoverage,

    /// <summary>coverlet.collector (VSTest).</summary>
    Coverlet,

    /// <summary>Microsoft.Testing.Extensions.CodeCoverage (Microsoft.Testing.Platform).</summary>
    PlatformCodeCoverage,

    /// <summary>coverlet.MTP (Microsoft.Testing.Platform).</summary>
    PlatformCoverlet,
}

/// <summary>A project that can be published: its path in the repository and the appsettings files it ships.</summary>
public sealed record PublishableProject(string Name, string RelativePath, bool IsWeb, IReadOnlyList<string> AppSettingsFiles);

/// <summary>What a repository has, to start a pipeline from.</summary>
public sealed record PipelineRepository(
    string Root,
    IReadOnlyList<string> BuildTargets,
    IReadOnlyList<PublishableProject> Publishable,
    IReadOnlyList<string> PipelineFiles,
    bool HasTests,
    CoverageKind Coverage,
    string? GlobalJsonSdk,
    string? SdkVersion,
    bool HasLockFile,
    bool HasPrivateFeed,
    bool NeedsWindows,
    IReadOnlyList<string> Warnings);

public enum DeployTarget
{
    /// <summary>A step that only says where the deployment goes: to fill in by hand.</summary>
    Placeholder,
    IisWebsite,
    WindowsService,
    AzureAppService,
    AzureAppServiceLinux,
}

/// <summary>An environment to deploy to, one stage each, in order.</summary>
public sealed record PipelineEnvironment(string Name)
{
    /// <summary>The Library variable group of the environment; empty for none.</summary>
    public string VariableGroup { get; init; } = string.Empty;

    /// <summary>Only runs of this branch deploy here; empty for every branch the pipeline runs on.</summary>
    public string Branch { get; init; } = string.Empty;

    public DeployTarget Target { get; init; }

    /// <summary>The IIS website, the Windows service or the App Service, by name.</summary>
    public string TargetName { get; init; } = string.Empty;

    /// <summary>The folder of a Windows service on the server.</summary>
    public string Folder { get; init; } = string.Empty;

    /// <summary>The Azure Resource Manager service connection, for App Service.</summary>
    public string ServiceConnection { get; init; } = string.Empty;

    /// <summary>Fill the values of appsettings.json from the variables of the same name (A.B.C).</summary>
    public bool FillAppSettings { get; init; }
}

public sealed record PipelineOptions
{
    /// <summary>The solution or project dotnet builds, relative to the repository.</summary>
    public string BuildTarget { get; init; } = string.Empty;

    /// <summary>A Microsoft-hosted image (ubuntu-latest), or the name of a pool of your own.</summary>
    public string Agent { get; init; } = "ubuntu-latest";

    public bool AgentIsPool { get; init; }

    /// <summary>Branches a push starts the pipeline on; none turns the push trigger off.</summary>
    public IReadOnlyList<string> Branches { get; init; } = ["main"];

    public bool IgnoreDocs { get; init; }

    public bool PullRequests { get; init; }

    /// <summary>Take the SDK global.json asks for; otherwise <see cref="SdkVersion"/>.</summary>
    public bool SdkFromGlobalJson { get; init; }

    public string SdkVersion { get; init; } = "11.x";

    public string Configuration { get; init; } = "Release";

    public bool SignInToFeeds { get; init; }

    public bool CachePackages { get; init; }

    public bool Test { get; init; }

    public CoverageKind Coverage { get; init; }

    /// <summary>The project to publish, relative to the repository; empty publishes nothing.</summary>
    public string PublishProject { get; init; } = string.Empty;

    public IReadOnlyList<string> AppSettingsFiles { get; init; } = [];

    /// <summary>Library variable groups the build itself needs.</summary>
    public IReadOnlyList<string> VariableGroups { get; init; } = [];

    public IReadOnlyList<PipelineEnvironment> Environments { get; init; } = [];
}

/// <summary>
/// Writes an azure-pipelines.yml for a .NET repository: restore, build, tests with results and coverage,
/// a published zip, and one deployment stage per environment with its Library variable group.
/// </summary>
public static class AzurePipelines
{
    public const string FileName = "azure-pipelines.yml";

    /// <summary>The Microsoft-hosted images to offer.</summary>
    public static IReadOnlyList<string> HostedImages { get; } = ["ubuntu-latest", "windows-latest", "windows-2022", "macOS-latest"];

    public static PipelineRepository Analyse(string root, CancellationToken cancellationToken = default)
    {
        root = Path.GetFullPath(root);
        var warnings = new List<string>();
        var projects = ProjectInventory.Scan(root, cancellationToken);
        var sdkStyle = projects.Where(p => p.SdkStyle).ToList();
        foreach (var old in projects.Where(p => !p.SdkStyle && p.Error is null))
        {
            warnings.Add($"{old.Name} is an old-style project: dotnet build can't build it, it needs the VSBuild task on a Windows agent.");
        }

        var solutions = FolderWalker.Files(root, n => n.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".sln", StringComparison.OrdinalIgnoreCase), 4, cancellationToken)
            .OrderBy(p => p.Count(c => c == Path.DirectorySeparatorChar))
            .ThenByDescending(p => p.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
            .Select(p => FolderWalker.Relative(root, p));
        var tests = sdkStyle.Where(p => p.IsTestProject).ToList();
        var globalJson = Path.Combine(root, "global.json");
        var sdk = CentralPackages.ReadGlobalJson(File.Exists(globalJson) ? File.ReadAllText(globalJson) : null);
        var highest = sdkStyle.SelectMany(p => p.TargetFrameworks).Select(CentralPackages.FrameworkVersion).OfType<Version>().DefaultIfEmpty().Max();

        return new PipelineRepository(
            root,
            [.. solutions, .. sdkStyle.Select(p => FolderWalker.Relative(root, p.Path))],
            [.. sdkStyle.Where(p => !p.IsTestProject && IsApp(p)).OrderByDescending(IsWeb).Select(p => new PublishableProject(p.Name, FolderWalker.Relative(root, p.Path), IsWeb(p), AppSettingsOf(p.Path)))],
            FindPipelines(root, cancellationToken),
            tests.Count > 0,
            CoverageOf(tests, sdk.MicrosoftTestingPlatform),
            sdk.SdkVersion.Length > 0 ? sdk.SdkVersion : null,
            highest is null ? null : string.Create(CultureInfo.InvariantCulture, $"{highest.Major}.{(highest.Major >= 5 ? "x" : highest.Minor + ".x")}"),
            FolderWalker.Files(root, n => n.Equals("packages.lock.json", StringComparison.OrdinalIgnoreCase), cancellationToken: cancellationToken).Any(),
            HasPrivateFeed(root),
            projects.Any(p => p.TargetFrameworks.Any(f => f.Contains("-windows", StringComparison.OrdinalIgnoreCase) || DotnetFramework(f))),
            warnings);

        static bool IsWeb(ProjectInfo p) => p.Sdk.EndsWith(".Web", StringComparison.OrdinalIgnoreCase);
        static bool IsApp(ProjectInfo p) => IsWeb(p) || p.Sdk.EndsWith(".Worker", StringComparison.OrdinalIgnoreCase) || p.OutputType.EndsWith("Exe", StringComparison.OrdinalIgnoreCase);
        static bool DotnetFramework(string f) => f.StartsWith("net4", StringComparison.OrdinalIgnoreCase) || f.StartsWith('v');
    }

    private static CoverageKind CoverageOf(List<ProjectInfo> tests, bool platform)
    {
        // Every test project needs the package: dotnet test stops on an option one of them doesn't know.
        bool All(string id) => tests.Count > 0 && tests.TrueForAll(p => p.Packages.Any(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase)));
        return platform
            ? All("Microsoft.Testing.Extensions.CodeCoverage") ? CoverageKind.PlatformCodeCoverage : All("coverlet.MTP") ? CoverageKind.PlatformCoverlet : CoverageKind.None
            : All("coverlet.collector") ? CoverageKind.Coverlet : All("Microsoft.NET.Test.Sdk") ? CoverageKind.CodeCoverage : CoverageKind.None;
    }

    private static List<string> AppSettingsOf(string project)
    {
        try
        {
            return [.. Directory.GetFiles(Path.GetDirectoryName(project)!, "appsettings*.json").Select(p => Path.GetFileName(p)!)
                .Where(n => !n.Contains("Development", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool HasPrivateFeed(string root)
    {
        if (NuGetConfigFile.PathIn(root) is not { } path)
        {
            return false;
        }

        try
        {
            return NuGetConfigFile.Parse(File.ReadAllText(path)).Sources.Any(s => s.IsAzureArtifacts);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            return false;
        }
    }

    /// <summary>The pipeline files of a repository: azure-pipelines*.yml anywhere, and YAML with stages, jobs or steps in the usual folders.</summary>
    public static IReadOnlyList<string> FindPipelines(string root, CancellationToken cancellationToken = default)
    {
        var found = new List<string>();
        foreach (var path in FolderWalker.Files(root, n => n.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase), 5, cancellationToken))
        {
            var relative = FolderWalker.Relative(root, path);
            if (Path.GetFileName(path).Contains("azure-pipelines", StringComparison.OrdinalIgnoreCase)
                || (relative.Split('/')[..^1].Any(f => f.Contains("pipeline", StringComparison.OrdinalIgnoreCase) || f.Contains("azuredevops", StringComparison.OrdinalIgnoreCase)) && LooksLikePipeline(path)))
            {
                found.Add(relative);
            }
        }

        return [.. found.OrderBy(p => p.Count(c => c == '/')).ThenBy(p => p, StringComparer.OrdinalIgnoreCase)];
    }

    private static bool LooksLikePipeline(string path)
    {
        try
        {
            return File.ReadLines(path).Take(400).Any(l => l.StartsWith("stages:", StringComparison.Ordinal) || l.StartsWith("jobs:", StringComparison.Ordinal)
                || l.StartsWith("steps:", StringComparison.Ordinal) || l.StartsWith("extends:", StringComparison.Ordinal));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>What is missing in the options for the file to run, in words.</summary>
    public static IReadOnlyList<string> Missing(PipelineOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(options.BuildTarget))
        {
            missing.Add("Pick the solution or project to build.");
        }

        if (options.AgentIsPool && string.IsNullOrWhiteSpace(options.Agent))
        {
            missing.Add("Write the name of your agent pool.");
        }

        if (options.Environments.Count > 0 && options.PublishProject.Length == 0)
        {
            missing.Add("Pick the project to publish: the environments have nothing to deploy.");
        }

        foreach (var environment in options.Environments)
        {
            var name = environment.Name.Length == 0 ? "An environment" : environment.Name;
            if (environment.Name.Length == 0)
            {
                missing.Add("An environment has no name.");
            }

            if (environment.Target != DeployTarget.Placeholder && string.IsNullOrWhiteSpace(environment.TargetName))
            {
                missing.Add($"{name}: write the name of the {TargetWord(environment.Target)}.");
            }

            if (environment.Target == DeployTarget.WindowsService && string.IsNullOrWhiteSpace(environment.Folder))
            {
                missing.Add($"{name}: write the folder of the service on the server.");
            }

            if (environment.Target is DeployTarget.AzureAppService or DeployTarget.AzureAppServiceLinux && string.IsNullOrWhiteSpace(environment.ServiceConnection))
            {
                missing.Add($"{name}: write the name of the Azure service connection.");
            }
        }

        foreach (var twice in options.Environments.GroupBy(e => Identifier(e.Name), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1 && g.First().Name.Length > 0))
        {
            missing.Add($"Two environments are called {twice.First().Name}.");
        }

        return missing;
    }

    private static string TargetWord(DeployTarget target) => target switch
    {
        DeployTarget.IisWebsite => "IIS website",
        DeployTarget.WindowsService => "Windows service",
        _ => "App Service",
    };

    public static string Write(PipelineOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var y = new Lines();
        Triggers(y, options);
        var staged = options.Environments.Count > 0;

        y.Blank();
        y.Add(0, "variables:");
        foreach (var group in options.VariableGroups)
        {
            y.Add(0, $"- group: {Scalar(group)}");
        }

        y.Add(0, "- name: buildConfiguration");
        y.Add(0, $"  value: {Scalar(options.Configuration)}");
        y.Blank();

        if (!staged)
        {
            Pool(y, 0, options);
            y.Blank();
            y.Add(0, "steps:");
            BuildSteps(y, 0, options);
            return y.ToString();
        }

        y.Add(0, "stages:");
        y.Add(0, "- stage: Build");
        y.Add(2, "displayName: Build and test");
        y.Add(2, "jobs:");
        y.Add(2, "- job: Build");
        Pool(y, 4, options);
        y.Add(4, "steps:");
        BuildSteps(y, 4, options);
        var previous = "Build";
        foreach (var environment in options.Environments)
        {
            y.Blank();
            var id = "Deploy_" + Identifier(environment.Name);
            DeployStage(y, options, environment, id, previous);
            previous = id;
        }

        return y.ToString();
    }

    private static void Triggers(Lines y, PipelineOptions options)
    {
        if (options.Branches.Count == 0)
        {
            y.Add(0, "trigger: none");
        }
        else
        {
            y.Add(0, "trigger:");
            y.Add(2, "branches:");
            y.Add(4, "include:");
            foreach (var branch in options.Branches)
            {
                y.Add(4, $"- {Scalar(branch)}");
            }

            if (options.IgnoreDocs)
            {
                y.Add(2, "paths:");
                y.Add(4, "exclude:");
                y.Add(4, "- docs");
                y.Add(4, "- '**/*.md'");
            }
        }

        y.Blank();
        if (!options.PullRequests)
        {
            y.Add(0, "pr: none");
            return;
        }

        y.Add(0, "# For GitHub and Bitbucket. With Azure Repos, add a build validation policy to the branch instead.");
        y.Add(0, "pr:");
        y.Add(2, "branches:");
        y.Add(4, "include:");
        foreach (var branch in options.Branches.DefaultIfEmpty("*"))
        {
            y.Add(4, $"- {Scalar(branch)}");
        }
    }

    private static void Pool(Lines y, int indent, PipelineOptions options)
    {
        y.Add(indent, "pool:");
        y.Add(indent + 2, options.AgentIsPool ? $"name: {Scalar(options.Agent)}" : $"vmImage: {Scalar(options.Agent)}");
    }

    private static void BuildSteps(Lines y, int indent, PipelineOptions options)
    {
        var first = true;
        void Step(string kind, string value, string? name = null)
        {
            if (!first)
            {
                y.Blank();
            }

            first = false;
            y.Add(indent, $"- {kind}: {value}");
            if (name is not null)
            {
                y.Add(indent + 2, $"displayName: {Scalar(name)}");
            }
        }

        void Input(string text) => y.Add(indent + 4, text);
        void Inputs() => y.Add(indent + 2, "inputs:");

        Step("task", "UseDotNet@2", options.SdkFromGlobalJson ? ".NET SDK of global.json" : $".NET SDK {options.SdkVersion}");
        Inputs();
        Input("packageType: sdk");
        Input(options.SdkFromGlobalJson ? "useGlobalJson: true" : $"version: {Scalar(options.SdkVersion)}");

        if (options.CachePackages)
        {
            Step("task", "Cache@2", "Cache NuGet packages");
            Inputs();
            Input("key: 'nuget | \"$(Agent.OS)\" | **/packages.lock.json,!**/bin/**,!**/obj/**'");
            Input("restoreKeys: |");
            Input("  nuget | \"$(Agent.OS)\"");
            Input("path: $(Pipeline.Workspace)/.nuget/packages");
        }

        if (options.SignInToFeeds)
        {
            Step("task", "NuGetAuthenticate@1", "Sign in to the feeds of nuget.config");
        }

        var target = Argument(options.BuildTarget);
        Step("script", Scalar($"dotnet restore {target}" + (options.CachePackages ? " --locked-mode" : string.Empty)), "Restore");
        Cached();

        Step("script", Scalar($"dotnet build {target} --configuration $(buildConfiguration) --no-restore"), "Build");
        Cached();

        if (options.Test)
        {
            Step("task", "DotNetCoreCLI@2", "Test");
            Inputs();
            Input("command: test");
            Input($"projects: {Scalar(options.BuildTarget)}");
            Input($"arguments: {Scalar("--configuration $(buildConfiguration) --no-build" + CoverageArguments(options.Coverage))}");
            Cached();
            if (options.Coverage != CoverageKind.None)
            {
                Step("task", "PublishCodeCoverageResults@2", "Publish coverage");
                y.Add(indent + 2, "condition: succeededOrFailed()");
                Inputs();
                Input("summaryFileLocation: $(Agent.TempDirectory)/**/*cobertura.xml");
            }
        }

        if (options.PublishProject.Length > 0)
        {
            Step("task", "DotNetCoreCLI@2", "Publish " + ProjectName(options.PublishProject));
            Inputs();
            Input("command: publish");
            Input("publishWebProjects: false");
            Input($"projects: {Scalar(options.PublishProject)}");
            Input("arguments: --configuration $(buildConfiguration) --no-restore --output $(Build.ArtifactStagingDirectory)");
            Input("zipAfterPublish: true");
            Cached();

            Step("publish", "$(Build.ArtifactStagingDirectory)", "Keep the zip as the artifact app");
            y.Add(indent + 2, "artifact: app");
            y.Add(indent + 2, "condition: and(succeeded(), ne(variables['Build.Reason'], 'PullRequest'))");
        }

        // The packages are in the cached folder: every dotnet command needs to know.
        void Cached()
        {
            if (options.CachePackages)
            {
                y.Add(indent + 2, "env:");
                y.Add(indent + 4, "NUGET_PACKAGES: $(Pipeline.Workspace)/.nuget/packages");
            }
        }
    }

    private static string CoverageArguments(CoverageKind coverage) => coverage switch
    {
        CoverageKind.CodeCoverage => " --collect \"Code Coverage;Format=cobertura\"",
        CoverageKind.Coverlet => " --collect \"XPlat Code Coverage\"",
        CoverageKind.PlatformCodeCoverage => " --coverage --coverage-output-format cobertura",
        CoverageKind.PlatformCoverlet => " --coverlet --coverlet-output-format cobertura",
        _ => string.Empty,
    };

    private static void DeployStage(Lines y, PipelineOptions options, PipelineEnvironment environment, string id, string dependsOn)
    {
        var onServer = environment.Target is DeployTarget.IisWebsite or DeployTarget.WindowsService;
        y.Add(0, $"- stage: {id}");
        y.Add(2, $"displayName: {Scalar("Deploy to " + environment.Name)}");
        y.Add(2, $"dependsOn: {dependsOn}");
        var branch = environment.Branch.Length == 0 ? string.Empty
            : $", eq(variables['Build.SourceBranch'], 'refs/heads/{environment.Branch.Replace("'", "''", StringComparison.Ordinal)}')";
        y.Add(2, $"condition: and(succeeded(), ne(variables['Build.Reason'], 'PullRequest'){branch})");
        if (environment.VariableGroup.Length > 0)
        {
            y.Add(2, "variables:");
            y.Add(2, $"- group: {Scalar(environment.VariableGroup)}");
        }

        y.Add(2, "jobs:");
        y.Add(2, "- deployment: Deploy");
        y.Add(4, $"displayName: {Scalar("Deploy to " + environment.Name)}");
        if (onServer)
        {
            y.Add(4, "# Runs on the servers registered in this environment (Pipelines > Environments).");
            y.Add(4, "environment:");
            y.Add(6, $"name: {Scalar(environment.Name)}");
            y.Add(6, "resourceType: VirtualMachine");
        }
        else
        {
            Pool(y, 4, options);
            y.Add(4, $"environment: {Scalar(environment.Name)}");
        }

        y.Add(4, "strategy:");
        y.Add(6, "runOnce:");
        y.Add(8, "deploy:");
        y.Add(10, "steps:");
        var zip = $"$(Pipeline.Workspace)/app/{ProjectName(options.PublishProject)}.zip";
        if (environment.FillAppSettings && options.AppSettingsFiles.Count > 0)
        {
            y.Add(10, "# A variable called A.B.C fills the value of C, inside B, inside A.");
            y.Add(10, "- task: FileTransform@2");
            y.Add(12, "displayName: Fill appsettings.json from the variables");
            y.Add(12, "inputs:");
            y.Add(14, $"folderPath: {Scalar(zip)}");
            y.Add(14, "enableXmlTransform: false");
            y.Add(14, "jsonTargetFiles: |");
            foreach (var file in SettingsFor(options.AppSettingsFiles, environment.Name))
            {
                y.Add(16, "**/" + file);
            }

            y.Blank();
        }

        switch (environment.Target)
        {
            case DeployTarget.IisWebsite:
                y.Add(10, "- task: IISWebAppDeploymentOnMachineGroup@0");
                y.Add(12, $"displayName: {Scalar("Deploy to the IIS website " + environment.TargetName)}");
                y.Add(12, "inputs:");
                y.Add(14, $"WebSiteName: {Scalar(environment.TargetName)}");
                y.Add(14, $"Package: {Scalar(zip)}");
                y.Add(14, "TakeAppOfflineFlag: true");
                break;
            case DeployTarget.WindowsService:
                y.Add(10, "- powershell: |");
                y.Add(14, "$ErrorActionPreference = 'Stop'");
                y.Add(14, $"Stop-Service -Name {PowerShellText(environment.TargetName)}");
                y.Add(14, "try {");
                y.Add(14, $"  Expand-Archive -Path \"{zip}\" -DestinationPath {PowerShellText(environment.Folder)} -Force");
                y.Add(14, "} finally {");
                y.Add(14, $"  Start-Service -Name {PowerShellText(environment.TargetName)}");
                y.Add(14, "}");
                y.Add(12, $"displayName: {Scalar("Update the service " + environment.TargetName)}");
                break;
            case DeployTarget.AzureAppService or DeployTarget.AzureAppServiceLinux:
                y.Add(10, "- task: AzureWebApp@1");
                y.Add(12, $"displayName: {Scalar("Deploy to the App Service " + environment.TargetName)}");
                y.Add(12, "inputs:");
                y.Add(14, $"azureSubscription: {Scalar(environment.ServiceConnection)}");
                y.Add(14, $"appType: {(environment.Target == DeployTarget.AzureAppService ? "webApp" : "webAppLinux")}");
                y.Add(14, $"appName: {Scalar(environment.TargetName)}");
                y.Add(14, $"package: {Scalar(zip)}");
                break;
            default:
                y.Add(10, "# Your deployment goes here: the zip is already on the agent.");
                y.Add(10, $"- script: {Scalar($"echo \"Deploy {zip}\"")}");
                y.Add(12, "displayName: Deploy");
                break;
        }
    }

    /// <summary>The base file and the one of the environment, which would win over it.</summary>
    private static IEnumerable<string> SettingsFor(IReadOnlyList<string> files, string environment) =>
        files.Where(f => f.Equals("appsettings.json", StringComparison.OrdinalIgnoreCase) || f.Equals($"appsettings.{environment}.json", StringComparison.OrdinalIgnoreCase));

    private static string ProjectName(string path) => Path.GetFileNameWithoutExtension(path.Replace('\\', '/'));

    /// <summary>A stage name: letters, digits and underscores only.</summary>
    internal static string Identifier(string name) => string.Concat(name.Trim().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_'));

    private static string PowerShellText(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    private static string Argument(string path) => path.Contains(' ', StringComparison.Ordinal) ? $"\"{path}\"" : path;

    /// <summary>A YAML value: as it is when that is safe, in single quotes otherwise.</summary>
    internal static string Scalar(string value)
    {
        value = value.ReplaceLineEndings(" ").Trim();
        var plain = value.Length > 0
                    && (char.IsAsciiLetterOrDigit(value[0]) || value[0] is '$' or '/' or '.' or '_' || value[0] > 127)
                    && !value.Contains(": ", StringComparison.Ordinal) && !value.Contains(" #", StringComparison.Ordinal) && !value.EndsWith(':')
                    && !double.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out _)
                    && value.ToUpperInvariant() is not ("TRUE" or "FALSE" or "NULL" or "YES" or "NO" or "ON" or "OFF" or "Y" or "N");
        return plain ? value : "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
    }

    private sealed class Lines
    {
        private readonly StringBuilder _text = new();

        public void Add(int indent, string line) => _text.Append(' ', indent).Append(line).Append('\n');

        public void Blank() => _text.Append('\n');

        public override string ToString() => _text.ToString();
    }
}
