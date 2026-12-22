# .NET projects

[← DevToolsHub](../README.md) · [Using the app](using-the-app.md)

Tools for the projects and solutions under your workspace folder: EF Core, user secrets, NuGet, SDKs, coverage, settings files, launch profiles and logs. Five of them were separate apps before (EfMigrationsUI, SecretsUI, PackagesUI, DotnetEnvUI and CollectorUI).

- [EF Core migrations](#ef-core-migrations)
- [User secrets](#user-secrets)
- [NuGet packages](#nuget-packages)
- [.NET SDKs and runtimes](#net-sdks-and-runtimes)
- [.NET tools and templates](#net-tools-and-templates)
- [Test coverage](#test-coverage)
- [.sln to .slnx](#sln-to-slnx)
- [Central package versions](#central-package-versions)
- [Launch settings](#launch-settings)
- [.editorconfig](#editorconfig)
- [Settings matrix](#settings-matrix)
- [Stack trace](#stack-trace)
- [.NET upgrade](#net-upgrade)
- [.NET Framework migration](#net-framework-migration)
- [nuget.config](#nugetconfig)
- [Azure Pipelines](#azure-pipelines)
- [Dependency injection](#dependency-injection)
- [SQL table to C#](#sql-table-to-c)
- [Log viewer](#log-viewer)
- [appsettings ↔ flat keys](#appsettings--flat-keys)
- [JSON to C# classes](#json-to-c-classes)

## EF Core migrations

Finds every `DbContext` in your repositories and lists its migrations from the source files, without a build. Checks which are applied, adds, removes, applies or reverts migrations, shows their code and makes SQL scripts, with `dotnet ef` underneath. A connection string typed here is only kept in memory. Was the EfMigrationsUI app.

![EF Core migrations](images/ef-migrations.png)

The **Risks** tab says what a migration does to a database that already has data, and the list shows the worst of it until the migration is applied:

| | |
|---|---|
| **Deletes data** | Drops a table or a column, ends a temporal table's history, deletes rows |
| **Changes data** | Rounds, cuts or overwrites values: fewer decimals, a date without its time, NULLs that get the default |
| **May fail** | A shorter column, a new required column, unique index or foreign key that the rows may not meet |
| **Blocks a table** | SQL Server goes through every row, or builds an index, while nobody can use or write to the table |
| **Can't tell** | SQL put together while it runs, procedures, your own extension methods: read those |

The question before an update names the risks of the migrations that will run, once you have checked the database, and a generated script says what it does too. It reads the C# of the migrations, and the SQL inside `migrationBuilder.Sql`, without a build. It doesn't know how many rows a table has. A table created by the same update is empty, so nothing is said about it. The checks of types and locks are for SQL Server; for other databases it only reports what deletes or overwrites data, and what it can't tell.

## User secrets

Lists the projects with a `UserSecretsId` and the secret stores no project uses any more. Shows the secrets hidden by default, edits, adds and removes them, copies them as JSON or environment variables, and adds a `UserSecretsId` to a project. Was the SecretsUI app.

![User secrets](images/secrets.png)

## NuGet packages

Reads the package versions from the project files, `Directory.Build.props` and `Directory.Packages.props` (no restore), checks them on the feeds of your `NuGet.Config` (private feeds and Azure Artifacts too), shows outdated, vulnerable and deprecated packages, and writes new versions back into the files. A login of yours is never sent to a server that only the repository's `nuget.config` names: add the feed to your own with `dotnet nuget add source` if you trust it. Was the PackagesUI app.

![NuGet packages](images/packages.png)

## .NET SDKs and runtimes

Lists the installed SDKs and runtimes, shows which SDK each `global.json` picks, selects the superseded patches and removes them the right way for how they were installed. Was the DotnetEnvUI app.

![.NET SDKs and runtimes](images/dotnet-sdks.png)

## .NET tools and templates

The global tools (`dotnet tool install -g`) and the template packages of `dotnet new` on this machine, with the version installed and the newest on your NuGet feeds. **Update** takes the ticked ones there, one after the other, and shows each command and what `dotnet` answers; every row also has its own **Update**. Untick a package to leave it alone, now and the next times. **Stop** lets the one in progress finish, because stopping `dotnet` halfway could break a tool. Previews are only offered when you ask, or for a package already on one.

`dotnet new` removes the installed templates before it downloads the new ones. When that download fails, the tool puts the old ones back. Templates installed from a file are listed but not updated, and the ones that come with the SDK are updated with it.

![Global tools and templates after an update](images/dotnet-tools-templates.png)

## Test coverage

Opens a solution, finds its test projects, runs them with coverage and makes the HTML report with ReportGenerator. Keeps the history of each project, with a trend chart, and warns when a test project has no coverlet. Was the CollectorUI app (its database is copied over the first time).

![Test coverage](images/coverage.png)

## .sln to .slnx

Every classic `.sln` under the workspace, with its projects, solution folders and configurations, and whether a `.slnx` already sits next to it. **Convert** (one, or all at once) writes the XML `.slnx` with the SDK's own `dotnet sln migrate` (.NET SDK 9.0.200 or later; Visual Studio 17.13 or later opens it), so it comes out as Visual Studio would write it, and shows it. The `.sln` stays until you **Delete** it, once the `.slnx` opens fine.

![A .sln converted to .slnx](images/sln-to-slnx.png)

## Central package versions

Moves a repository to central package management: every `Version` of its `PackageReference` items goes to one `Directory.Packages.props` (`ManagePackageVersionsCentrally`). When projects asked for different versions, the highest wins, or each keeps its own as `VersionOverride`. Existing `Directory.*.props` files get only what they lack, and a `ManagePackageVersionsCentrally` in `Directory.Build.props` (or in a project) moves to `Directory.Packages.props`. **Files** lists what will be written with the lines added and removed, and shows each one as a diff (or whole) before **Write the files**; the projects keep their layout, comments and line endings. It is all or nothing: if one file can't be written (open elsewhere, read-only, changed since the scan), the ones already written are put back. **Undo** puts every file back as it was, for as long as the tool is open, and leaves alone files you changed after that.

**Properties** lists what `Directory.Build.props` already sets and what every project repeats (`TargetFramework`, `Nullable`, `ImplicitUsings`, `LangVersion`...), with the values found and where. Tick a property to move it to `Directory.Build.props`; pick one of its values or type a new one to change it. That is also how a repository changes framework: projects on `net8.0` and `net10.0` (or one project alone, or a framework already in `Directory.Build.props`) go to `net11.0` in one step, moved or left in each project. The packages tied to the framework (`Microsoft.Extensions.*`, EF Core, ASP.NET Core) keep their versions: the plan says so, and **NuGet packages** updates them.

**global.json** creates the file at the repository's root, or changes the one there: the SDK version (the installed SDKs are listed, with the one that fits the framework picked; `11.0.100` for `net11.0` when none is installed), `rollForward`, previews, and `test.runner` for Microsoft.Testing.Platform. It starts from what the file says, and its other values stay.

![Moving package versions to Directory.Packages.props](images/central-packages.png)

![Projects on net8.0 and net10.0 moved to net11.0, with global.json](images/central-packages-framework.png)

![What changes in global.json, as a diff](images/central-packages-diff.png)

## Launch settings

The `Properties/launchSettings.json` of every project of the workspace: profiles (add, duplicate, delete, rename), command, URLs, browser and launch URL, arguments, working folder, and the IIS Express settings. The environment in one click (`ASPNETCORE_ENVIRONMENT`, or `DOTNET_ENVIRONMENT` for a worker) and the other environment variables in a grid: paste them as `.env`, `export`, `$env:` or `set` lines or JSON, and copy them for PowerShell, bash, cmd, `.env` or JSON. A project without the file gets one like `dotnet new` makes. Properties the editor doesn't show stay as they were.

![A profile of launchSettings.json and its environment variables](images/launch-settings.png)

## .editorconfig

Creates and edits the `.editorconfig` of the workspace folder, of each repository and of any folder that already has one. The rules come in groups: every editor (indentation, line endings, charset, trailing spaces, final new line), .NET and C# formatting (usings, new lines, indentation, spacing), .NET and C# code style, naming rules and analyzer severities. Each key has a list of the values it takes, what it does, its default, and a piece of code for every value, with the one in use marked. Code-style options also take a severity: written as `dotnet_diagnostic.IDExxxx.severity` (which the build reads too), or after the value (`true:warning`) when the file already does it that way. Analyzer rules (CA, IDE, CS) and whole categories get a severity too, and any rule ID can be added.

Pick the section (`[*]`, `[*.cs]`, `[*.{cs,vb}]`...) the rules go in, or add one; a warning shows when a C# key sits in a section that doesn't match C# files, and when another section sets the same key. Naming rules are edited as a whole (which symbols, which style, which severity), and ready ones can be added: interfaces start with `I`, private fields are `_camelCase`, async methods end with `Async`... A folder without a file starts from a profile. **Text** shows the whole file to edit by hand. Comments, blank lines, keys of other tools and the order of the lines are kept as they were, and nothing is written until **Save**.

### Profiles

**Profiles** gives a good file in one click, or brings an existing one up to it:

- **Basics for every editor**: UTF-8, final new line, no trailing spaces, 4 spaces for code and 2 for project, XML, JSON and YAML files, CRLF for `.cmd`/`.bat` and LF for `.sh`, generated files marked as generated.
- **Every rule, written out**: the basics plus every .NET and C# option at the value .NET uses when nothing is set, and every CA rule at its default severity, by category and with its title. Nothing changes, but every rule is in the file, ready to change.
- **SDK template**: the file `dotnet new editorconfig` writes (shown when a .NET SDK is installed).
- **Modern C# (a good start)**: the basics plus the style of current .NET code (file-scoped namespaces, `var` where the type is obvious, braces always, collection expressions, pattern matching, naming rules), shown as suggestions in the editor.
- **Hardened**: Modern C# plus every CA and IDE rule that the SDK's `AnalysisMode` Recommended makes a build warning, one line each with its title, so any of them can be changed.
- **Strict**: Hardened with security analyzers as errors, every reliability, performance and usage rule and the nullable warnings as warnings, and lighter rules under `tests/`.

On a file that already exists, a profile only adds what is missing and keeps your values, unless **Use the profile's values** is picked. **Switch to this profile** makes the file the profile, also to go down (Strict or Hardened to Modern or the basics): the profile's values win and the keys it doesn't have are taken out with their comments, and the sections left empty go; the keys you added yourself (ones no profile writes) stay unless you untick it. sections it doesn't have are copied with their comments, and a rule it adds keeps the comment with its title. The list on the right shows every key that will be added, changed or kept before **Apply**, and **Apply** only changes the editor: nothing is written until **Save**. A note says which MSBuild properties (`EnforceCodeStyleInBuild`, `AnalysisLevel`) the build needs to report the rules.

### Score

The profiles page scores the file in the editor, and the profile picked, from 0 to 100 (grades A to E) on a few scales: **Editor basics** (root, indentation, charset, final new line, trailing spaces), **Code style** (style and formatting options set, naming rules, IDE rules the build reports), and **Security**, **Reliability**, **Performance**, **Usage**, **Design and maintainability** (the CA rules of those categories: one the build reports counts whole, one only the editor shows counts half). A rule counts with the severity the file gives it (by ID, by category or for every analyzer) or its default; only sections for every C# file count, not a folder's own (`tests/**.cs`). Hover a scale for what is still off and which profile takes it further. The profile list shows each profile's score too.

![The score of the file and of the profile picked](images/editorconfig-score.png)

![Switching from Hardened down to Modern C#: what goes](images/editorconfig-switch.png)

### Every rule

**Analyzer severities** lists every rule of the .NET SDK analyzers (about 330 CA rules, by category), every code-style rule (about 130 IDE rules), the StyleCop.Analyzers rules (for projects that use that package) and a few compiler (CS) and single-file (IL) warnings, with each rule's official title, description, default severity and the `AnalysisMode` (Minimum, Recommended or All) that makes it a build warning. Narrow the list by category, search by ID or words, or show only what the section sets. Whole categories (`dotnet_analyzer_diagnostic.category-Security.severity`...) are at the top of the list.

**Analyzer options** sets the options CA rules read (`dotnet_code_quality.api_surface`, `excluded_symbol_names`, `dispose_analysis_kind`... about 40), for every rule or for one (`dotnet_code_quality.CA1062.null_check_validation_methods`). A rule shows the options that change it and an option the rules that read it, as buttons that open them; a code-style rule shows its `csharp_`/`dotnet_` options the same way. Each CA, IDE, IL and CS rule has a **Microsoft docs** button that opens its page.

The rule list is generated by `tools/editorconfig-catalog/generate.py` from the .NET SDK's analyzer list (dotnet/sdk, MIT), the SDK's `AnalysisLevel` files, the .NET documentation (dotnet/docs, CC BY 4.0) and the StyleCop.Analyzers documentation (MIT). The examples are written by hand in `EditorConfigExamples.cs`: a rule new to the list needs one there (a test says which).

![Every analyzer rule: category, default, AnalysisMode and the options that change it](images/editorconfig-analyzers.png)

![Profiles: what a profile adds, changes or keeps before it is applied](images/editorconfig-profiles.png)

![The C# code style of an .editorconfig: values, severity and an example for each value](images/editorconfig.png)

![Naming rules, and the ready ones to add](images/editorconfig-naming.png)

## Settings matrix

Every `appsettings.json` and `appsettings.<Environment>.json` of a project side by side, one row per key and one column per environment, to see what an environment lacks before it is deployed. A cell shows the value, greyed when it comes from the base file, or says **missing** (other environments set the key, and neither this one nor the base file does) or **needs a value** (empty, or a token such as `#{Name}#`, `$(Name)` or `__Name__` that nothing fills in).

**Paste Library** adds the variables of an Azure DevOps Library group for the environment you pick: the JSON of `az pipelines variable-group show`, rows copied from the grid, or `key=value` lines. The tokens they fill in stop being marked, and a variable that no file reads shows up, usually a typo. The variables stay in memory only. Filter by key, to the ones **To look at**, or to the ones that are **Different** between environments. Passwords and keys are hidden until **Show secrets**, and **Copy CSV** takes the table to Excel.

The **Code** column says what the project's code, and the projects it references, does with each setting. It follows `IConfiguration`, `GetConnectionString`, and the classes sections are bound to (`Configure<T>`, `AddOptions<T>`, `Get<T>`, `Bind`), also through your own methods. Nothing is built or run.

| Code | Means |
|---|---|
| **required** | The code throws without it: `?? throw`, `GetRequiredSection`, `[Required]`, a record's parameter with no default |
| **read** | The code uses it. Without a value it gets null, zero or empty, or it checks first |
| **optional** | The code has a default, or the value may be absent |
| **.NET** | ASP.NET Core, the host or a package reads it by itself: `Logging`, `AllowedHosts`, `Kestrel`... |
| **can't tell** | Something may read it: a key put together when the app runs, the whole configuration given to a package, the name in a text of the code |
| **not read** | No code found that reads it: left over, or a typo |

A setting the code reads and no file has gets its own row. **Not in the files** doesn't say that it is missing on the server: environment variables, a key vault and the server's own settings can't be seen from here. **Only this machine** means that your user secrets or `launchSettings.json` set it for Development, so the other environments need their own; only the names are read from there. Select a row to see where the code reads it, and **Open code** to go to the line.

**Copy what's missing** gives the names the picked environment needs, never a value: as variables for the Library, or as JSON for its `appsettings` file. The File Transform task of Azure Pipelines only fills keys that a file already has, so a setting that is in no file needs both.

![Settings of every environment side by side, with what the code reads](images/settings-matrix.png)

## Stack trace

Paste a .NET exception from a log, the event viewer or a yellow error page. The async and compiler-made parts go (`<CloseAsync>d__4.MoveNext()` becomes `CloseAsync`), inner exceptions show as **Caused by**, and **Only my code** hides the calls of .NET and libraries. **Copy clean** copies the short version for a work item or a message.

A line with a file and line number opens it in Visual Studio, VS Code or Rider, whichever is installed. A path from a build server is looked up in the workspace folder by its last folders and name.

![An exception without the async noise, with links to the code](images/stack-trace.png)

## .NET upgrade

What to change to move a repository to a newer .NET, such as `net8.0` to `net11.0`. Each repository shows the versions it is on and whether Microsoft still supports them.

**Done for you** lists what the tool writes, each part with a tick: the target framework of the projects and of `Directory.Build.props`, the SDK of `global.json`, the Microsoft packages that follow the .NET version (EF Core, ASP.NET Core, Extensions), `dotnet-ef` in the tool manifest, the SDK version in pipelines and workflows, and the .NET images of Dockerfiles. **Find the newest** asks your feeds for the last patch. Every file shows as a diff first; all of them are written or none, with Undo.

**By hand** has the breaking changes from .NET 8 to 11 that touch this repository: the tool looks for the packages and the code each one is about, links to the lines, and to Microsoft's page. It is a short list of the ones that matter most in web apps, services and EF Core, and the complete lists are one click away. **Copy as a checklist** gives it all as Markdown for a work item.

![The files that change and the breaking changes that touch the code](images/dotnet-upgrade.png)

## .NET Framework migration

What keeps a .NET Framework solution from modern .NET, and which project to start with. It only reads: no file changes and nothing is built. Once a project is on modern .NET, **.NET upgrade** takes it from there.

**In this order** lists the .NET Framework projects so that each one comes after the ones it references, the easiest first, and says why the first one is first. A DLL taken from another project's `bin` folder counts as a reference. Each project has its steps: libraries that others still need are built for both (`net48;net11.0`) until the last one moves, and a web project gets a new ASP.NET Core project next to it.

**In the way** has what the project uses that modern .NET doesn't have, or has in another way, with the lines:

- **Rewrite**: nothing like it exists, such as Web Forms, ASMX, Workflow Foundation, Remoting, MSMQ, LINQ to SQL and ReportViewer.
- **Change**: there is a direct replacement, such as MVC, Web API, `HttpContext.Current`, `Global.asax`, WCF, Windows services, EF6, `System.Data.SqlClient` and `ConfigurationManager`.
- **Convert**: only files take another format, such as `packages.config`, `web.config` and the old project file.

It also lists the DLLs referenced by file, and the packages whose version in use only has a .NET Framework build. That is read from the packages already downloaded, so restore the solution first; packages that aren't on the computer are left out. **Copy the plan** gives everything as a Markdown checklist.

The tool looks for names in the code, without compiling it: it covers what matters most in web sites, services and libraries, not every API that is gone. Building a project for the new framework shows the rest.

![A solution in the order to move it, and what is in the way of one project](images/framework-migration.png)

## nuget.config

The package sources of each repository, and which packages may come from each one. With a private feed and nuget.org side by side, anyone can publish a package with the name of one of yours on nuget.org; saying that `MyCompany.*` only comes from your feed closes that door.

**Check** says what to fix and shows where each package of the repository would come from, as you type. **Make it safer** ignores the sources set up on each computer, sends everything else to nuget.org, and makes new versions of nuget.org wait 72 hours (.NET SDK 11 and later), the time a bad one usually takes to be found. It also warns about `http` sources and passwords in plain text, without showing them.

Only what you edit changes in the file: comments and other sections stay. For a repository without one, **Create one** starts it.

![Two sources, and where each package comes from](images/nuget-config.png)

## Azure Pipelines

Writes an `azure-pipelines.yml` from a few options, starting from what the repository has: its solution, `global.json`, tests, code coverage and the project to publish. Pick when it runs, the agent, and the environments to deploy to: an IIS website, a Windows service, an Azure App Service, or steps of your own. Each environment has its own stage, its Library variable group and the branch that may deploy to it, and its variables can fill `appsettings.json` (`ConnectionStrings.Default` for `ConnectionStrings: Default`).

For a repository that already has a pipeline, it says in plain words when it runs, where and what it uses, and warns about what is old or unsafe: hosted images that no longer exist, old tasks, passwords written in the file. The text is yours to edit; **Changes** shows it against the file, and nothing is saved until you say so.

Nothing is sent anywhere. The environments, variable groups and service connections are made in Azure DevOps, with the names you wrote here.

![A pipeline with a staging environment](images/azure-pipelines.png)

## Dependency injection

What the constructors of each app ask for, compared with what its start registers, for the mistakes that only show up while the app runs. It covers web apps, Windows services and other workers, Blazor and console apps under the workspace folder, with the projects they reference. It only reads the source: nothing is built, run or changed.

| State | Means |
|---|---|
| **Not registered** | Something asks for it and nothing registers it ("Unable to resolve service for type..."). It says who asks, and what is close: a class that implements it, a method that registers it and that nobody calls, a registration with another key |
| **Scoped in singleton** | A scoped service, such as a `DbContext`, kept by a singleton, a hosted service or a middleware, also through transient ones. In Development .NET refuses it; in production one object is shared by every request |
| **Can't tell** | The code doesn't settle it: it is only registered inside an `if`, or it may be registered by a package, by reflection or by another container |
| **Registered** | With its lifetime, where it is registered and who asks for it |

It follows `Program.cs` or `Startup`, your own extension methods and modules, `AddDbContext` and its factories, typed `HttpClient`s, keyed and open generic services, and `ServiceDescriptor`. What asks for services: registered classes, hosted services, controllers, minimal API handlers, Razor Pages, `@inject`, SignalR hubs, gRPC services, middleware, filters, MediatR handlers, and `GetRequiredService`.

Pick a service to see why and what usually solves it, and **Open** to go to the line, in the editor picked in the [stack trace](#stack-trace) tool. Filter by state, app or text, and export the list as CSV.

An app that scans its assemblies for services (Scrutor, reflection) or uses another container (Autofac) shows **can't tell** where others show **not registered**: the list below the services says which call it was. Code under `#if` is read as in a Release build, `GetService` isn't checked because it may give null on purpose, and .NET Framework projects aren't read.

![Services nobody registered and scoped ones in singletons, with what solves them](images/dependency-injection.png)

## SQL table to C#

Paste `CREATE TABLE` scripts (SSMS: Script Table as → CREATE To) to get EF Core entity classes: types mapped from SQL Server (PostgreSQL, MySQL and SQLite too), nullable where the column is, `[Key]`, `[PrimaryKey]` for composite keys, `[Column]` where the name or type differs, `[MaxLength]`, `[Unicode(false)]`, `[Timestamp]`, singular class names, and a `DbContext` with its `DbSet`s if you want.

![EF Core classes from a CREATE TABLE script](images/sql-to-csharp.png)

## Log viewer

Logs as a table: Serilog text files (`.txt`, `.log`), and JSON logs from Serilog (compact/CLEF and JSON), the ASP.NET Core JSON console logger, NLog and log4net JSON, Seq exports. Message templates are filled in, and the list filters by level (with counts), by text, by `Property=value` and to events with an exception; pick an event for its exception, properties and JSON. Opens files that are still being written, and **Follow** reads what the app adds every second, like `tail -f`, scrolling to the newest event (half-written lines wait for their end; a file that starts over is read again). A file over 200 MB opens at its last 50 MB. Following keeps the newest 200,000 events (or as many as the file had when it was opened, if more), so it can stay on for days.

![A Serilog file in the log viewer, showing only the errors](images/json-logs.png)

![Following a Serilog file as the app writes it](images/json-logs-follow.png)

A text log has no fixed format: it is whatever `outputTemplate` the app gives Serilog. The usual ones (Serilog's own for files and the console, and most lines that start with a time and a level, also from NLog and log4net) are worked out from the lines. The lines after an event, such as the SQL of EF Core or a stack trace, go with it. If times, levels or sources are read wrong, paste the `outputTemplate` (or the line of `Program.cs` or `appsettings.json` that sets it) and press Enter: each `{Property}` in it can then be searched with `Property=value`. The template is remembered, and a log it doesn't fit is read as if there was none. A text log only has what the template writes: properties that aren't in it are not in the file.

![A Serilog text file, with the event that failed and its exception](images/text-logs.png)

## appsettings ↔ flat keys

Turns `appsettings.json` (plus an optional environment file on top, such as `appsettings.Production.json`) into flat keys: `Section:Key`, `Section__Key` or `Section.Key` (Azure DevOps variable groups and the File Transform task), arrays as `Section:0`. Pick an `appsettings.<Environment>.json` from the files next to the base, and tick **Only the settings this file changes or adds** to get just what the environment's variable group needs. Copy them as `key=value` lines, the JSON for **Azure App Service → Environment variables → Advanced edit** (with or without slot setting), a `.env` file, a flat JSON object or a YAML name/value list, or see them in a **key / value grid**. The options sit in three labelled rows (**Key style**, **Output**, **Filter**), and the environment file's box only opens once you open or paste one. **Copy one by one...** (under the grid) fills a grid such as an Azure DevOps library: each press of **Ctrl+Alt+→** copies the next key, then its value, then the next key; **Ctrl+Alt+←** goes back. On Windows the keys work while the browser has the focus; on Linux and macOS bind any key in the desktop's shortcut settings to `DevToolsHub --run appsettings.next` / `appsettings.back`. A small always-on-top window shows what comes next. **Back to JSON** does the reverse: paste flat keys (`:` or `__`), a `.env` file or the Azure JSON and get the nested `appsettings.json`. **Compare** puts two settings files side by side, key by key (base and environment, or Staging and Production): what changed, what only one side has, and the differences copied as text.

![appsettings to Azure App Service settings](images/appsettings-azure.png)

![appsettings as a key / value grid, with Copy one by one](images/appsettings-grid.png)

![Two environment files compared key by key](images/appsettings-compare.png)

## JSON to C# classes

Paste JSON to get C# classes or records: types inferred from the values (int, long, double, bool, Guid, dates, lists, nested classes), properties missing from some items become nullable, and `[JsonPropertyName]` where the JSON name differs.
