# .NET projects

[← DevToolsHub](../README.md) · [Using the app](using-the-app.md)

Tools for the projects and solutions under your workspace folder: EF Core, user secrets, NuGet, SDKs, coverage, settings files, launch profiles and logs. Five of them were separate apps before (EfMigrationsUI, SecretsUI, PackagesUI, DotnetEnvUI and CollectorUI).

- [EF Core migrations](#ef-core-migrations)
- [User secrets](#user-secrets)
- [NuGet packages](#nuget-packages)
- [.NET SDKs and runtimes](#net-sdks-and-runtimes)
- [Test coverage](#test-coverage)
- [.sln to .slnx](#sln-to-slnx)
- [Central package versions](#central-package-versions)
- [Launch settings](#launch-settings)
- [SQL table to C#](#sql-table-to-c)
- [JSON log viewer](#json-log-viewer)
- [appsettings ↔ flat keys](#appsettings--flat-keys)
- [JSON to C# classes](#json-to-c-classes)

## EF Core migrations

Finds every `DbContext` in your repositories and lists its migrations from the source files, without a build. Checks which are applied, adds, removes, applies or reverts migrations, shows their code and makes SQL scripts, with `dotnet ef` underneath. A connection string typed here is only kept in memory. Was the EfMigrationsUI app.

![EF Core migrations](images/ef-migrations.png)

## User secrets

Lists the projects with a `UserSecretsId` and the secret stores no project uses any more. Shows the secrets hidden by default, edits, adds and removes them, copies them as JSON or environment variables, and adds a `UserSecretsId` to a project. Was the SecretsUI app.

![User secrets](images/secrets.png)

## NuGet packages

Reads the package versions from the project files, `Directory.Build.props` and `Directory.Packages.props` (no restore), checks them on the feeds of your `NuGet.Config` (private feeds and Azure Artifacts too), shows outdated, vulnerable and deprecated packages, and writes new versions back into the files. Was the PackagesUI app.

![NuGet packages](images/packages.png)

## .NET SDKs and runtimes

Lists the installed SDKs and runtimes, shows which SDK each `global.json` picks, selects the superseded patches and removes them the right way for how they were installed. Was the DotnetEnvUI app.

![.NET SDKs and runtimes](images/dotnet-sdks.png)

## Test coverage

Opens a solution, finds its test projects, runs them with coverage and makes the HTML report with ReportGenerator. Keeps the history of each project, with a trend chart, and warns when a test project has no coverlet. Was the CollectorUI app (its database is copied over the first time).

![Test coverage](images/coverage.png)

## .sln to .slnx

Every classic `.sln` under the workspace, with its projects, solution folders and configurations, and whether a `.slnx` already sits next to it. **Convert** (one, or all at once) writes the XML `.slnx` with the SDK's own `dotnet sln migrate` (.NET SDK 9.0.200 or later; Visual Studio 17.13 or later opens it), so it comes out as Visual Studio would write it, and shows it. The `.sln` stays until you **Delete** it, once the `.slnx` opens fine.

![A .sln converted to .slnx](images/sln-to-slnx.png)

## Central package versions

Moves a repository to central package management: every `Version` of its `PackageReference` items goes to one `Directory.Packages.props` (`ManagePackageVersionsCentrally`), and the properties every project repeats with the same value (`TargetFramework`, `Nullable`, `ImplicitUsings`, `LangVersion`...) go to `Directory.Build.props`; untick the ones to leave. When projects asked for different versions, the highest wins, or each keeps its own as `VersionOverride`. Existing `Directory.*.props` files get only what they lack. Each file can be read before **Write the files**; the projects keep their layout, comments and line endings.

![Moving package versions to Directory.Packages.props](images/central-packages.png)

## Launch settings

The `Properties/launchSettings.json` of every project of the workspace: profiles (add, duplicate, delete, rename), command, URLs, browser and launch URL, arguments, working folder, and the IIS Express settings. The environment in one click (`ASPNETCORE_ENVIRONMENT`, or `DOTNET_ENVIRONMENT` for a worker) and the other environment variables in a grid: paste them as `.env`, `export`, `$env:` or `set` lines or JSON, and copy them for PowerShell, bash, cmd, `.env` or JSON. A project without the file gets one like `dotnet new` makes. Properties the editor doesn't show stay as they were.

![A profile of launchSettings.json and its environment variables](images/launch-settings.png)

## SQL table to C#

Paste `CREATE TABLE` scripts (SSMS: Script Table as → CREATE To) to get EF Core entity classes: types mapped from SQL Server (PostgreSQL, MySQL and SQLite too), nullable where the column is, `[Key]`, `[PrimaryKey]` for composite keys, `[Column]` where the name or type differs, `[MaxLength]`, `[Unicode(false)]`, `[Timestamp]`, singular class names, and a `DbContext` with its `DbSet`s if you want.

![EF Core classes from a CREATE TABLE script](images/sql-to-csharp.png)

## JSON log viewer

Structured logs as a table: Serilog (compact/CLEF and JSON), the ASP.NET Core JSON console logger, NLog and log4net JSON, Seq exports. Message templates are filled in, and the list filters by level (with counts), by text, by `Property=value` and to events with an exception; pick an event for its exception, properties and JSON. Opens files that are still being written, and **Follow** reads what the app adds every second, like `tail -f`, scrolling to the newest event (half-written lines wait for their end; a file that starts over is read again). A file over 200 MB opens at its last 50 MB.

![A Serilog file in the JSON log viewer, showing only the errors](images/json-logs.png)

![Following a Serilog file as the app writes it](images/json-logs-follow.png)

## appsettings ↔ flat keys

Turns `appsettings.json` (plus an optional environment file on top, such as `appsettings.Production.json`) into flat keys: `Section:Key`, `Section__Key` or `Section.Key` (Azure DevOps variable groups and the File Transform task), arrays as `Section:0`. Pick an `appsettings.<Environment>.json` from the files next to the base, and tick **Only the settings this file changes or adds** to get just what the environment's variable group needs. Copy them as `key=value` lines, the JSON for **Azure App Service → Environment variables → Advanced edit** (with or without slot setting), a `.env` file, a flat JSON object or a YAML name/value list, or see them in a **key / value grid**. The options sit in three labelled rows (**Key style**, **Output**, **Filter**), and the environment file's box only opens once you open or paste one. **Copy one by one...** (under the grid) fills a grid such as an Azure DevOps library: each press of **Ctrl+Alt+→** copies the next key, then its value, then the next key; **Ctrl+Alt+←** goes back. On Windows the keys work while the browser has the focus; on Linux and macOS bind any key in the desktop's shortcut settings to `DevToolsHub --run appsettings.next` / `appsettings.back`. A small always-on-top window shows what comes next. **Back to JSON** does the reverse: paste flat keys (`:` or `__`), a `.env` file or the Azure JSON and get the nested `appsettings.json`. **Compare** puts two settings files side by side, key by key (base and environment, or Staging and Production): what changed, what only one side has, and the differences copied as text.

![appsettings to Azure App Service settings](images/appsettings-azure.png)

![appsettings as a key / value grid, with Copy one by one](images/appsettings-grid.png)

![Two environment files compared key by key](images/appsettings-compare.png)

## JSON to C# classes

Paste JSON to get C# classes or records: types inferred from the values (int, long, double, bool, Guid, dates, lists, nested classes), properties missing from some items become nullable, and `[JsonPropertyName]` where the JSON name differs.
