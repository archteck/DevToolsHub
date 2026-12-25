namespace DevToolsHub.Abstractions;

/// <summary>Where a tool is listed in the hub's side bar, in this order.</summary>
public enum ToolGroup
{
    Repositories,
    GitHub,
    PackagesAndSdks,
    Configuration,
    BuildAndDiagnose,
    Upgrade,
    HttpAndApis,
    DataAndSql,
    EncodeAndConvert,
    Generate,
    Text,
}

/// <summary>
/// One tool of the hub. The shell lists it in the side bar and only calls <see cref="CreateViewModel"/>
/// the first time the user opens it; the view model is then kept while the app runs.
/// The view is found by convention: <c>XxxViewModel</c> is shown by <c>XxxView</c> in the same assembly.
/// </summary>
public interface IToolModule
{
    /// <summary>Stable id, used for settings and favourites: "base64-file", "secrets".</summary>
    string Id { get; }

    string Title { get; }

    /// <summary>One line shown under the title in the side bar and in search results.</summary>
    string Description { get; }

    ToolGroup Group { get; }

    /// <summary>The name of the tool's icon, one of those listed in <c>tools/icons/generate.py</c>: "GitRepos", "Json".</summary>
    string Icon { get; }

    /// <summary>Extra words for the search box.</summary>
    IReadOnlyList<string> Keywords { get; }

    object CreateViewModel(IToolHost host);
}

/// <summary>What the shell gives every module.</summary>
public interface IToolHost
{
    ISettingsStore Settings { get; }

    IDialogService Dialogs { get; }

    IClipboardService Clipboard { get; }

    INotifier Notifier { get; }

    /// <summary>Global keys and command-line commands.</summary>
    IGlobalShortcuts Shortcuts { get; }

    /// <summary>The folder of repositories that the scanning tools share.</summary>
    IWorkspace Workspace { get; }

    /// <summary>Takes the user to another tool, at what this one found.</summary>
    IToolOpener Tools { get; }
}

/// <summary>What a tool asks another one to show.</summary>
/// <param name="ToolId">The other tool's <see cref="IToolModule.Id"/>.</param>
/// <param name="Folder">The repository or folder it is about.</param>
/// <param name="Item">The package id, the file, or what the tool knows a finding by, in that folder; null for the folder itself. Never a value the tool found.</param>
/// <param name="Part">What to show in that item: the name of a setting in a file.</param>
public sealed record ToolTarget(string ToolId, string Folder, string? Item = null, string? Part = null);

public interface IToolOpener
{
    /// <summary>Opens the tool and hands it the target. Says so when the user turned the tool off.</summary>
    Task OpenAsync(ToolTarget target);

    /// <summary>Opens the tool with this text in it, as if the user had pasted it there. The text is only handed over, never kept.</summary>
    void OpenText(string toolId, string text);
}

/// <summary>For a tool that another one can open at a repository, a project or a package.</summary>
public interface IShowsTarget
{
    /// <summary>Shows the target, now or as soon as the scan in progress has it.</summary>
    Task ShowAsync(ToolTarget target);
}

/// <summary>
/// For a tool with work that can be lost (an unsaved file): the shell asks it before the window closes.
/// </summary>
public interface IClosingGuard
{
    /// <summary>False keeps the window open.</summary>
    Task<bool> CanCloseAsync();
}

/// <summary>
/// For a tool that takes a piece of text from the shell: "paste anything" opens the tool and hands
/// it what was on the clipboard, as if the user had pressed the tool's own Paste.
/// </summary>
public interface IAcceptsText
{
    void ReceiveText(string text);
}

/// <summary>For a tool that opens files: a file dropped anywhere on the window, or a path pasted, goes here.</summary>
public interface IAcceptsFiles
{
    /// <summary>Opens the files (most tools use the first one; a diff takes two).</summary>
    Task OpenFilesAsync(IReadOnlyList<string> paths);
}

/// <summary>
/// For a tool that can fill itself with a sample input, so a first-time user sees what it does:
/// the shell shows "Try an example" above it.
/// </summary>
public interface IHasExample
{
    /// <summary>False hides the button (a tool that has nothing to show as an example).</summary>
    bool HasExample { get; }

    void LoadExample();
}
