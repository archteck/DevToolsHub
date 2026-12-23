using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;

namespace DevToolsHub.Repos.UI;

/// <summary>Opens code in the editor of the user, for every tool that shows lines of it.</summary>
public static class CodeEditors
{
    /// <summary>Opens a source file in the editor picked in the stack trace tool, or in the first one installed.</summary>
    public static async Task OpenAtLineAsync(IToolHost host, string path, int line, Func<IReadOnlyList<CodeOpener>> findEditors)
    {
        ArgumentNullException.ThrowIfNull(host);
        var saved = host.Settings.Load(StackTraceViewModel.SettingsId, StackTraceJsonContext.Default.StackTraceToolSettings)?.Editor;
        var editors = await Task.Run(findEditors).ConfigureAwait(true);
        var editor = saved is null ? editors.Count > 0 ? editors[0] : null : editors.FirstOrDefault(e => e.Name == saved);
        if (!(editor?.Open(path, line) ?? await host.Dialogs.OpenInSystemAsync(path).ConfigureAwait(true)))
        {
            host.Notifier.ShowError($"Couldn't open {path}.");
        }
        else if (editor is null)
        {
            host.Notifier.ShowInfo($"Opened {Path.GetFileName(path)}: go to line {line}.");
        }
    }
}
