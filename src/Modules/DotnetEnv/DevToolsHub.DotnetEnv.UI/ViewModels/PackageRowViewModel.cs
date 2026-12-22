using CommunityToolkit.Mvvm.ComponentModel;
using DevToolsHub.DotnetEnv.Core.Models;
using DevToolsHub.Packages.Core.Models;

namespace DevToolsHub.DotnetEnv.UI.ViewModels;

public enum PackageState
{
    Checking,
    UpToDate,
    Outdated,

    /// <summary>The feeds couldn't be asked, or don't have it.</summary>
    Unknown,

    /// <summary>Templates installed from a file.</summary>
    Local,
    Updating,
    Updated,
    Failed,
}

/// <summary>A global tool or a template package in the list.</summary>
public sealed partial class PackageRowViewModel(InstalledPackage package, bool isSelected, Action<PackageRowViewModel> selectionChanged) : ObservableObject
{
    public InstalledPackage Package { get; } = package;

    public string Id => Package.Id;

    public string Installed => Package.Version.ToString();

    public string Provides { get; } = string.Join(", ", package.Provides);

    /// <summary>Ticked: "Update" takes it along when it is outdated.</summary>
    [ObservableProperty] private bool _isSelected = isSelected;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(LatestText), nameof(StatusText), nameof(IsMajor))]
    private NuGetVersion? _latest;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(CanUpdate), nameof(IsGood), nameof(IsInfo), nameof(IsBad), nameof(LatestText))]
    private PackageState _state = package.FromFeed ? PackageState.Checking : PackageState.Local;

    /// <summary>Why it is unknown or failed, for the tooltip.</summary>
    [ObservableProperty] private string? _detail;

    /// <summary>The version before the update made here.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StatusText))]
    private string? _updatedFrom;

    public bool CanUpdate => Latest is not null && State is PackageState.Outdated or PackageState.Failed;

    public bool IsMajor => Latest is not null && Latest.Major > Package.Version.Major;

    public string LatestText => Latest is not null && State != PackageState.Unknown ? Latest.ToString() : "–";

    public bool IsGood => State == PackageState.Updated;

    public bool IsInfo => State is PackageState.Outdated or PackageState.Updating;

    public bool IsBad => State == PackageState.Failed;

    public string StatusText => State switch
    {
        PackageState.Checking => "Checking...",
        PackageState.UpToDate => "Up to date",
        PackageState.Outdated => IsMajor ? "New major version" : "Update available",
        PackageState.Unknown => "Couldn't check",
        PackageState.Local => "From a file",
        PackageState.Updating => "Updating...",
        PackageState.Updated => $"Updated from {UpdatedFrom}",
        _ => "Failed",
    };

    partial void OnIsSelectedChanged(bool value) => selectionChanged(this);
}

/// <summary>A line of the output: a command that ran, or what dotnet wrote.</summary>
public sealed record UpdateOutputLine(string Text, bool IsCommand, bool IsError);
