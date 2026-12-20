using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;

namespace DevToolsHub.Toolbox.UI.ViewModels;

/// <summary>What the text tools share: the host and a Copy command for any piece of text.</summary>
public abstract partial class SmallToolViewModel(IToolHost host) : ObservableObject, IAcceptsText, IHasExample
{
    protected IToolHost Host { get; } = host;

    [RelayCommand]
    private async Task CopyAsync(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        await Host.Clipboard.SetTextAsync(text).ConfigureAwait(true);
        Host.Notifier.ShowInfo(text.Length > 60 ? $"Copied {text.Length:N0} characters." : $"Copied {text}");
    }

    [RelayCommand]
    private async Task PasteAsync()
    {
        var text = await Host.Clipboard.GetTextAsync().ConfigureAwait(true);
        if (!string.IsNullOrEmpty(text))
        {
            OnPaste(text);
        }
    }

    public void ReceiveText(string text) => OnPaste(text);

    public bool HasExample => Example is not null || HasCustomExample;

    /// <summary>The sample that "Try an example" pastes into the tool; null when it has none.</summary>
    protected virtual string? Example => null;

    /// <summary>True for a tool that overrides <see cref="LoadExample"/> to fill several boxes.</summary>
    protected virtual bool HasCustomExample => false;

    public virtual void LoadExample()
    {
        if (Example is { } example)
        {
            OnPaste(example);
        }
    }

    protected abstract void OnPaste(string text);
}
