using Avalonia.Controls;
using DevToolsHub.Abstractions;
using DevToolsHub.Kiota.Core.Interfaces;
using DevToolsHub.Kiota.Core.Models;
using DevToolsHub.Kiota.UI.ViewModels;
using DevToolsHub.Kiota.UI.Views;

namespace DevToolsHub.Kiota.UI.Services;

/// <summary>The tool's pickers, clipboard and endpoint picker, through the hub.</summary>
internal sealed class HubUiService(IToolHost host) : IUiService
{
    /// <summary>The window that owns the endpoint picker; set by the view when it is shown.</summary>
    public Func<Window?>? Owner { get; set; }

    public Task<string?> OpenFilePickerAsync(string title, string[] extensions)
        => host.Dialogs.OpenFileAsync(title, [new FileFilter("OpenAPI description", extensions)]);

    public Task<string?> OpenFolderPickerAsync(string title) => host.Dialogs.PickFolderAsync(title);

    public Task<bool> OpenFolderInFileManagerAsync(string path) => host.Dialogs.OpenInSystemAsync(path);

    public Task CopyToClipboardAsync(string text) => host.Clipboard.SetTextAsync(text);

    public Task<bool> ConfirmAsync(string title, string message, string confirm) => host.Dialogs.ConfirmAsync(title, message, confirm);

    public async Task<EndpointSelection?> PickEndpointsAsync(IReadOnlyList<EndpointNode> tree, EndpointSelection current)
    {
        if (Owner?.Invoke() is not { } owner)
        {
            return null;
        }

        var vm = new EndpointPickerViewModel(tree, current.IncludePaths, current.ExcludePaths);
        var window = new EndpointPickerWindow { DataContext = vm };
        var accepted = await window.ShowDialog<bool>(owner);
        return accepted ? vm.BuildSelection() : null;
    }
}
