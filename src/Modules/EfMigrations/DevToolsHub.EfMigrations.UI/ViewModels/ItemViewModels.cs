using CommunityToolkit.Mvvm.ComponentModel;
using DevToolsHub.EfMigrations.Core.Models;

namespace DevToolsHub.EfMigrations.UI.ViewModels;

/// <summary>A DbContext in the left list.</summary>
public sealed class ContextItemViewModel(EfProject project, DbContextInfo context, string scanRoot) : ViewModelBase
{
    public EfProject Project { get; } = project;

    public DbContextInfo Context { get; } = context;

    /// <summary>Identifies the item across scans and in the settings.</summary>
    public string Key => MakeKey(Project.ProjectPath, Context.Name);

    public string Title => Context.Name;

    public string Subtitle => $"{Project.Name}  ·  {RelativeDirectory}";

    public string RelativeDirectory
    {
        get
        {
            var relative = Path.GetRelativePath(scanRoot, Project.Directory);
            return relative == "." ? Path.GetFileName(Project.Directory) : relative;
        }
    }

    public string CountText => Context.Migrations.Count switch
    {
        0 => "No migrations yet",
        1 => "1 migration",
        var n => $"{n} migrations",
    };

    public bool Matches(string? filter) =>
        string.IsNullOrWhiteSpace(filter)
        || Context.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
        || Project.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
        || RelativeDirectory.Contains(filter, StringComparison.OrdinalIgnoreCase);

    public static string MakeKey(string projectPath, string contextName) => $"{projectPath}|{contextName}";
}

/// <summary>Whether the database has a migration.</summary>
public enum MigrationState
{
    Unknown,
    Applied,
    Pending,
}

/// <summary>A migration of the open DbContext.</summary>
public sealed partial class MigrationRowViewModel(MigrationFile migration) : ViewModelBase
{
    public MigrationFile Migration { get; } = migration;

    public string Id => Migration.Id;

    public string Name => Migration.Name;

    public string DateText => Migration.CreatedUtc is { } when ? when.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.CurrentCulture) : string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsApplied), nameof(IsPending), nameof(IsUnknown), nameof(Worst), nameof(HasWorst))]
    private MigrationState _state;

    public string StatusText => State switch
    {
        MigrationState.Applied => "Applied",
        MigrationState.Pending => "Pending",
        _ => "—",
    };

    public bool IsApplied => State == MigrationState.Applied;

    public bool IsPending => State == MigrationState.Pending;

    public bool IsUnknown => State == MigrationState.Unknown;

    /// <summary>What to look at in its code; null until it's read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Worst), nameof(HasWorst))]
    private MigrationRisks? _risks;

    /// <summary>The worst thing applying it does. Once applied it is done, so there is nothing to warn about.</summary>
    public RiskItemViewModel? Worst => !IsApplied && Risks?.Up.MinBy(r => r.Kind) is { } risk ? new RiskItemViewModel(risk) : null;

    public bool HasWorst => Worst is not null;
}

/// <summary>One thing to look at in a migration.</summary>
public sealed class RiskItemViewModel(MigrationRisk risk)
{
    public string KindText { get; } = Label(risk.Kind);

    public string Subject { get; } = risk.Subject;

    public string Detail { get; } = risk.Detail;

    public string LineText { get; } = risk.Line > 0 ? $"line {risk.Line}" : string.Empty;

    public bool IsBad => risk.Kind == RiskKind.DeletesData;

    public bool IsWarning => risk.Kind is RiskKind.ChangesData or RiskKind.MayFail;

    public bool IsInfo => risk.Kind == RiskKind.Blocks;

    public static string Label(RiskKind kind) => kind switch
    {
        RiskKind.DeletesData => "Deletes data",
        RiskKind.ChangesData => "Changes data",
        RiskKind.MayFail => "May fail",
        RiskKind.Blocks => "Blocks a table",
        _ => "Can't tell",
    };
}

/// <summary>A line in the output log.</summary>
public sealed class OutputLineViewModel(OutputLine line)
{
    public string Text { get; } = line.Text;

    public bool IsError => line.Level == OutputLevel.Error;

    public bool IsWarning => line.Level == OutputLevel.Warning;

    public bool IsCommand => line.Level == OutputLevel.Command;

    public bool IsSubtle => line.Level is OutputLevel.Verbose or OutputLevel.Data;
}

/// <summary>A choice in the script's From and To lists.</summary>
public sealed record ScriptPoint(string Label, string? Value)
{
    public override string ToString() => Label;
}
