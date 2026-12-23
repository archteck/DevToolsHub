using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Packages.Core.Models;
using DevToolsHub.Packages.Core.Services;

namespace DevToolsHub.Packages.UI.ViewModels;

/// <summary>A way a package gets into the projects: the package or project that they ask for, and what comes after it.</summary>
public sealed record BringerViewModel(string Name, string PathText, string ProjectsText, bool IsPackage)
{
    public string Tip => $"Show {Name}, to update it";
}

/// <summary>The vulnerable packages that no project asks for: they come inside others.</summary>
public sealed partial class PackagesViewModel
{
    private readonly List<PackageRowViewModel> _insideRows = [];

    /// <summary>What couldn't be checked, or how old the restore is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInsideNote))]
    private string _insideNote = string.Empty;

    public bool HasInsideNote => InsideNote.Length > 0;

    [ObservableProperty]
    private IReadOnlyList<BringerViewModel> _bringers = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOwn))]
    private bool _isInside;

    public bool IsOwn => !IsInside;

    [RelayCommand]
    private void ShowBringer(BringerViewModel? bringer)
    {
        if (bringer is not { IsPackage: true } || _allRows.FirstOrDefault(r => string.Equals(r.Id, bringer.Name, StringComparison.OrdinalIgnoreCase)) is not { } row)
        {
            return;
        }

        if (!Packages.Contains(row))
        {
            FilterIndex = (int)PackageFilter.All;
            PackageFilterText = string.Empty;
            SelectedProject = Projects.Count > 0 ? Projects[0] : null;
        }

        SelectedPackage = row;
    }

    /// <summary>Checks what the last restore brought against the list of vulnerable packages of the feeds.</summary>
    private async Task CheckInsideAsync(IReadOnlyList<ProjectInfo> projects, int generation, CancellationToken cancellationToken)
    {
        var restored = await Task.Run(() => RestoredPackages.Read(projects, cancellationToken), cancellationToken);
        var feeds = _allRows.SelectMany(r => r.Feeds).DistinctBy(f => f.Key).ToList();
        var known = restored.Packages.Count == 0 ? KnownVulnerabilities.None : await _source.GetVulnerabilitiesAsync(feeds, cancellationToken).WaitAsync(cancellationToken);
        if (generation != _generation)
        {
            return;
        }

        // Id again: the same package can be asked for by one project and come inside another in this one.
        _insideRows.Clear();
        _insideRows.AddRange(restored.Packages.Select(p => (Package: p, Known: known.Find(p.Id, p.Version))).Where(p => p.Known.Found.Count > 0)
            .GroupBy(p => p.Package.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => new PackageRowViewModel([.. g.Select(p => new VulnerableInside(p.Package, p.Known.Found, p.Known.FixedIn))])));
        InsideNote = Note(restored, known);
    }

    private static string Note(RestoredPackages restored, KnownVulnerabilities known)
    {
        var notes = new List<string>();
        if (restored.NotRestored.Count > 0)
        {
            notes.Add($"The packages inside others weren't checked in {Names(restored.NotRestored)}: restore first (dotnet restore), then scan.");
        }

        if (restored.Packages.Count > 0 && known.Sources.Count == 0)
        {
            notes.Add(known.Errors.Count > 0 ? $"The packages inside others weren't checked: {known.Errors[0]}"
                : "The packages inside others weren't checked: none of your feeds has a list of vulnerable packages, as nuget.org has.");
        }

        if (restored.Outdated.Count > 0)
        {
            notes.Add($"{Names(restored.Outdated)} changed after the last restore: restore again to see what the packages bring now.");
        }

        return string.Join(Environment.NewLine, notes);
    }

    private static string Names(IReadOnlyList<ProjectInfo> projects) =>
        projects.Count <= 2 ? string.Join(" and ", projects.Select(p => p.Name)) : $"{projects[0].Name} and {projects.Count - 1} more projects";

    private void ShowInside(PackageRowViewModel row)
    {
        IsInside = row.IsInside;
        if (!row.IsInside)
        {
            Bringers = [];
            return;
        }

        CanOpenNuGetOrg = _allRows.SelectMany(r => r.Feeds).Any(f => f.IsNuGetOrg);
        DetailSubtitle = $"In use: {row.VersionsText} · Fixed in: {(row.FixedText.Length > 0 ? row.FixedText : "no version known")} · {row.ProjectsText}";
        DetailNote = $"None of these projects asks for {row.Id}: it comes inside other packages. Update the one that brings it. If its newest version still brings this one, add {row.Id} to the project yourself, with a fixed version."
            + Environment.NewLine + string.Join(Environment.NewLine, row.Inside.SelectMany(i => i.Vulnerabilities).DistinctBy(v => v.AdvisoryUrl).Select(v => $"{v.SeverityText}: {v.AdvisoryUrl}"));
        Bringers = [.. row.Inside.GroupBy(i => string.Join(" → ", i.Package.Path) + " " + i.Package.Version, StringComparer.OrdinalIgnoreCase)
            .Select(g => new BringerViewModel(g.First().Package.Path[0], g.Key, string.Join(", ", g.Select(i => i.Package.Project.Name).Distinct(StringComparer.OrdinalIgnoreCase)), !g.First().Package.FromProject))
            .OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase)];
    }
}
