using CommunityToolkit.Mvvm.ComponentModel;
using DevToolsHub.DotnetEnv.Core.Models;

namespace DevToolsHub.DotnetEnv.UI.ViewModels;

public sealed partial class RuntimeItemViewModel(InstalledRuntime runtime) : ObservableObject
{
    public InstalledRuntime Runtime { get; } = runtime;

    public string Name => Runtime.DisplayName;

    public string Version => Runtime.Version.ToString();

    public string Directory => Runtime.Directory;

    [ObservableProperty] private bool _isSelected;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsSuperseded))]
    private DotnetVersion? _supersededBy;

    public bool IsSuperseded => SupersededBy is not null;

    /// <summary>
    /// Apps roll forward to the newest patch of their runtime channel, so an older patch next to a newer one
    /// is no longer used by anything.
    /// </summary>
    public string StatusText => SupersededBy is null
        ? (Runtime.Version.IsPrerelease ? "preview" : string.Empty)
        : $"superseded by {SupersededBy}";
}
