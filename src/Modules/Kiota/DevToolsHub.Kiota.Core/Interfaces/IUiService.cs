using DevToolsHub.Kiota.Core.Models;

namespace DevToolsHub.Kiota.Core.Interfaces;

public interface IUiService
{
    Task<string?> OpenFilePickerAsync(string title, string[] extensions);
    Task<string?> OpenFolderPickerAsync(string title);
    Task<bool> OpenFolderInFileManagerAsync(string path);
    Task CopyToClipboardAsync(string text);

    /// <summary>Asks before something that can't be undone; true when the user confirmed.</summary>
    Task<bool> ConfirmAsync(string title, string message, string confirm);

    /// <summary>
    /// Shows the endpoint picker, ticked from the current include/exclude patterns; returns the new patterns,
    /// or null when cancelled.
    /// </summary>
    Task<EndpointSelection?> PickEndpointsAsync(IReadOnlyList<EndpointNode> tree, EndpointSelection current);
}
