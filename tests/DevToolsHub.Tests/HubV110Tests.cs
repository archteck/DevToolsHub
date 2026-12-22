using System.Text;
using System.Text.Json.Nodes;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;
using DevToolsHub.Toolbox.Core;
using DevToolsHub.Toolbox.UI.ViewModels;

namespace DevToolsHub.Tests;

/// <summary>Plays dotnet: dotnet new gitignore writes a small template where it is told to.</summary>
internal sealed class FakeDotnet : IDotnetCli
{
    public List<string> Calls { get; } = [];

    public bool HasSdk { get; set; } = true;

    public string SdkList { get; set; } = "10.0.100 [/usr/lib/dotnet/sdk]\n";

    public string Template { get; set; } = "## dotnet template\n[Bb]in/\n[Oo]bj/\n.vs/\n";

    public string EditorConfigTemplate { get; set; } = "root = true\n\n[*.cs]\nindent_size = 4\ncsharp_prefer_braces = true:silent\n";

    public Task<DotnetResult?> RunAsync(string workingDirectory, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        Calls.Add(string.Join(' ', arguments));
        if (!HasSdk)
        {
            return Task.FromResult<DotnetResult?>(null);
        }

        if (arguments[0] == "--list-sdks")
        {
            return Task.FromResult<DotnetResult?>(new DotnetResult(0, SdkList, string.Empty));
        }

        var output = arguments[arguments.ToList().IndexOf("--output") + 1];
        if (arguments[1] == "editorconfig")
        {
            File.WriteAllText(Path.Combine(output, ".editorconfig"), EditorConfigTemplate);
        }
        else
        {
            File.WriteAllText(Path.Combine(output, ".gitignore"), Template);
        }

        return Task.FromResult<DotnetResult?>(new DotnetResult(0, "The template \"dotnet gitignore file\" was created successfully.", string.Empty));
    }
}

