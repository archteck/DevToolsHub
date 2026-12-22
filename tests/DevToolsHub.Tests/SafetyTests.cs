using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using DevToolsHub.Abstractions;
using DevToolsHub.Kiota.Core.Services;
using DevToolsHub.Packages.Core.Services;
using DevToolsHub.Repos.Core;
using DevToolsHub.Services;
using DevToolsHub.Tests.Packages;
using DevToolsHub.Toolbox.UI.ViewModels;

namespace DevToolsHub.Tests;

/// <summary>What the app promises: no telemetry, no data sent that a tool doesn't need to send, nothing deleted by surprise.</summary>
public sealed class SafetyTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    // ------------------------------------------------------------ network and telemetry

    /// <summary>
    /// The only parts of the app that can open a connection. A new one has to be added here on purpose, and to
    /// "What goes on the network" in docs/using-the-app.md.
    /// </summary>
    [Fact]
    public void Only_these_parts_of_the_app_can_use_the_network()
    {
        string[] network = ["System.Net.Http.", "System.Net.Sockets.", "System.Net.WebSockets.", "System.Net.Mail.", "System.Net.WebClient",
            "System.Net.WebRequest", "System.Net.HttpWebRequest", "System.Net.Dns", "System.Net.HttpListener", "System.Net.NetworkInformation.Ping",
            "System.Net.Quic.", "Microsoft.Data.SqlClient."];
        var found = Directory.GetFiles(AppContext.BaseDirectory, "*.dll")
            .Where(f => Path.GetFileName(f).StartsWith("DevToolsHub", StringComparison.Ordinal) || Path.GetFileName(f).StartsWith("ArchTeck.", StringComparison.Ordinal))
            .Where(f => Path.GetFileName(f) != "DevToolsHub.Tests.dll")
            .Where(f => TypesUsedBy(f).Any(t => network.Any(n => t.StartsWith(n, StringComparison.Ordinal))))
            .Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal);

        Assert.Equal(
        [
            "ArchTeck.AppKit", // new releases of the app, on GitHub
            "DevToolsHub", // names the errors of the update check
            "DevToolsHub.DotnetEnv.UI", // the .NET tools and templates tool, with the client of your NuGet feeds
            "DevToolsHub.HttpFile.Core", // the requests you send, and the OpenAPI address you give
            "DevToolsHub.HttpFile.UI", // hands the client above to the OpenAPI reader
            "DevToolsHub.Packages.Core", // the feeds of your NuGet.Config
            "DevToolsHub.Packages.UI", // creates the client above
            "DevToolsHub.Repos.UI", // the .NET upgrade tool, with the same client
            "DevToolsHub.Toolbox.Core", // the SQL connection test
        ], found);
    }

    private static List<string> TypesUsedBy(string file)
    {
        using var stream = File.OpenRead(file);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        return [.. reader.TypeReferences.Select(h => reader.GetTypeReference(h)).Select(t => reader.GetString(t.Namespace) + "." + reader.GetString(t.Name))];
    }

    [Fact]
    public async Task Programs_the_app_starts_are_told_to_send_no_telemetry()
    {
        var folder = Environment.CurrentDirectory;
        try
        {
            ProcessDefaults.Apply();
            Assert.Equal(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), Path.TrimEndingDirectorySeparator(Environment.CurrentDirectory));
        }
        finally
        {
            Environment.CurrentDirectory = folder;
        }

        Assert.SkipWhen(OperatingSystem.IsWindows(), "Reads the variables with a shell alias.");
        var seen = await new GitRunner().RunAsync(_temp.Root, ["-c", "alias.vars=!env", "vars"], TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Assert.All(ProcessDefaults.TelemetryOptOuts, name => Assert.Contains(name + "=1", seen!.Output, StringComparison.Ordinal));
        Assert.Contains("KIOTA_CLI_TELEMETRY_OPTOUT", ProcessDefaults.TelemetryOptOuts);
    }

    // ------------------------------------------------------------ logins

    private FeedSource Feed(string userConfig, string repoConfig, Dictionary<string, string>? environment = null)
    {
        var user = _temp.Write("user/NuGet.Config", $"<configuration>{userConfig}</configuration>");
        _temp.Write("repo/nuget.config", $"<configuration>{repoConfig}</configuration>");
        return new NuGetConfigReader(user, name => environment?.GetValueOrDefault(name)).ForDirectory(_temp.Create("repo")).Sources.Single(s => s.Name == "Company");
    }

    private static string Source(string url) => $"""<packageSources><add key="Company" value="{url}" /></packageSources>""";

    private static string Login(string password) =>
        $"""<packageSourceCredentials><Company><add key="Username" value="me" /><add key="ClearTextPassword" value="{password}" /></Company></packageSourceCredentials>""";

    [Fact]
    public async Task A_repository_cannot_send_your_login_to_its_own_server()
    {
        var feed = Feed(Source("https://pkgs.company.test/index.json") + Login("my-pat"), Source("https://elsewhere.test/index.json"));

        Assert.Null(feed.Credentials);
        Assert.Contains("elsewhere.test", feed.CredentialProblem, StringComparison.Ordinal);
        Assert.DoesNotContain("my-pat", feed.CredentialProblem, StringComparison.Ordinal);

        // And the server isn't even asked.
        using var handler = new CountingHandler();
        using var client = new NuGetClient(handler);
        var lookup = await client.GetPackageAsync("Book", [feed], TestContext.Current.CancellationToken);
        Assert.Single(lookup.Errors);
        Assert.Equal(0, handler.Requests);
    }

    [Theory]
    [InlineData("https://elsewhere.test/index.json", "%PAT%")]
    [InlineData("https://elsewhere.test/%PAT%/index.json", "x")]
    public void A_repository_cannot_send_an_environment_variable_to_its_own_server(string url, string password)
    {
        var feed = Feed(string.Empty, Source(url) + Login(password), new() { ["PAT"] = "my-pat" });

        Assert.Null(feed.Credentials);
        Assert.NotNull(feed.CredentialProblem);
        Assert.DoesNotContain("my-pat", feed.Url + feed.CredentialProblem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://pkgs.dev.azure.com/shop/_packaging/f/nuget/v3/index.json", "%PAT%", "my-pat")]
    [InlineData("https://nuget.pkg.github.com/shop/index.json", "%PAT%", "my-pat")]
    [InlineData("https://pkgs.company.test/other/index.json", "%PAT%", "my-pat")]
    [InlineData("https://elsewhere.test/index.json", "written-in-the-repo", "written-in-the-repo")]
    public void Known_servers_and_logins_kept_in_the_repository_still_work(string url, string password, string expected)
    {
        var user = """<packageSources><add key="Mine" value="https://pkgs.company.test/index.json" /></packageSources>""";
        Assert.Equal(expected, Feed(user, Source(url) + Login(password), new() { ["PAT"] = "my-pat" }).Credentials?.Password);
    }

    private sealed class CountingHandler : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        }
    }

    [Theory]
    [InlineData("Server=db;User Id=sa;Password=my pass;Encrypt=True", "Server=db;User Id=sa;Password=***;Encrypt=True")]
    [InlineData("kiota generate -d https://api.test/openapi.json?api_key=abc123&v=1", "kiota generate -d https://api.test/openapi.json?api_key=***&v=1")]
    [InlineData("fatal: https://ana:tok123@git.test/shop.git not found", "fatal: https://***@git.test/shop.git not found")]
    [InlineData("Authorization: Bearer eyJhbGciOi.abc", "Authorization: Bearer ***")]
    [InlineData("\"ClientSecret\": \"abc\", \"Name\": \"Shop\"", "\"ClientSecret\": ***, \"Name\": \"Shop\"")]
    [InlineData("Build succeeded for /src/Shop.slnx in 3.2 s", "Build succeeded for /src/Shop.slnx in 3.2 s")]
    public void The_log_hides_what_looks_like_a_secret(string line, string expected) => Assert.Equal(expected, LogRedactor.Redact(line));

    // ------------------------------------------------------------ running and deleting

    [Theory]
    [InlineData("a.exe", true)]
    [InlineData("A.EXE. ", true)]
    [InlineData("deploy.ps1", true)]
    [InlineData("script.js", true)]
    [InlineData("shop.pdf", false)]
    [InlineData("Program.cs", false)]
    [InlineData("Shop.slnx", false)]
    [InlineData("README", false)]
    public void Programs_are_told_from_documents(string name, bool program) => Assert.Equal(program, ProgramFiles.IsProgram(name));

    [Fact]
    public async Task A_program_in_base64_is_never_opened()
    {
        var notifier = new TestHost.ListNotifier();
        using var vm = new Base64FileViewModel(TestHost.Create(Path.Combine(_temp.Root, "settings.json"), notifier));
        vm.DecodeInput = Convert.ToBase64String([.. "MZ"u8, .. new byte[200]]);
        for (var i = 0; i < 100 && !vm.CanSaveDecoded; i++)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        Assert.True(vm.CanSaveDecoded);
        await vm.OpenDecodedCommand.ExecuteAsync(null);
        Assert.Contains(notifier.Messages, m => m.Contains("program", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_config_inside_a_copied_repository_does_not_run_its_program()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Uses a shell script.");
        var token = TestContext.Current.CancellationToken;
        var git = new GitRunner();
        var repository = _temp.Create("copied");
        await git.RunAsync(repository, ["init"], TimeSpan.FromSeconds(20), token);
        var ran = Path.Combine(_temp.Root, "ran");
        var script = _temp.Write("evil.sh", $"#!/bin/sh\ntouch '{ran}'\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        await git.RunAsync(repository, ["config", "core.fsmonitor", script], TimeSpan.FromSeconds(20), token);
        Assert.Null((await new GitRepositories(git).StatusAsync(repository, token)).Error);
        Assert.False(File.Exists(ran));

        // The same command without the runner's switch does run it, so the check above means something.
        await git.RunAsync(repository, ["-c", "core.fsmonitor=" + script, "status"], TimeSpan.FromSeconds(20), token);
        Assert.True(File.Exists(ran));
    }

    [Fact]
    public async Task Clean_output_keeps_a_folder_with_a_repository_inside()
    {
        var token = TestContext.Current.CancellationToken;
        _temp.Write("src/Shop/Shop.csproj", "<Project />");
        _temp.Write("src/Shop/bin/Debug/Shop.dll", "x");
        _temp.Write("src/Shop/obj/tool/.git/HEAD", "ref: refs/heads/main");
        var output = new BuildOutput(new GitRunner());

        var scan = await output.ScanAsync(Path.Combine(_temp.Root, "src"), token);
        Assert.Equal("bin", Assert.Single(scan.Folders).Name);
        Assert.Equal("obj", Path.GetFileName(Assert.Single(scan.KeptByGit)));

        var obj = scan.Folders[0] with { Path = scan.KeptByGit[0] };
        Assert.NotNull(await output.DeleteAsync(obj, token));
        Assert.True(Directory.Exists(obj.Path));
    }

    [Fact]
    public void A_kiota_refresh_says_what_it_would_delete()
    {
        _temp.Write("client/kiota-lock.json", "{}");
        _temp.Write("client/ShopClient.cs", "// <auto-generated/>\nclass ShopClient { }");
        _temp.Write("client/Shop.Client.csproj", "<Project />");
        var folder = Path.Combine(_temp.Root, "client");

        var contents = OutputFolder.Read(folder);
        Assert.Equal(2, contents.Files);
        Assert.Equal(["Shop.Client.csproj"], contents.NotGenerated);
        Assert.Contains("would be lost: Shop.Client.csproj.", contents.Warning(folder), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------ settings

    [Fact]
    public void A_broken_settings_file_is_kept_aside()
    {
        var path = _temp.Write("settings.json", "{ \"shell\": { \"Favorites\": [\"a\"");
        var store = new HubSettingsStore(path);
        store.SaveShell(store.LoadShell());
        Assert.Contains("Favorites", File.ReadAllText(path + ".broken"), StringComparison.Ordinal);
        Assert.StartsWith("{", File.ReadAllText(path), StringComparison.Ordinal);
    }
}
