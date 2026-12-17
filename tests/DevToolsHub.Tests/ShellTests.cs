using DevToolsHub.Abstractions;
using DevToolsHub.Services;
using DevToolsHub.Toolbox.UI.ViewModels;
using DevToolsHub.ViewModels;
using ArchTeck.AppKit.Updates;

namespace DevToolsHub.Tests;

public sealed class ShellTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("devtoolshub-tests").FullName;

    private string SettingsPath => Path.Combine(_dir, "settings.json");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Module_ids_are_unique()
    {
        var ids = ModuleCatalog.All.Select(m => m.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Every_module_view_model_has_a_view()
    {
        var host = NewHost(new HubSettingsStore(SettingsPath));
        var locator = new ViewLocator();
        foreach (var module in ModuleCatalog.All)
        {
            var viewModel = module.CreateViewModel(host);
            Assert.True(locator.Match(viewModel), module.Id);
            var name = viewModel.GetType().FullName!.Replace("ViewModels.", "Views.", StringComparison.Ordinal)
                .Replace("ViewModel", "View", StringComparison.Ordinal);
            Assert.NotNull(viewModel.GetType().Assembly.GetType(name));
        }
    }

    [Fact]
    public void Settings_keep_one_section_per_module_and_the_shell()
    {
        var store = new HubSettingsStore(SettingsPath);
        store.SaveShell(new ShellSettings { Theme = "Dark", Favorites = ["password-generator"], LastToolId = "base64-file" });
        var host = NewHost(store);
        var vm = new PasswordGeneratorViewModel(host) { Length = 33 };
        Assert.Equal(33, vm.Passwords[0].Length);

        var reloaded = new HubSettingsStore(SettingsPath);
        var shell = reloaded.LoadShell();
        Assert.Equal("Dark", shell.Theme);
        Assert.Equal(["password-generator"], shell.Favorites);
        Assert.Equal(33, new PasswordGeneratorViewModel(NewHost(reloaded)).Length);
        var json = File.ReadAllText(SettingsPath);
        Assert.Contains("\"modules\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain(vm.Passwords[0], json, StringComparison.Ordinal);
    }

    [Fact]
    public void Broken_settings_file_falls_back_to_defaults()
    {
        File.WriteAllText(SettingsPath, "{ not json");
        var store = new HubSettingsStore(SettingsPath);
        Assert.Equal("System", store.LoadShell().Theme);
        Assert.Equal(20, new PasswordGeneratorViewModel(NewHost(store)).Length);
    }

    [Fact]
    public void Search_filters_by_title_description_and_keywords()
    {
        var vm = NewShell();
        vm.SearchText = "data uri";
        Assert.Equal(["base64-file"], vm.Tools.Select(t => t.Id));
        vm.SearchText = "nothing-like-this";
        Assert.True(vm.HasNoResults);
        vm.SearchText = string.Empty;
        Assert.Equal(ModuleCatalog.All.Count, vm.Tools.Count);
    }

    [Fact]
    public void Favourites_go_first_and_are_remembered()
    {
        var vm = NewShell();
        var passwords = vm.Tools.Single(t => t.Id == "password-generator");
        vm.ToggleFavoriteCommand.Execute(passwords);
        Assert.Same(passwords, vm.Tools[0]);
        Assert.Equal(MainWindowViewModel.FavoritesHeader, vm.Tools[0].Header);
        Assert.Contains("password-generator", new HubSettingsStore(SettingsPath).LoadShell().Favorites);
    }

    [Fact]
    public void A_tool_is_created_once_and_reopened()
    {
        var vm = NewShell();
        vm.SelectedTool = vm.Tools.Single(t => t.Id == "base64-file");
        var first = vm.CurrentTool;
        vm.SelectedTool = vm.Tools.Single(t => t.Id == "password-generator");
        vm.SelectedTool = vm.Tools.Single(t => t.Id == "base64-file");
        Assert.Same(first, vm.CurrentTool);
        Assert.Equal("base64-file", new HubSettingsStore(SettingsPath).LoadShell().LastToolId);
    }

    [Fact]
    public async Task Base64_tool_encodes_a_file_and_decodes_text()
    {
        var file = Path.Combine(_dir, "hello.txt");
        await File.WriteAllTextAsync(file, "hello", TestContext.Current.CancellationToken);
        var vm = new Base64FileViewModel(NewHost(new HubSettingsStore(SettingsPath)));
        await vm.LoadFileAsync(file);
        Assert.Equal("aGVsbG8=", vm.EncodedText);
        vm.AsDataUri = true;
        Assert.Equal("data:text/plain;base64,aGVsbG8=", vm.EncodedText);

        vm.DecodeInput = "aGVsbG8";
        Assert.False(vm.HasDecodeError);
        Assert.Equal(".txt", vm.DecodedType?.Extension);
        vm.DecodeInput = "not base64!";
        Assert.True(vm.HasDecodeError);
    }

    private MainWindowViewModel NewShell()
    {
        var store = new HubSettingsStore(SettingsPath);
        var vm = new MainWindowViewModel(ModuleCatalog.All, store, new NoUpdates());
        vm.Host = NewHost(store, vm);
        return vm;
    }

    private static ToolHost NewHost(ISettingsStore store, INotifier? notifier = null) =>
        new(store, new NoDialogs(), new MemoryClipboard(), notifier ?? new NoNotifier());

    private sealed class NoDialogs : IDialogService
    {
        public Task<string?> OpenFileAsync(string title, IReadOnlyList<FileFilter>? filters = null) => Task.FromResult<string?>(null);

        public Task<string?> SaveFileAsync(string title, string suggestedFileName, IReadOnlyList<FileFilter>? filters = null) => Task.FromResult<string?>(null);

        public Task<string?> PickFolderAsync(string title, string? startFolder = null) => Task.FromResult<string?>(null);
    }

    private sealed class MemoryClipboard : IClipboardService
    {
        private string? _text;

        public Task SetTextAsync(string text)
        {
            _text = text;
            return Task.CompletedTask;
        }

        public Task<string?> GetTextAsync() => Task.FromResult(_text);
    }

    private sealed class NoNotifier : INotifier
    {
        public void ShowInfo(string message)
        {
        }

        public void ShowError(string message)
        {
        }
    }

    private sealed class NoUpdates : IUpdateService
    {
        public Task<ReleaseInfo?> GetLatestReleaseAsync(CancellationToken ct = default) => Task.FromResult<ReleaseInfo?>(null);

        public bool IsUpdateAvailable(Version latest) => false;

        public Task<string> DownloadAssetAsync(string url, IProgress<double>? progress = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public string ExtractToNewFolder(string zipPath, string? versionLabel = null) => throw new NotSupportedException();

        public bool StartUpdaterAndExit(string extractedDir) => false;
    }
}
