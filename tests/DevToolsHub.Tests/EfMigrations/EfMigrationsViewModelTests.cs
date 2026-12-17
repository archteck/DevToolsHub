using DevToolsHub.EfMigrations.Core.Models;
using DevToolsHub.EfMigrations.Core.Services;
using DevToolsHub.EfMigrations.UI.ViewModels;

namespace DevToolsHub.Tests.EfMigrations;

public sealed class EfMigrationsViewModelTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly string _repos;
    private readonly string _settingsPath;
    private readonly FakeRunner _runner = new();

    public EfMigrationsViewModelTests()
    {
        _repos = _temp.Create("repos");
        SampleRepo.Create(_temp, "repos");
        _settingsPath = Path.Combine(_temp.Root, "settings.json");
    }

    public void Dispose() => _temp.Dispose();

    private EfMigrationsViewModel Create() =>
        new(TestHost.Create(_settingsPath), _runner, post: a => a(), legacySettingsPath: Path.Combine(_temp.Root, "no-legacy.json"));

    private async Task<EfMigrationsViewModel> OpenedAsync(string context = "BookstoreContext")
    {
        var vm = Create();
        vm.Confirm = (_, _, _) => Task.FromResult(true);
        await vm.InitializeAsync();
        vm.ProjectRoot = _repos;
        await vm.ScanCommand.ExecuteAsync(null);
        vm.SelectedContext = vm.Contexts.Single(c => c.Title == context);
        await _runner.Idle();
        return vm;
    }

    private static string ListJson(params (string Id, bool? Applied)[] items) =>
        "[" + string.Join(",", items.Select(i =>
            $$"""{"id":"{{i.Id}}","name":"{{i.Id[15..]}}","safeName":"{{i.Id[15..]}}","applied":{{(i.Applied is null ? "null" : i.Applied.Value ? "true" : "false")}}}""")) + "]";

    [Fact]
    public async Task Lists_contexts_and_opens_one_with_the_app_as_startup()
    {
        var vm = await OpenedAsync();

        Assert.Equal(["BookstoreContext", "ReportingContext"], vm.Contexts.Select(c => c.Title));
        Assert.Equal("2 migrations", vm.Contexts[0].CountText);
        Assert.Equal(["InitialCreate", "AddBookIsbn"], vm.Migrations.Select(m => m.Name));
        Assert.All(vm.Migrations, m => Assert.Equal(MigrationState.Unknown, m.State));
        Assert.Equal("Bookstore.Api", vm.SelectedStartup?.Name);
        Assert.Null(vm.StartupWarning);
        Assert.Contains("EF Core 9.0.4", vm.ContextDetails, StringComparison.Ordinal);
        Assert.Equal("dotnet-ef 10.0.1", vm.ToolText);
        Assert.True(vm.CanRun);
    }

    [Fact]
    public async Task Check_database_marks_applied_and_pending()
    {
        var vm = await OpenedAsync();
        _runner.Respond("migrations list", 0, ListJson((SampleRepo.FirstId, true), (SampleRepo.SecondId, false)));

        await vm.CheckDatabaseCommand.ExecuteAsync(null);

        Assert.Equal([MigrationState.Applied, MigrationState.Pending], vm.Migrations.Select(m => m.State));
        Assert.Equal("1 migration(s) not applied to the database yet.", vm.StatusMessage);
        Assert.Contains("1 APPLIED", vm.MigrationsSummary, StringComparison.Ordinal);
        Assert.Contains(vm.Log, l => l.IsCommand && l.Text.Contains("migrations list", StringComparison.Ordinal));
        Assert.Contains(vm.Log, l => l.Text == $"pending  {SampleRepo.SecondId}");
        Assert.Equal(SampleRepo.FirstId, vm.ScriptFrom?.Value); // script of what's pending
    }

    [Fact]
    public async Task Unreachable_database_leaves_states_unknown()
    {
        var vm = await OpenedAsync();
        _runner.Respond("migrations list", 0, ListJson((SampleRepo.FirstId, null), (SampleRepo.SecondId, null)));

        await vm.CheckDatabaseCommand.ExecuteAsync(null);

        Assert.All(vm.Migrations, m => Assert.Equal(MigrationState.Unknown, m.State));
        Assert.StartsWith("Couldn't reach the database", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_command_shows_its_first_error()
    {
        var vm = await OpenedAsync();
        _runner.Respond("migrations list", 1, null, "error:   Build failed. Use dotnet build to see the errors.");

        await vm.CheckDatabaseCommand.ExecuteAsync(null);

        Assert.Equal("List migrations failed: Build failed. Use dotnet build to see the errors.", vm.StatusMessage);
        Assert.Contains(vm.Log, l => l.IsError);
    }

    [Fact]
    public async Task Update_to_an_older_migration_says_what_it_reverts()
    {
        var vm = await OpenedAsync();
        _runner.Respond("migrations list", 0, ListJson((SampleRepo.FirstId, true), (SampleRepo.SecondId, true)));
        await vm.CheckDatabaseCommand.ExecuteAsync(null);
        string? asked = null;
        vm.Confirm = (_, message, _) =>
        {
            asked = message;
            return Task.FromResult(false);
        };
        vm.SelectedMigration = vm.Migrations[0];

        await vm.UpdateToSelectedCommand.ExecuteAsync(null);

        Assert.StartsWith("Revert 1 migration(s): AddBookIsbn?", asked, StringComparison.Ordinal);
        Assert.Contains("Bookstore.Api", asked, StringComparison.Ordinal);
        Assert.DoesNotContain(_runner.Commands, c => c.Arguments.Contains("update"));
    }

    [Fact]
    public async Task Update_runs_then_checks_the_database_without_building_again()
    {
        var vm = await OpenedAsync();
        _runner.Respond("migrations list", 0, ListJson((SampleRepo.FirstId, true), (SampleRepo.SecondId, true)));

        await vm.UpdateToLatestCommand.ExecuteAsync(null);

        var update = Assert.Single(_runner.Commands, c => c.Arguments.Contains("update"));
        Assert.DoesNotContain("--no-build", update.Arguments);
        var check = _runner.Commands.Last();
        Assert.Contains("list", check.Arguments);
        Assert.Contains("--no-build", check.Arguments);
        Assert.Equal("The database is up to date.", vm.StatusMessage);
    }

    [Fact]
    public async Task Removing_an_applied_migration_reverts_it_with_force()
    {
        var vm = await OpenedAsync();
        _runner.Respond("migrations list", 0, ListJson((SampleRepo.FirstId, true), (SampleRepo.SecondId, true)));
        await vm.CheckDatabaseCommand.ExecuteAsync(null);

        await vm.RemoveLastMigrationCommand.ExecuteAsync(null);

        Assert.Contains(_runner.Commands, c => c.Arguments.Contains("remove") && c.Arguments.Contains("--force"));
    }

    [Fact]
    public async Task Adding_a_migration_rescans_and_marks_it_pending()
    {
        var vm = await OpenedAsync();
        _runner.Respond("migrations list", 0, ListJson((SampleRepo.FirstId, true), (SampleRepo.SecondId, true)));
        await vm.CheckDatabaseCommand.ExecuteAsync(null);
        const string newId = "20250404101010_AddPrice";
        _runner.OnRun = c =>
        {
            if (c.Arguments.Contains("add"))
            {
                SampleRepo.Migration(_temp, "repos/Bookstore/src/Bookstore.Data/Migrations", newId, "BookstoreContext");
            }
        };

        vm.NewMigrationName = "Add Price";
        Assert.NotNull(vm.NewMigrationError);
        vm.NewMigrationName = "AddPrice";
        Assert.Null(vm.NewMigrationError);
        await vm.AddMigrationCommand.ExecuteAsync(null);

        Assert.Equal(["InitialCreate", "AddBookIsbn", "AddPrice"], vm.Migrations.Select(m => m.Name));
        Assert.Equal([MigrationState.Applied, MigrationState.Applied, MigrationState.Pending], vm.Migrations.Select(m => m.State));
        Assert.Equal("AddPrice", vm.SelectedMigration?.Name);
        Assert.Contains("public partial class AddPrice", vm.MigrationCode, StringComparison.Ordinal);
        Assert.Equal(string.Empty, vm.NewMigrationName);
        Assert.Equal(EfMigrationsViewModel.CodeTab, vm.SelectedTab);
    }

    [Fact]
    public async Task Script_is_read_from_the_output_file()
    {
        var vm = await OpenedAsync();
        _runner.OnRun = c =>
        {
            if (c.Arguments.Contains("script"))
            {
                var output = c.Arguments[c.Arguments.ToList().IndexOf("--output") + 1];
                File.WriteAllText(output, "CREATE TABLE \"Books\" (\"Id\" INTEGER);\n");
            }
        };
        vm.ScriptFrom = vm.ScriptFromPoints[1];

        await vm.GenerateScriptCommand.ExecuteAsync(null);

        var script = _runner.Commands.Last();
        Assert.Equal(["migrations", "script", SampleRepo.FirstId, "--idempotent"], script.Arguments.Skip(1).Take(4));
        Assert.StartsWith("CREATE TABLE", vm.ScriptText, StringComparison.Ordinal);
        Assert.Equal(EfMigrationsViewModel.ScriptTab, vm.SelectedTab);
    }

    [Fact]
    public async Task Missing_tool_blocks_commands_and_offers_install()
    {
        _runner.Respond("ef --version", 1, null, "Could not execute because the specified command or file was not found.");
        var vm = await OpenedAsync();

        Assert.True(vm.ToolMissing);
        Assert.False(vm.CanRun);
        Assert.StartsWith("dotnet-ef isn't installed", vm.ToolText, StringComparison.Ordinal);

        _runner.Respond("ef --version", 0, null, "10.0.1");
        await vm.InstallToolCommand.ExecuteAsync(null);

        Assert.Contains(_runner.Commands, c => c.Arguments.SequenceEqual(["tool", "install", "--global", "dotnet-ef"]));
        Assert.False(vm.ToolMissing);
    }

    [Fact]
    public async Task Installed_global_tool_that_does_not_run_is_not_offered_as_missing()
    {
        _runner.Respond("ef --version", 1, null, "You must install or update .NET to run this application.");
        _runner.Respond("tool list --global", 0, null,
            "Package Id      Version      Commands", "--------------------------------------", "dotnet-ef       11.0.1       dotnet-ef");
        var vm = await OpenedAsync();

        Assert.True(vm.ToolMissing);
        Assert.True(vm.ToolBroken);
        Assert.Equal("Reinstall dotnet-ef", vm.InstallToolLabel);
        Assert.StartsWith("dotnet-ef 11.0.1 is installed as a global tool, but dotnet ef doesn't run: it needs a .NET runtime", vm.ToolText, StringComparison.Ordinal);
        Assert.Contains(vm.Log, l => l.Text.Contains("You must install or update .NET", StringComparison.Ordinal));

        _runner.Respond("ef --version", 0, null, "11.0.1");
        await vm.InstallToolCommand.ExecuteAsync(null);

        Assert.Contains(_runner.Commands, c => c.Arguments.SequenceEqual(["tool", "update", "--global", "dotnet-ef"]));
        Assert.DoesNotContain(_runner.Commands, c => c.Arguments.SequenceEqual(["tool", "install", "--global", "dotnet-ef"]));
        Assert.False(vm.ToolMissing);
    }

    [Fact]
    public async Task Already_installed_counts_as_installed()
    {
        _runner.Respond("ef --version", 1, null, "Could not execute because the specified command or file was not found.");
        var vm = await OpenedAsync();
        Assert.False(vm.ToolBroken);

        _runner.Respond("tool install", 1, null, "Tool 'dotnet-ef' is already installed.");
        _runner.Respond("ef --version", 0, null, "11.0.1");
        await vm.InstallToolCommand.ExecuteAsync(null);

        Assert.False(vm.ToolMissing);
        Assert.Equal("dotnet-ef 11.0.1", vm.ToolText);
    }

    [Fact]
    public async Task Remembers_startup_and_environment_but_never_the_connection()
    {
        var vm = await OpenedAsync();
        vm.EnvironmentName = "Staging";
        vm.Connection = "Server=db;Password=not-a-real-password";
        _runner.Respond("migrations list", 0, ListJson());
        await vm.CheckDatabaseCommand.ExecuteAsync(null);

        var settings = await File.ReadAllTextAsync(_settingsPath, TestContext.Current.CancellationToken);
        Assert.DoesNotContain("not-a-real-password", settings, StringComparison.Ordinal);
        Assert.Contains("Staging", settings, StringComparison.Ordinal);
        Assert.DoesNotContain(vm.Log, l => l.Text.Contains("not-a-real-password", StringComparison.Ordinal));
        Assert.Contains("Server=db;Password=not-a-real-password", _runner.Commands.Last().Arguments);
        Assert.Equal("Staging", _runner.Commands.Last().Environment["ASPNETCORE_ENVIRONMENT"]);

        var again = Create();
        await again.InitializeAsync();
        await _runner.Idle();
        Assert.Equal("BookstoreContext", again.OpenContext?.Title);
        Assert.Equal("Staging", again.EnvironmentName);
        Assert.Null(again.Connection);
    }

    private sealed class FakeRunner : IEfRunner
    {
        private readonly Dictionary<string, (int Exit, string? Json, string[] Lines)> _responses = new()
        {
            ["ef --version"] = (0, null, ["Entity Framework Core .NET Command-line Tools", "10.0.1"]),
        };

        private Task _last = Task.CompletedTask;

        public List<EfCommand> Commands { get; } = [];

        public Action<EfCommand>? OnRun { get; set; }

        public void Respond(string match, int exit, string? json, params string[] lines) => _responses[match] = (exit, json, lines);

        public Task Idle() => _last;

        public Task<RunResult> RunAsync(EfCommand command, Action<OutputLine>? onLine = null, CancellationToken ct = default)
        {
            Commands.Add(command);
            OnRun?.Invoke(command);
            var text = string.Join(' ', command.Arguments);
            var (exit, json, raw) = _responses.FirstOrDefault(r => text.Contains(r.Key, StringComparison.Ordinal)).Value;
            var lines = (raw ?? []).Select(l => EfOutput.ParseLine(l, exit != 0 && !l.Contains(':', StringComparison.Ordinal))).ToList();
            if (json is not null)
            {
                lines.Add(new OutputLine(OutputLevel.Data, json));
            }

            foreach (var line in lines)
            {
                onLine?.Invoke(line);
            }

            var task = Task.FromResult(new RunResult(exit, lines, false));
            _last = task;
            return task;
        }
    }
}
