using CommunityToolkit.Mvvm.ComponentModel;
using DevToolsHub.DotnetEnv.Core.Models;

namespace DevToolsHub.DotnetEnv.UI.ViewModels;

public sealed partial class SdkItemViewModel(InstalledSdk sdk) : ObservableObject
{
    public InstalledSdk Sdk { get; } = sdk;

    public string Version => Sdk.Version.ToString();

    public string FeatureBand => Sdk.Version.FeatureBandLabel;

    public string Directory => Sdk.Directory;

    [ObservableProperty] private bool _isSelected;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsRemovalCandidate))]
    private bool _isDefault;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsSuperseded), nameof(IsRemovalCandidate))]
    private DotnetVersion? _supersededBy;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsInUse), nameof(IsRemovalCandidate))]
    private IReadOnlyList<string> _usedBy = [];

    public bool IsSuperseded => SupersededBy is not null;

    public bool IsInUse => UsedBy.Count > 0;

    /// <summary>Safe to suggest for removal: a newer patch of the same band exists and nothing scanned needs it.</summary>
    public bool IsRemovalCandidate => IsSuperseded && !IsInUse && !IsDefault;

    public string StatusText
    {
        get
        {
            var parts = new List<string>();
            if (IsDefault)
            {
                parts.Add("default");
            }

            if (IsInUse)
            {
                parts.Add(UsedBy.Count == 1 ? "used by 1 global.json" : $"used by {UsedBy.Count} global.json");
            }

            if (SupersededBy is not null)
            {
                parts.Add($"superseded by {SupersededBy}");
            }

            if (Sdk.Version.IsPrerelease)
            {
                parts.Add("preview");
            }

            return string.Join(" · ", parts);
        }
    }

    public string UsedByTooltip => IsInUse ? string.Join(Environment.NewLine, UsedBy) : "No scanned global.json resolves to this SDK.";

    partial void OnUsedByChanged(IReadOnlyList<string> value) => OnPropertyChanged(nameof(UsedByTooltip));
}
