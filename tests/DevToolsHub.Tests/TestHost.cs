using DevToolsHub.Abstractions;
using DevToolsHub.Services;

namespace DevToolsHub.Tests;

/// <summary>A tool host for tests: real settings file, no dialogs, an in-memory clipboard, notes kept in a list.</summary>
internal static class TestHost
{
    public static ToolHost Create(string settingsPath, INotifier? notifier = null) =>
        Create(new HubSettingsStore(settingsPath), notifier);

    /// <summary>A host whose settings file is a new path in the temp folder (written only if a tool saves).</summary>
    public static ToolHost Memory() => Create(Path.Combine(Path.GetTempPath(), $"devtoolshub-test-{Guid.NewGuid():N}.json"));

    /// <summary>A host that answers what the tools ask, and keeps where they sent the user.</summary>
    public static ToolHost Answering(out Answers dialogs, out OpenedTools opened, int answer = 0)
    {
        dialogs = new Answers { Answer = answer };
        opened = new OpenedTools();
        var settings = new HubSettingsStore(Path.Combine(Path.GetTempPath(), $"devtoolshub-test-{Guid.NewGuid():N}.json"));
        return new ToolHost(settings, dialogs, new MemoryClipboard(), new ListNotifier(), new FakeShortcuts(), tools: opened);
    }

    public sealed class OpenedTools : IToolOpener
    {
        public List<ToolTarget> Targets { get; } = [];

        public Task OpenAsync(ToolTarget target)
        {
            Assert.Contains(ModuleCatalog.All, m => m.Id == target.ToolId);
            Targets.Add(target);
            return Task.CompletedTask;
        }

        public List<(string ToolId, string Text)> Texts { get; } = [];

        public void OpenText(string toolId, string text)
        {
            Assert.Contains(ModuleCatalog.All, m => m.Id == toolId);
            Texts.Add((toolId, text));
        }
    }

    /// <summary>Presses the button <see cref="Answer"/> of every question, and keeps what was asked.</summary>
    public sealed class Answers : IDialogService
    {
        private readonly NoDialogs _none = new();

        public int Answer { get; set; }

        public List<string> Asked { get; } = [];

        public Task<string?> OpenFileAsync(string title, IReadOnlyList<FileFilter>? filters = null) => _none.OpenFileAsync(title, filters);

        public Task<string?> SaveFileAsync(string title, string suggestedFileName, IReadOnlyList<FileFilter>? filters = null) => _none.SaveFileAsync(title, suggestedFileName, filters);

        public Task<string?> PickFolderAsync(string title, string? startFolder = null) => _none.PickFolderAsync(title, startFolder);

        public Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> buttons, int defaultIndex = 0, int accentIndex = 0)
        {
            Asked.Add($"{title} {message} [{string.Join(", ", buttons)}]");
            return Task.FromResult(Answer);
        }

        public Task<bool> OpenInSystemAsync(string path) => _none.OpenInSystemAsync(path);
    }

    public static ToolHost Create(ISettingsStore store, INotifier? notifier = null) =>
        new(store, new NoDialogs(), new MemoryClipboard(), notifier ?? new ListNotifier(), new FakeShortcuts());

    /// <summary>Records the registrations; <see cref="Run"/> plays a command as if its key was pressed.</summary>
    public sealed class FakeShortcuts : IGlobalShortcuts
    {
        public Dictionary<string, Action> Commands { get; } = [];

        public string? GlobalKeysUnavailableReason => null;

        public string CommandLineFor(string command) => "DevToolsHub --run " + command;

        public Task<ShortcutRegistration> RegisterAsync(string command, string gesture, Action action)
        {
            Commands[command] = action;
            return Task.FromResult(new ShortcutRegistration(command, gesture, true, null, () => Commands.Remove(command)));
        }

        public void Run(string command) => Commands[command]();
    }

    public sealed class NoDialogs : IDialogService
    {
        public Task<string?> OpenFileAsync(string title, IReadOnlyList<FileFilter>? filters = null) => Task.FromResult<string?>(null);

        public Task<string?> SaveFileAsync(string title, string suggestedFileName, IReadOnlyList<FileFilter>? filters = null) => Task.FromResult<string?>(null);

        public Task<string?> PickFolderAsync(string title, string? startFolder = null) => Task.FromResult<string?>(null);

        public Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> buttons, int defaultIndex = 0, int accentIndex = 0) =>
            Task.FromResult(-1);

        public Task<bool> OpenInSystemAsync(string path) => Task.FromResult(false);
    }

    public sealed class MemoryClipboard : IClipboardService
    {
        public string? Text { get; private set; }

        public Task SetTextAsync(string text)
        {
            Text = text;
            return Task.CompletedTask;
        }

        public Task<string?> GetTextAsync() => Task.FromResult(Text);
    }

    public sealed class ListNotifier : INotifier
    {
        public List<string> Messages { get; } = [];

        public void ShowInfo(string message) => Messages.Add(message);

        public void ShowError(string message) => Messages.Add(message);
    }
}
