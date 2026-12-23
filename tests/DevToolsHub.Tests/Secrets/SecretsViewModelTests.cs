using DevToolsHub.Secrets.Core.Services;
using DevToolsHub.Secrets.UI.ViewModels;

namespace DevToolsHub.Tests.Secrets;

public sealed class SecretsViewModelTests : IDisposable
{
    private const string ApiId = "bookstore-api-0001";
    private const string WorkerId = "bookstore-worker-0002";
    private const string OrphanId = "old-experiment-0003";

    private readonly TempDir _temp = new();
    private readonly UserSecretsPaths _paths;
    private readonly string _repos;

    public SecretsViewModelTests()
    {
        _paths = new UserSecretsPaths(_temp.Create("usersecrets"));
        _repos = _temp.Create("repos");
        WriteProject("Bookstore.Api", ApiId);
        WriteProject("Bookstore.Worker", WorkerId);
        WriteProject("Bookstore.Tests", null);
        WriteSecrets(ApiId, """{ "ConnectionStrings": { "Bookstore": "Server=db;Password=not-a-real-secret" }, "Payments:ApiKey": "test-key" }""");
        WriteSecrets(OrphanId, """{ "Old": "value" }""");
    }

    public void Dispose() => _temp.Dispose();

    private string WriteProject(string name, string? id) => _temp.Write(Path.Combine("repos", name, name + ".csproj"),
        $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net11.0</TargetFramework>{(id is null ? string.Empty : $"\n    <UserSecretsId>{id}</UserSecretsId>")}\n  </PropertyGroup>\n</Project>\n");

    private void WriteSecrets(string id, string json)
    {
        Directory.CreateDirectory(_paths.GetStoreFolder(id));
        File.WriteAllText(_paths.GetSecretsPath(id), json);
    }

    private SecretsViewModel Create() =>
        new(TestHost.Create(Path.Combine(_temp.Root, "settings.json")), _paths, Path.Combine(_temp.Root, "no-legacy.json"));

    private async Task<SecretsViewModel> ScannedAsync()
    {
        var vm = Create();
        await vm.InitializeAsync();
        vm.ProjectRoot = _repos;
        await vm.ScanCommand.ExecuteAsync(null);
        return vm;
    }

    private static StoreItemViewModel Item(SecretsViewModel vm, string title) => vm.Stores.Single(s => s.Title == title);

    [Fact]
    public async Task AnotherToolOpensItAtAProject()
    {
        var project = Path.Combine(_repos, "Bookstore.Tests", "Bookstore.Tests.csproj");
        var vm = await ScannedAsync();
        await vm.ShowAsync(new Abstractions.ToolTarget("user-secrets", _repos, project));
        Assert.Equal("Bookstore.Tests", vm.SelectedStore?.Title);

        // Before the first scan, which picks it.
        var fresh = Create();
        await fresh.ShowAsync(new Abstractions.ToolTarget("user-secrets", _repos, project));
        await fresh.InitializeAsync();
        fresh.ProjectRoot = _repos;
        await fresh.ScanCommand.ExecuteAsync(null);
        Assert.Equal("Bookstore.Tests", fresh.SelectedStore?.Title);
        Assert.DoesNotContain("UserSecretsId", await File.ReadAllTextAsync(project, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ListsProjectsWithSecretsThenOtherStores()
    {
        var vm = await ScannedAsync();

        Assert.Equal(["Bookstore.Api", "Bookstore.Worker", OrphanId], vm.Stores.Select(s => s.Title));
        Assert.Equal("2 secrets", Item(vm, "Bookstore.Api").CountText);
        Assert.Equal("No secrets yet", Item(vm, "Bookstore.Worker").CountText);
        Assert.True(Item(vm, OrphanId).IsFirstOrphan);
        Assert.Equal("2 of 3 project(s) use user secrets; 1 other store(s).", vm.ScanSummary);

        vm.ShowAllProjects = true;
        Assert.Contains(vm.Stores, s => s.Title == "Bookstore.Tests");

        vm.StoreFilter = "worker";
        Assert.Equal(["Bookstore.Worker"], vm.Stores.Select(s => s.Title));
    }

    [Fact]
    public async Task HidesStoresOfProjectsNotInTheFolderAndRemembers()
    {
        var vm = await ScannedAsync();

        vm.ShowOtherStores = false;

        Assert.Equal(["Bookstore.Api", "Bookstore.Worker"], vm.Stores.Select(s => s.Title));

        var again = Create();
        await again.InitializeAsync();
        Assert.False(again.ShowOtherStores);
        Assert.DoesNotContain(again.Stores, s => s.IsOrphan);

        again.ShowOtherStores = true;
        Assert.Contains(again.Stores, s => s.Title == OrphanId);
    }

    [Fact]
    public async Task OpensWithValuesHidden()
    {
        var vm = await ScannedAsync();

        vm.SelectedStore = Item(vm, "Bookstore.Api");

        Assert.True(vm.CanEdit);
        Assert.Equal(["ConnectionStrings:Bookstore", "Payments:ApiKey"], vm.Entries.Select(e => e.Key));
        Assert.All(vm.Entries, e => Assert.False(e.IsRevealed));
        Assert.False(vm.IsDirty);

        vm.ShowValues = true;
        Assert.All(vm.Entries, e => Assert.True(e.IsRevealed));
    }

    [Fact]
    public async Task EditsAndSaves()
    {
        var vm = await ScannedAsync();
        vm.SelectedStore = Item(vm, "Bookstore.Api");

        vm.Entries[1].Value = "rotated-key";
        vm.NewKey = "Mail:Password";
        vm.NewValue = "also-not-real";
        vm.AddSecretCommand.Execute(null);
        vm.RemoveSecretCommand.Execute(vm.Entries[0]);
        Assert.True(vm.IsDirty);
        Assert.True(vm.CanSave);

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.False(vm.IsDirty);
        Assert.Equal(
            [new("Payments:ApiKey", "rotated-key"), new("Mail:Password", "also-not-real")],
            SecretsFile.Load(_paths.GetSecretsPath(ApiId)).Entries);
        Assert.Equal(2, Item(vm, "Bookstore.Api").SecretCount);
    }

    [Fact]
    public async Task UndoingAnEditIsNotDirty()
    {
        var vm = await ScannedAsync();
        vm.SelectedStore = Item(vm, "Bookstore.Api");

        vm.Entries[0].Value = "changed";
        Assert.True(vm.IsDirty);
        vm.Entries[0].Value = "Server=db;Password=not-a-real-secret";
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task DuplicateNamesBlockSaving()
    {
        var vm = await ScannedAsync();
        vm.SelectedStore = Item(vm, "Bookstore.Api");

        vm.Entries[1].Key = "connectionstrings:bookstore";

        Assert.NotNull(vm.ValidationError);
        Assert.False(vm.CanSave);
    }

    [Fact]
    public async Task AddingAnExistingNameReplacesItsValue()
    {
        var vm = await ScannedAsync();
        vm.SelectedStore = Item(vm, "Bookstore.Api");

        vm.NewKey = "payments:apikey";
        vm.NewValue = "new";
        vm.AddSecretCommand.Execute(null);

        Assert.Equal(2, vm.Entries.Count);
        Assert.Equal("new", vm.Entries[1].Value);
    }

    [Fact]
    public async Task FirstSaveCreatesTheStore()
    {
        var vm = await ScannedAsync();
        vm.SelectedStore = Item(vm, "Bookstore.Worker");

        vm.NewKey = "Queue:Password";
        vm.NewValue = "x";
        vm.AddSecretCommand.Execute(null);
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal("1 secret", Item(vm, "Bookstore.Worker").CountText);
        Assert.True(File.Exists(_paths.GetSecretsPath(WorkerId)));
    }

    [Theory]
    [InlineData(UnsavedChoice.Cancel)]
    [InlineData(UnsavedChoice.Discard)]
    [InlineData(UnsavedChoice.Save)]
    public async Task AsksBeforeLeavingUnsavedChanges(UnsavedChoice choice)
    {
        var vm = await ScannedAsync();
        var asked = 0;
        vm.AskUnsaved = _ =>
        {
            asked++;
            return Task.FromResult(choice);
        };
        var api = Item(vm, "Bookstore.Api");
        vm.SelectedStore = api;
        vm.Entries[0].Value = "edited";

        vm.SelectedStore = Item(vm, "Bookstore.Worker");

        Assert.Equal(1, asked);
        var saved = SecretsFile.Load(_paths.GetSecretsPath(ApiId)).Entries[0].Value;
        if (choice == UnsavedChoice.Cancel)
        {
            Assert.Same(api, vm.SelectedStore);
            Assert.Same(api, vm.OpenStore);
            Assert.True(vm.IsDirty);
            Assert.Equal("Server=db;Password=not-a-real-secret", saved);
        }
        else
        {
            Assert.Equal("Bookstore.Worker", vm.OpenStore?.Title);
            Assert.False(vm.IsDirty);
            Assert.Equal(choice == UnsavedChoice.Save ? "edited" : "Server=db;Password=not-a-real-secret", saved);
        }
    }

    [Fact]
    public async Task AsksBeforeOverwritingAFileChangedOnDisk()
    {
        var vm = await ScannedAsync();
        vm.SelectedStore = Item(vm, "Bookstore.Api");
        vm.Entries[0].Value = "mine";
        WriteSecrets(ApiId, """{ "Someone": "else" }""");
        vm.Confirm = (_, _, _) => Task.FromResult(false);

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.True(vm.IsDirty);
        Assert.Equal("Someone", SecretsFile.Load(_paths.GetSecretsPath(ApiId)).Entries.Single().Key);

        vm.Confirm = (_, _, _) => Task.FromResult(true);
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.False(vm.IsDirty);
        Assert.Equal("mine", SecretsFile.Load(_paths.GetSecretsPath(ApiId)).Entries[0].Value);
    }

    [Fact]
    public async Task EnablesUserSecretsForAProject()
    {
        var vm = await ScannedAsync();
        vm.ShowAllProjects = true;
        vm.SelectedStore = Item(vm, "Bookstore.Tests");
        Assert.True(vm.NeedsUserSecretsId);
        Assert.False(vm.CanEdit);
        vm.Confirm = (_, _, _) => Task.FromResult(true);

        await vm.EnableUserSecretsCommand.ExecuteAsync(null);

        var item = Item(vm, "Bookstore.Tests");
        Assert.True(Guid.TryParse(item.UserSecretsId, out _));
        Assert.Same(item, vm.OpenStore);
        Assert.True(vm.CanEdit);
        Assert.False(vm.NeedsUserSecretsId);
        Assert.Contains("<UserSecretsId>", File.ReadAllText(item.Project!.ProjectPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeletesAnOrphanStoreAfterConfirming()
    {
        var vm = await ScannedAsync();
        vm.SelectedStore = Item(vm, OrphanId);
        vm.Confirm = (_, _, _) => Task.FromResult(false);
        await vm.DeleteStoreCommand.ExecuteAsync(null);
        Assert.True(Directory.Exists(_paths.GetStoreFolder(OrphanId)));

        vm.Confirm = (_, _, _) => Task.FromResult(true);
        await vm.DeleteStoreCommand.ExecuteAsync(null);

        Assert.False(Directory.Exists(_paths.GetStoreFolder(OrphanId)));
        Assert.DoesNotContain(vm.Stores, s => s.Title == OrphanId);
        Assert.Null(vm.OpenStore);
    }

    [Fact]
    public async Task ProjectStoresCannotBeDeleted()
    {
        var vm = await ScannedAsync();
        vm.SelectedStore = Item(vm, "Bookstore.Api");
        vm.Confirm = (_, _, _) => Task.FromResult(true);

        await vm.DeleteStoreCommand.ExecuteAsync(null);

        Assert.True(File.Exists(_paths.GetSecretsPath(ApiId)));
    }

    [Fact]
    public async Task RemembersFolderAndStoreButNoValues()
    {
        var vm = await ScannedAsync();
        vm.SelectedStore = Item(vm, "Bookstore.Api");

        var settings = File.ReadAllText(Path.Combine(_temp.Root, "settings.json"));
        Assert.DoesNotContain("not-a-real-secret", settings, StringComparison.Ordinal);

        var again = Create();
        await again.InitializeAsync();
        Assert.Equal(_repos, again.ProjectRoot);
        Assert.Equal("Bookstore.Api", again.OpenStore?.Title);
    }

    [Fact]
    public async Task SharedIdsAreFlagged()
    {
        WriteProject("Bookstore.Admin", ApiId);
        var vm = await ScannedAsync();

        Assert.Equal("Shared with 1 other project", Item(vm, "Bookstore.Admin").SharedText);
        Assert.Equal("Shared with 1 other project", Item(vm, "Bookstore.Api").SharedText);
    }

}
