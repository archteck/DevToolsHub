using DevToolsHub.Abstractions;
using DevToolsHub.EfMigrations.Core.Services;
using DevToolsHub.EfMigrations.UI.ViewModels;

namespace DevToolsHub.EfMigrations.UI;

public sealed class EfMigrationsModule : IToolModule
{
    public string Id => SettingsStore.ModuleId;

    public string Title => "EF Core migrations";

    public string Description => "See, add, apply and script the migrations of every DbContext in your repositories";

    public ToolGroup Group => ToolGroup.DataAndSql;

    public string Icon => "EfMigrations";

    public IReadOnlyList<string> Keywords { get; } =
        ["ef", "entity framework", "migrations", "dbcontext", "database", "sql", "script", "dotnet-ef"];

    public object CreateViewModel(IToolHost host) => new EfMigrationsViewModel(host, new EfRunner());
}