public sealed class HubV110Tests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("devtoolshub-v110").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    // ---------------------------------------------------------------- .gitignore

    [Fact]
    public void A_block_adds_only_the_lines_the_file_lacks_with_its_line_endings()
    {
        var block = GitIgnore.Blocks.First(b => b.Id == "secrets");
        var text = "bin/\r\nobj/\r\n.env\r\n";
        Assert.Equal(1, GitIgnore.PresentCount(text, block));

        var added = GitIgnore.AddBlock(text, block);
        Assert.StartsWith("bin/\r\nobj/\r\n.env\r\n\r\n# Secrets and local settings\r\n", added, StringComparison.Ordinal);
        Assert.Single(added.Split('\n'), l => l.TrimEnd('\r') == ".env");
        Assert.Contains("appsettings.*.local.json\r\n", added, StringComparison.Ordinal);
        Assert.DoesNotContain("\n\n", added.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Replace("\n\n#", "#", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal(block.Patterns.Count(), GitIgnore.PresentCount(added, block));

        // A second Add changes nothing.
        Assert.Equal(added, GitIgnore.AddBlock(added, block));
    }

    [Fact]
    public void The_template_keeps_the_lines_only_the_old_file_had_with_their_comments()
    {
        const string template = "## Visual Studio\n[Bb]in/\n[Oo]bj/\n*.user\n";
        const string old = "bin/\n[Bb]in/\n\n# Our generated client\nsrc/Generated/\n*.user\nsrc/Generated/\n";
        var merged = GitIgnore.MergeTemplate(template, old);
        Assert.Equal(
            "## Visual Studio\n[Bb]in/\n[Oo]bj/\n*.user\n\n" + GitIgnore.KeptHeader + "\nbin/\n# Our generated client\nsrc/Generated/\n",
            merged);

        // Doing it again keeps one copy of the kept lines.
        Assert.Equal(merged, GitIgnore.MergeTemplate(template, merged));

        // No old file: just the template.
        Assert.Equal(template, GitIgnore.MergeTemplate(template, null));
    }

    [Fact]
    public void The_gitignore_is_written_without_a_bom_and_with_a_final_line_end()
    {
        GitIgnore.Write(_dir, "\uFEFFbin/\r\nobj/");
        var bytes = File.ReadAllBytes(Path.Combine(_dir, ".gitignore"));
        Assert.NotEqual(0xEF, bytes[0]);
        Assert.Equal("bin/\r\nobj/\r\n", Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public async Task Dotnet_new_gitignore_runs_with_force_in_a_folder_of_its_own()
    {
        var dotnet = new FakeDotnet();
        Assert.True(await DotnetGitIgnoreTemplate.IsAvailableAsync(dotnet, TestContext.Current.CancellationToken));
        var (text, error) = await DotnetGitIgnoreTemplate.CreateAsync(dotnet, TestContext.Current.CancellationToken);
        Assert.Null(error);
        Assert.Equal(dotnet.Template, text);
        var call = dotnet.Calls.Last();
        Assert.StartsWith("new gitignore --force --output ", call, StringComparison.Ordinal);
        Assert.False(Directory.Exists(call["new gitignore --force --output ".Length..]));

        var none = new FakeDotnet { HasSdk = false };
        Assert.False(await DotnetGitIgnoreTemplate.IsAvailableAsync(none, TestContext.Current.CancellationToken));
        Assert.Null((await DotnetGitIgnoreTemplate.CreateAsync(none, TestContext.Current.CancellationToken)).Text);
    }

    [Fact]
    public async Task The_editor_lists_repositories_and_saves_the_template_with_the_old_lines()
    {
        var shop = Path.Combine(_dir, "Shop");
        var tools = Path.Combine(_dir, "Tools");
        Directory.CreateDirectory(Path.Combine(shop, ".git"));
        Directory.CreateDirectory(Path.Combine(tools, ".git"));
        File.WriteAllText(Path.Combine(shop, ".gitignore"), "bin/\r\nsecrets/\r\n");
        var git = new FakeGit { Answer = (_, args) => args[0] == "ls-files" ? new GitResult(0, "bin/Shop.dll\0", string.Empty) : new GitResult(0, string.Empty, string.Empty) };
        var dotnet = new FakeDotnet();
        var host = TestHost.Memory();
        var vm = new GitIgnoreViewModel(host, git, dotnet) { Folder = _dir };
        await vm.ScanCommand.ExecuteAsync(null);

        Assert.True(vm.CanUseTemplate);
        Assert.Equal(["Shop", "Tools"], vm.Repositories.Select(r => r.Name));
        Assert.Equal("No .gitignore", vm.Repositories[1].StateText);
        Assert.Equal("Tools", vm.Selected?.Name); // the one without a file comes first
        Assert.Equal(string.Empty, vm.Text);

        vm.Selected = vm.Repositories[0];
        await WaitUntil(() => vm.Text.Length > 0);
        Assert.Equal("bin/\r\nsecrets/\r\n", vm.Text);
        Assert.False(vm.IsDirty);
        Assert.Equal(["bin/Shop.dll"], vm.TrackedIgnored);

        await vm.UseDotnetTemplateCommand.ExecuteAsync(null);
        Assert.True(vm.IsDirty);
        Assert.Contains("[Bb]in/\r\n", vm.Text, StringComparison.Ordinal);
        Assert.EndsWith(GitIgnore.KeptHeader + "\r\nbin/\r\nsecrets/\r\n", vm.Text, StringComparison.Ordinal);
        Assert.True(vm.Blocks.First(b => b.Block.Id == "secrets").Present == 0);

        vm.AddBlockCommand.Execute(vm.Blocks.First(b => b.Block.Id == "macos"));
        Assert.True(vm.Blocks.First(b => b.Block.Id == "macos").IsComplete);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(vm.IsDirty);
        var saved = await File.ReadAllTextAsync(Path.Combine(shop, ".gitignore"), TestContext.Current.CancellationToken);
        Assert.Contains(".DS_Store\r\n", saved, StringComparison.Ordinal);
        Assert.Contains("secrets/", saved, StringComparison.Ordinal);
        Assert.True(await vm.CanCloseAsync());

        // Unsaved changes: closing asks (the test dialogs answer "closed", which keeps the window open).
        vm.Text += "*.tmp\n";
        Assert.False(await vm.CanCloseAsync());
    }

    [Fact]
    public async Task Untracking_runs_git_rm_cached_on_the_listed_files()
    {
        var git = new FakeGit();
        await GitIgnore.UntrackAsync(git, _dir, ["bin/a.dll", "obj/my file.json"], TestContext.Current.CancellationToken);
        Assert.Equal("rm -r --cached --quiet -- bin/a.dll obj/my file.json", Assert.Single(git.Calls).Command);
    }

    // ---------------------------------------------------------------- launchSettings.json

    private const string Launch = """
        {
          "$schema": "https://json.schemastore.org/launchsettings.json",
          "iisSettings": {
            "windowsAuthentication": true,
            "anonymousAuthentication": false,
            "iisExpress": { "applicationUrl": "http://localhost:51234/", "sslPort": 44312 }
          },
          "profiles": {
            "https": {
              "commandName": "Project",
              "dotnetRunMessages": true,
              "launchBrowser": true,
              "launchUrl": "swagger",
              "applicationUrl": "https://localhost:7001;http://localhost:5001",
              "environmentVariables": { "ASPNETCORE_ENVIRONMENT": "Development", "Feature__Beta": "true" },
              "hotReloadEnabled": false
            },
            "IIS Express": { "commandName": "IISExpress", "launchBrowser": true }
          }
        }
        """;

    [Fact]
    public void Launch_settings_round_trip_keeps_unknown_properties_and_line_endings()
    {
        var text = "\uFEFF" + Launch.Replace("\n", "\r\n", StringComparison.Ordinal);
        var file = LaunchSettings.Parse(text);
        Assert.Equal(["https", "IIS Express"], file.Profiles.Select(p => p.Name));
        var https = file.Profiles[0];
        Assert.Equal("swagger", https.LaunchUrl);
        Assert.Equal([new("ASPNETCORE_ENVIRONMENT", "Development"), new KeyValuePair<string, string>("Feature__Beta", "true")], https.EnvironmentVariables);
        Assert.Equal(44312, file.Iis?.SslPort);
        Assert.True(file.Iis?.WindowsAuthentication);

        https.EnvironmentVariables[0] = new("ASPNETCORE_ENVIRONMENT", "Staging");
        https.LaunchUrl = null;
        file.Profiles[1].Name = "IIS";
        var written = LaunchSettings.Write(file);
        Assert.StartsWith("\uFEFF{\r\n  \"$schema\"", written, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", written.Replace("\r\n", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        var json = JsonNode.Parse(written.TrimStart('\uFEFF'))!;
        Assert.Equal("Staging", (string?)json["profiles"]!["https"]!["environmentVariables"]!["ASPNETCORE_ENVIRONMENT"]);
        Assert.False((bool)json["profiles"]!["https"]!["hotReloadEnabled"]!);
        Assert.Null(json["profiles"]!["https"]!["launchUrl"]);
        Assert.NotNull(json["profiles"]!["IIS"]);
        Assert.Null(json["profiles"]!["IIS Express"]);
        Assert.Equal(44312, (int)json["iisSettings"]!["iisExpress"]!["sslPort"]!);

        // Same names twice can't be written.
        file.Profiles[1].Name = "https";
        Assert.Throws<InvalidOperationException>(() => LaunchSettings.Write(file));
    }

    [Fact]
    public void Variables_are_read_from_every_usual_shape_and_copied_for_each_shell()
    {
        var pasted = LaunchSettings.ParseVariables("""
            # comment
            ASPNETCORE_ENVIRONMENT=Staging
            export ConnectionStrings__Default="Server=.;Database=Bookstore"
            $env:Logging__LogLevel__Default = 'Debug'
            set FEATURE_X=on
            not a variable
            """);
        Assert.Equal(
        [
            new("ASPNETCORE_ENVIRONMENT", "Staging"),
            new("ConnectionStrings__Default", "Server=.;Database=Bookstore"),
            new("Logging__LogLevel__Default", "Debug"),
            new KeyValuePair<string, string>("FEATURE_X", "on"),
        ], pasted);
        Assert.Equal([new KeyValuePair<string, string>("A", "1")], LaunchSettings.ParseVariables("""{ "environmentVariables": { "A": "1" } }"""));

        var vars = new List<KeyValuePair<string, string>> { new("A", "it's"), new("B", "two words") };
        Assert.Equal("$env:A = 'it''s'\n$env:B = 'two words'", LaunchSettings.FormatVariables(vars, ShellKind.PowerShell).ReplaceLineEndings("\n"));
        Assert.Equal("export A='it'\\''s'\nexport B='two words'", LaunchSettings.FormatVariables(vars, ShellKind.Bash).ReplaceLineEndings("\n"));
        Assert.Equal("set \"A=it's\"\nset \"B=two words\"", LaunchSettings.FormatVariables(vars, ShellKind.Cmd).ReplaceLineEndings("\n"));
        Assert.Equal("A=it's\nB=\"two words\"", LaunchSettings.FormatVariables(vars, ShellKind.DotEnv).ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task A_web_project_without_launch_settings_gets_one_and_its_environment_changes()
    {
        var api = Path.Combine(_dir, "Shop", "src", "Shop.Api");
        var worker = Path.Combine(_dir, "Shop", "src", "Shop.Worker");
        Directory.CreateDirectory(api);
        Directory.CreateDirectory(Path.Combine(worker, "Properties"));
        File.WriteAllText(Path.Combine(api, "Shop.Api.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Web\"></Project>");
        File.WriteAllText(Path.Combine(worker, "Shop.Worker.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Worker\"></Project>");
        File.WriteAllText(Path.Combine(worker, "Properties", "launchSettings.json"), Launch);

        var host = TestHost.Memory();
        var vm = new LaunchSettingsViewModel(host) { Folder = _dir };
        await vm.ScanCommand.ExecuteAsync(null);
        Assert.Equal(["Shop.Worker", "Shop.Api"], vm.Projects.Select(p => p.Name));
        Assert.Equal("2 profiles", vm.Projects[0].StateText);
        Assert.Equal("No launchSettings", vm.Projects[1].StateText);
        Assert.Equal(2, vm.Profiles.Count);
        Assert.True(vm.HasIis);
        Assert.False(vm.IsDirty);

        vm.Selected = vm.Projects[1];
        Assert.True(vm.HasNoFile);
        vm.CreateFileCommand.Execute(null);
        Assert.Equal(["http", "https"], vm.Profiles.Select(p => p.Name));
        Assert.True(vm.IsDirty);
        vm.SelectedProfile = vm.Profiles[1];
        vm.SetEnvironmentCommand.Execute("Staging");
        Assert.Equal("Staging", vm.SelectedProfile.EnvironmentText);
        await host.Clipboard.SetTextAsync("export ConnectionStrings__Default=Server=.\nFEATURE=on");
        await vm.PasteVariablesCommand.ExecuteAsync(null);
        Assert.Equal(3, vm.SelectedProfile.Variables.Count);
        vm.AddProfileCommand.Execute(null);
        Assert.Equal("https 2", vm.SelectedProfile.Name);
        vm.DeleteProfileCommand.Execute(null);
        vm.SaveCommand.Execute(null);
        Assert.False(vm.IsDirty);

        var path = Path.Combine(api, "Properties", "launchSettings.json");
        var json = JsonNode.Parse(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken))!;
        Assert.Equal("Staging", (string?)json["profiles"]!["https"]!["environmentVariables"]!["ASPNETCORE_ENVIRONMENT"]);
        Assert.Equal("on", (string?)json["profiles"]!["https"]!["environmentVariables"]!["FEATURE"]);
        Assert.Equal("Development", (string?)json["profiles"]!["http"]!["environmentVariables"]!["ASPNETCORE_ENVIRONMENT"]);
        Assert.Equal("2 profiles", vm.Projects[1].StateText);

        await vm.CopyVariablesCommand.ExecuteAsync("bash");
        Assert.Contains("export ASPNETCORE_ENVIRONMENT='Staging'", await host.Clipboard.GetTextAsync(), StringComparison.Ordinal);

        // A worker uses DOTNET_ENVIRONMENT.
        vm.Selected = vm.Projects[0];
        await WaitUntil(() => vm.Profiles.Count == 2 && vm.Profiles[1].Name == "IIS Express");
        vm.SelectedProfile = vm.Profiles[1];
        vm.SetEnvironmentCommand.Execute("Production");
        Assert.Equal("Production", vm.SelectedProfile.Variables.Single(v => v.Name == "DOTNET_ENVIRONMENT").Value);
    }

    // ---------------------------------------------------------------- SQL Server connection test

    [Fact]
    public void The_test_connection_has_its_own_timeout_no_pooling_and_a_name()
    {
        var prepared = SqlConnectionTester.Prepare("Server=sql01;Database=Bookstore;Integrated Security=True;Connect Timeout=60", 5);
        Assert.Contains("Connect Timeout=5", prepared, StringComparison.Ordinal);
        Assert.Contains("Pooling=False", prepared, StringComparison.Ordinal);
        Assert.Contains("Application Name=\"DevToolsHub connection test\"", prepared, StringComparison.Ordinal);
        Assert.Contains("Application Name=Bookstore.Api", SqlConnectionTester.Prepare("Server=.;Application Name=Bookstore.Api", 5), StringComparison.Ordinal);
    }

    [Fact]
    public void Common_errors_come_with_a_hint()
    {
        Assert.Contains("app pool identity", SqlConnectionTester.HintFor(18456, "Login failed for user 'x'."), StringComparison.Ordinal);
        Assert.Contains("TrustServerCertificate", SqlConnectionTester.HintFor(-2146893019,
            "A connection was successfully established with the server, but then an error occurred during the login process. (provider: SSL Provider, error: 0 - The certificate chain was issued by an authority that is not trusted.)"),
            StringComparison.Ordinal);
        Assert.Contains("Browser", SqlConnectionTester.HintFor(26, "Error Locating Server/Instance Specified"), StringComparison.Ordinal);
        Assert.Null(SqlConnectionTester.HintFor(50000, "Something else"));
        Assert.Equal("SQL Server 2022", SqlConnectionTester.ProductName("16.0.4135.4"));
        Assert.Equal("SQL Server", SqlConnectionTester.ProductName("bogus"));
    }

    [Fact]
    public async Task A_server_that_isnt_there_fails_with_a_message()
    {
        var result = await SqlConnectionTester.TestAsync("Server=tcp:127.0.0.1,1;Database=Bookstore;User ID=app;Password=x;Encrypt=False", 3, TestContext.Current.CancellationToken);
        Assert.False(result.Success);
        Assert.False(string.IsNullOrEmpty(result.Error));
        Assert.Empty(result.Facts);

        var bad = await SqlConnectionTester.TestAsync("Server=.;Colour=blue", 3, TestContext.Current.CancellationToken);
        Assert.False(bad.Success);
        Assert.NotNull(bad.Hint);
    }

    [Fact]
    public async Task The_connection_string_tool_tests_only_a_string_it_could_read()
    {
        var vm = new ConnectionStringViewModel(TestHost.Memory());
        Assert.False(vm.TestCommand.CanExecute(null));
        vm.Input = "Server=tcp:127.0.0.1,1;Database=Bookstore;User ID=app;Password=x;Encrypt=False";
        vm.TimeoutSeconds = "2";
        Assert.True(vm.TestCommand.CanExecute(null));
        await vm.TestCommand.ExecuteAsync(null);
        Assert.True(vm.TestFailed);
        Assert.StartsWith("Failed", vm.TestTitle, StringComparison.Ordinal);

        vm.Input = "Server=.;Database=Other;Integrated Security=True";
        Assert.False(vm.HasTestResult);
    }

    // ---------------------------------------------------------------- following a log

    [Fact]
    public void The_tail_returns_whole_lines_and_waits_for_the_end_of_a_half_written_one()
    {
        var path = Path.Combine(_dir, "app.log");
        File.WriteAllBytes(path, [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("one\ntwo\nthr")]);
        var tail = new LogTail(path);
        var first = tail.ReadFromStart();
        Assert.Equal("one\ntwo\n", first.Text);
        Assert.Equal("thr", first.Partial);
        Assert.Equal(3, first.PartialLine);

        Assert.Equal(TailChange.None, tail.ReadNew().Change);
        File.AppendAllText(path, "ee\nfour é\n");
        var next = tail.ReadNew();
        Assert.Equal(TailChange.Appended, next.Change);
        Assert.Equal("three\nfour é\n", next.Text);
        Assert.Equal(3, next.FirstLine);

        File.WriteAllText(path, "new\n");
        Assert.Equal(TailChange.Restarted, tail.ReadNew().Change);
        Assert.Equal("new\n", tail.ReadNew().Text);

        File.Delete(path);
        Assert.Equal(TailChange.Missing, tail.ReadNew().Change);
    }

    [Fact]
    public void The_last_part_of_a_big_file_starts_at_a_whole_line()
    {
        var path = Path.Combine(_dir, "big.log");
        File.WriteAllText(path, string.Concat(Enumerable.Range(1, 100).Select(i => $"line {i:000}\n")));
        Assert.Equal("line 098\nline 099\nline 100\n", new LogTail(path).ReadLast(27).Text); // starts right at a line
        Assert.Equal("line 099\nline 100\n", new LogTail(path).ReadLast(25).Text); // starts inside line 098: skip it
    }

    [Fact]
    public async Task Following_adds_new_events_once_and_joins_stack_traces()
    {
        var path = Path.Combine(_dir, "api.clef");
        File.WriteAllText(path, """{"@t":"2026-12-20T10:00:00Z","@mt":"Started"}""" + "\n" + """{"@t":"2026-12-20T10:00:01Z","@mt":"Req""");
        var vm = new JsonLogsViewModel(TestHost.Memory());
        await vm.OpenFilesAsync([path]);
        Assert.True(vm.CanFollow);
        Assert.Single(vm.Entries); // the half-written line is no JSON yet

        File.AppendAllText(path, """uest {Path}","Path":"/books"}""" + "\n" + """{"@t":"2026-12-20T10:00:02Z","@l":"Error","@mt":"Failed"}""" + "\n");
        Assert.Equal(2, await vm.PollAsync());
        Assert.Equal(["Started", "Request /books", "Failed"], vm.Entries.Select(e => e.Message));
        Assert.Equal([1, 2, 3], vm.Entries.Select(e => e.Line));

        File.AppendAllText(path, "System.InvalidOperationException: boom\n   at Shop.Run()\n");
        Assert.Equal(0, await vm.PollAsync());
        Assert.Contains("at Shop.Run()", vm.Entries[^1].Exception, StringComparison.Ordinal);
        Assert.Equal(0, await vm.PollAsync());
        Assert.Equal(3, vm.Entries.Count);
        Assert.Equal(1, vm.Levels.Single(l => l.Level == Toolbox.Core.LogLevel.Error).Count);

        // A complete last line without its end is shown, and not twice once the writer ends it.
        File.AppendAllText(path, """{"@t":"2026-12-20T10:00:03Z","@mt":"Last"}""");
        Assert.Equal(1, await vm.PollAsync());
        File.AppendAllText(path, "\n");
        await vm.PollAsync();
        Assert.Equal(4, vm.Entries.Count);

        // Truncated (a new run): read again from the start.
        File.WriteAllText(path, """{"@t":"2026-12-20T11:00:00Z","@mt":"Again"}""" + "\n");
        await vm.PollAsync();
        Assert.Equal(["Again"], vm.Entries.Select(e => e.Message));

        // Following on a timer.
        vm.FollowInterval = TimeSpan.FromMilliseconds(50);
        var appended = 0;
        vm.EntriesAppended += (_, _) => appended++;
        vm.Follow = true;
        File.AppendAllText(path, """{"@t":"2026-12-20T11:00:01Z","@mt":"Live"}""" + "\n");
        // The event comes just after the list has the new entries.
        await WaitUntil(() => vm.Entries.Count == 2 && appended > 0);
        vm.ClearCommand.Execute(null);
        Assert.False(vm.Follow);
        Assert.False(vm.CanFollow);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(25);
        }

        Assert.True(condition());
    }
}
