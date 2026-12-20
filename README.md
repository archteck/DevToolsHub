# DevToolsHub

One desktop app (Avalonia, .NET 11) for the tools a .NET developer reaches for every day. It brings together the ArchTeck apps (user secrets, NuGet packages, EF Core migrations, `.http` files, .NET SDKs, test coverage and Kiota) as modules of one window, next to small utilities such as Base64 and a password generator.

Everything runs on your machine: no account, no telemetry, no keys. The app only goes on the network when a tool needs it (your `.http` requests, NuGet feeds, OpenAPI descriptions for Kiota) and to look for a new release on GitHub.

![Sending a request from a .http file](docs/images/http.png)

## What's in it

| Tool | What it does |
|---|---|
| **EF Core migrations** | Finds every `DbContext` in your repositories and lists its migrations from the source files, without a build. Checks which are applied, adds, removes, applies or reverts migrations, shows their code and makes SQL scripts, with `dotnet ef` underneath. A connection string typed here is only kept in memory. Was the EfMigrationsUI app. |
| **User secrets** | Lists the projects with a `UserSecretsId` and the secret stores no project uses any more. Shows the secrets hidden by default, edits, adds and removes them, copies them as JSON or environment variables, and adds a `UserSecretsId` to a project. Was the SecretsUI app. |
| **NuGet packages** | Reads the package versions from the project files, `Directory.Build.props` and `Directory.Packages.props` (no restore), checks them on the feeds of your `NuGet.Config` (private feeds and Azure Artifacts too), shows outdated, vulnerable and deprecated packages, and writes new versions back into the files. Was the PackagesUI app. |
| **.NET SDKs and runtimes** | Lists the installed SDKs and runtimes, shows which SDK each `global.json` picks, selects the superseded patches and removes them the right way for how they were installed. Was the DotnetEnvUI app. |
| **.http files** | Opens, edits (with colours) and sends the requests of `.http` files, in the Visual Studio syntax plus the REST Client and Rider extras. Environments from `http-client.env.json`, user secrets, named requests whose responses feed the next request, curl export, and new files from an OpenAPI description: one file, one per tag (controller) or one per request, in a folder you pick. **Close file** and the **✕** next to the folder forget them. Was the HttpFileUI app. |
| **Test coverage** | Opens a solution, finds its test projects, runs them with coverage and makes the HTML report with ReportGenerator. Keeps the history of each project, with a trend chart, and warns when a test project has no coverlet. Was the CollectorUI app (its database is copied over the first time). |
| **API client generator** | A front end for [Microsoft Kiota](https://github.com/microsoft/kiota): generates, updates and refreshes API clients from an OpenAPI URL or file, picks the endpoints in a tree, reads an existing `kiota-lock.json`, remembers recent clients and shows the equivalent `kiota` command for scripts or CI. Was the KiotaUiClient app. |
| **Git repositories** | Every git repository under the workspace folder in one list: branch and upstream, staged, changed and new files, how far it is ahead or behind, and its last commit. Filter to the ones with changes, behind, ahead or not on `main`. **Fetch all** runs `git fetch --all --prune` everywhere; **Pull all** runs `git pull --ff-only` only in the repositories that are behind with no uncommitted changes and no local commits, and says on each row why the others were left alone. Uses the `git` on your PATH and never asks for a password. |
| **Forgotten secrets** | Reads the configuration files of the workspace's repositories (`appsettings*.json`, `web.config` and other `.config` files, `launchSettings.json`, `.env` files, publish profiles) for passwords in connection strings, settings named like `Password`, `ApiKey`, `ClientSecret` or `Token`, and known key shapes (Azure storage keys, private keys, GitHub, AWS, Google, Slack and SendGrid tokens). Placeholders such as `__Token__`, `#{Var}#`, `$(Var)` or `${VAR}` are left alone. Values are shown masked, and each finding says whether git keeps the file (then the value is in the history: change it). Nothing leaves your computer. |
| **Project inventory** | Every `.csproj`, `.fsproj` and `.vbproj` under the workspace: target frameworks (from the project or its `Directory.Build.props`) and how long Microsoft supports them, SDK or old-style project, the SDK of the nearest `global.json`, project references and packages (with versions from `Directory.Packages.props`). Click a framework to see its projects, tick **Needs upgrade** for the ones out of support or ending within six months, and export the list as CSV for Excel. |
| **.sln to .slnx** | Every classic `.sln` under the workspace, with its projects, solution folders and configurations, and whether a `.slnx` already sits next to it. **Convert** (one, or all at once) writes the XML `.slnx` with the SDK's own `dotnet sln migrate` (.NET SDK 9.0.200 or later; Visual Studio 17.13 or later opens it), so it comes out as Visual Studio would write it, and shows it. The `.sln` stays until you **Delete** it, once the `.slnx` opens fine. |
| **Central package versions** | Moves a repository to central package management: every `Version` of its `PackageReference` items goes to one `Directory.Packages.props` (`ManagePackageVersionsCentrally`), and the properties every project repeats with the same value (`TargetFramework`, `Nullable`, `ImplicitUsings`, `LangVersion`...) go to `Directory.Build.props`; untick the ones to leave. When projects asked for different versions, the highest wins, or each keeps its own as `VersionOverride`. Existing `Directory.*.props` files get only what they lack. Each file can be read before **Write the files**; the projects keep their layout, comments and line endings. |
| **Launch settings** | The `Properties/launchSettings.json` of every project of the workspace: profiles (add, duplicate, delete, rename), command, URLs, browser and launch URL, arguments, working folder, and the IIS Express settings. The environment in one click (`ASPNETCORE_ENVIRONMENT`, or `DOTNET_ENVIRONMENT` for a worker) and the other environment variables in a grid: paste them as `.env`, `export`, `$env:` or `set` lines or JSON, and copy them for PowerShell, bash, cmd, `.env` or JSON. A project without the file gets one like `dotnet new` makes. Properties the editor doesn't show stay as they were. |
| **.gitignore** | The `.gitignore` of every repository of the workspace, in an editor. **dotnet new gitignore** (when a .NET SDK is installed) brings the SDK's full Visual Studio / .NET file, made with `--force`, and keeps at the end the lines your old file had and the template hasn't; blocks for publish output and IIS, secrets and local settings, Rider, VS Code, Node and each OS add only the lines missing. After saving, it lists the files git still tracks although they are now ignored, and stops tracking them (`git rm --cached`, staged, files stay on disk). |
| **File ↔ Base64** | Drop a file to get its Base64, URL-safe Base64 or `data:` URI. Paste Base64 or a data URI to get the file back: the type is recognised from its first bytes (PNG, JPEG, PDF, ZIP, JSON...), and you see it before saving: images, text (JSON formatted) and the list of files of a ZIP (`.nupkg`, `.docx` too). Save it with the right extension, then **Open** it in its app or **Show in folder**; **Open** also works without saving (a copy in the temp folder). |
| **Text encoder** | Text to and from Base64, Base64URL, URL encoding, HTML entities, hex (UTF-8) and Unicode escapes, as you type. **Swap** takes the result back as the input. |
| **JWT decoder** | Paste a token (with or without `Bearer`) to see its header, its claims with readable dates and whether it has expired. The signature is not checked: that needs the issuer's key. |
| **Timestamps** | Unix seconds, milliseconds or microseconds, .NET ticks or a date, shown as ISO 8601 (UTC and local), RFC 1123, ticks and "3 days ago". |
| **Password generator** | Passwords of any length from 4 to 1024, with the kinds of characters you choose, your own set of symbols, no look-alike characters if you want, and at least one character of each kind. Shows the entropy in bits. Uses the operating system's secure random number generator. |
| **GUIDs** | New GUIDs, random (v4) or time-ordered (v7), in any format (with or without hyphens, braces, C# initializer), up to 1000 at a time. Paste a GUID to see its version, and for v7 when it was created. |
| **Hashes and checksums** | MD5, SHA-1, SHA-256, SHA-384 and SHA-512 of text or of a file of any size, HMACs with a key, and a check against the checksum you expect. |
| **JSON formatter** | Formats (2 or 4 spaces), minifies and sorts JSON as you paste it. Accepts comments and trailing commas, and says on which line an error is. **JSONPath** queries it as you type (`$..id`, `$.items[0]`, `$..book[?@.price < 10].title`, with `length()`, `count()`, `match()` and `search()`), showing where each match is; **Copy matches** gives them as one JSON array. |
| **JSON ⇄ YAML** | JSON to YAML and YAML to JSON, the direction picked from what you paste: Azure DevOps pipelines, docker-compose, OpenAPI files. Reads comments, block and flow styles, `|` and `>` texts, anchors and `<<` merges and several documents; plain values follow YAML 1.2, so `yes` stays text. Says on which line YAML goes wrong. Its own reader: no YAML package. |
| **String escaper** | Text to a string literal and back for C# (`"..."` and `@"..."`), JSON, SQL (`N'...'`), XML/HTML, regex and CSV, with or without the quotes. Unescaping takes the literal as it is in the code, quotes included. |
| **URL parser** | A URL or a query string in parts: scheme, host (and its IDN form), port, path segments, fragment, and the query parameters decoded. Edit, add or remove parameters and copy the URL built again; a parameter that holds a URL (`redirect_uri`, `returnUrl`) opens in turn. |
| **Test data and lorem ipsum** | Made-up rows (ids, GUIDs, names, emails at example.com, phones, companies, addresses, dates, amounts, IBANs and Portuguese NIFs with valid check digits) in English or Portuguese, as JSON, CSV, SQL Server `INSERT` or a C# list, with the column names you choose. And lorem ipsum by paragraphs, sentences or words. |
| **SQL table to C#** | Paste `CREATE TABLE` scripts (SSMS: Script Table as → CREATE To) to get EF Core entity classes: types mapped from SQL Server (PostgreSQL, MySQL and SQLite too), nullable where the column is, `[Key]`, `[PrimaryKey]` for composite keys, `[Column]` where the name or type differs, `[MaxLength]`, `[Unicode(false)]`, `[Timestamp]`, singular class names, and a `DbContext` with its `DbSet`s if you want. |
| **JSON log viewer** | Structured logs as a table: Serilog (compact/CLEF and JSON), the ASP.NET Core JSON console logger, NLog and log4net JSON, Seq exports. Message templates are filled in, and the list filters by level (with counts), by text, by `Property=value` and to events with an exception; pick an event for its exception, properties and JSON. Opens files that are still being written, and **Follow** reads what the app adds every second, like `tail -f`, scrolling to the newest event (half-written lines wait for their end; a file that starts over is read again). A file over 200 MB opens at its last 50 MB. |
| **appsettings ↔ flat keys** | Turns `appsettings.json` (plus an optional environment file on top, such as `appsettings.Production.json`) into flat keys: `Section:Key`, `Section__Key` or `Section.Key` (Azure DevOps variable groups and the File Transform task), arrays as `Section:0`. Pick an `appsettings.<Environment>.json` from the files next to the base, and tick **Only the settings this file changes or adds** to get just what the environment's variable group needs. Copy them as `key=value` lines, the JSON for **Azure App Service → Environment variables → Advanced edit** (with or without slot setting), a `.env` file, a flat JSON object or a YAML name/value list, or see them in a **key / value grid**. The options sit in three labelled rows (**Key style**, **Output**, **Filter**), and the environment file's box only opens once you open or paste one. **Copy one by one...** (under the grid) fills a grid such as an Azure DevOps library: each press of **Ctrl+Alt+→** copies the next key, then its value, then the next key; **Ctrl+Alt+←** goes back. On Windows the keys work while the browser has the focus; on Linux and macOS bind any key in the desktop's shortcut settings to `DevToolsHub --run appsettings.next` / `appsettings.back`. A small always-on-top window shows what comes next. **Back to JSON** does the reverse: paste flat keys (`:` or `__`), a `.env` file or the Azure JSON and get the nested `appsettings.json`. **Compare** puts two settings files side by side, key by key (base and environment, or Staging and Production): what changed, what only one side has, and the differences copied as text. |
| **JSON to C# classes** | Paste JSON to get C# classes or records: types inferred from the values (int, long, double, bool, Guid, dates, lists, nested classes), properties missing from some items become nullable, and `[JsonPropertyName]` where the JSON name differs. |
| **Regex tester** | .NET regular expressions with the options (ignore case, multiline...), matches highlighted in the text, named and numbered groups, replace with `$1`/`${name}`, and the pattern copied as a C# string. Runs with a timeout. |
| **Compare texts** | Line by line diff of two texts or files (open or drop them, two at once fills both sides), ignoring case or whitespace if you want, with only the changes and some context or everything. In a changed line the words that changed are highlighted, so one new value in a long connection string stands out. |
| **Cron expressions** | What a cron expression means in plain English and its next runs in local time. 5 fields or 6 with seconds (Quartz, Hangfire), names like `MON` and macros like `@daily`. |
| **Certificates** | Open or drop a `.cer`, `.crt`, `.pem`, `.pfx` or `.p12` (or paste PEM) to see subject, issuer, validity (with a warning before it expires), thumbprints, SANs, key and usages. Passwords for `.pfx` are only kept in memory. |
| **SQL connection strings** | Paste a SQL Server connection string (straight from `appsettings.json` with its quotes is fine) to see each part under its usual name, and the usual mistakes: a port after `:` instead of `,`, no `Encrypt` with Microsoft.Data.SqlClient 4+, `TrustServerCertificate`, Windows login under IIS (the app pool identity), a password in the file, unknown keywords. Copies it clean for `appsettings.json`, an environment variable, an Azure DevOps variable or `web.config`. **Test connection** opens it with Microsoft.Data.SqlClient (no pooling, your timeout) and shows the server, version, edition, database, login, transport and whether it is encrypted, or the error with what usually causes it (login failed, certificate not trusted, instance not found, nothing listening...). Nothing connects until you press it. |
| **web.config transforms** | Applies `Web.Release.config` (XDT: `Replace`, `Insert`, `InsertIfMissing`, `InsertBefore/After`, `Remove`, `RemoveAll`, `SetAttributes`, `RemoveAttributes`, with `Match`, `Condition` and `XPath`) to a `web.config` and shows the lines that change and what each transform did, before you deploy to IIS. Saves the result. |
| **.NET assembly info** | Open or drop a DLL or EXE (from the IIS site folder, say) to see its assembly, file and product versions, target framework, Debug or Release, platform, strong name and references. The file is only read, never loaded. |
| **IIS machine key** | A `<machineKey>` for `web.config` with random keys, the same on every server of a web farm. |
| **SQL formatter** | Formats T-SQL: one clause per line, the select list and `AND`/`OR` on their own lines, subqueries indented. Paste a whole EF Core log entry (`Executed DbCommand ... [Parameters=[...]]`) or an `exec sp_executesql` from Profiler and the parameter values go into the query, ready to run in SSMS; or keep them as `DECLARE` lines. Says when the log hides the values (`EnableSensitiveDataLogging`). |
| **XML and XPath** | Formats or minifies XML (`.csproj`, `web.config`, `.resx`, SOAP) and runs XPath on it, with the document's namespaces ready to use (the default one as `x:`). |
| **Text and lists** | Case for each line (camelCase, PascalCase, snake_case, kebab-case, CONSTANT_CASE...), sort, remove duplicates or empty lines, trim, number; counts of characters, words, lines and bytes. **Compare lists** shows what is only in A, only in B and in both. |
| **Number bases** | Decimal, hex, binary and octal of numbers of any size (`0xFF`, `0b1010`, `FFh`), and the same bits read as `int` and `long`. |
| **GZip and Brotli** | Text to compressed Base64 and back with GZip, Deflate, zlib or Brotli; the format of pasted data is recognised. |

A module that came from an app reads that app's settings the first time (and leaves its file alone), so the folders you had picked are still there.

![The home page, with every group of tools](docs/images/home.png)

![Every git repository of the workspace, with branch, changes and Pull all](docs/images/git-repos.png)

![Passwords and keys found in the appsettings and web.config files of the workspace](docs/images/secret-scan.png)

![The target frameworks, SDK and packages of every project](docs/images/project-inventory.png)

![appsettings to Azure App Service settings](docs/images/appsettings-azure.png)

![appsettings as a key / value grid, with Copy one by one](docs/images/appsettings-grid.png)

![Moving package versions to Directory.Packages.props](docs/images/central-packages.png)

![A .sln converted to .slnx](docs/images/sln-to-slnx.png)

![The .gitignore from dotnet new gitignore, with a file git still tracks](docs/images/gitignore.png)

![A profile of launchSettings.json and its environment variables](docs/images/launch-settings.png)

![A SQL Server connection test that failed, with the likely cause](docs/images/sql-connection-test.png)

![Following a Serilog file as the app writes it](docs/images/json-logs-follow.png)

![Settings: turning off the tools you don't use](docs/images/settings.png)

![Two environment files compared key by key](docs/images/appsettings-compare.png)

![Compare texts with the changed words highlighted](docs/images/text-diff.png)

![A Serilog file in the JSON log viewer, showing only the errors](docs/images/json-logs.png)

![EF Core classes from a CREATE TABLE script](docs/images/sql-to-csharp.png)

![An Azure DevOps pipeline turned into JSON](docs/images/json-yaml.png)

![Base64 to a file, with the files of a ZIP listed before saving](docs/images/base64-preview.png)

![web.config transform preview](docs/images/web-config-transform.png)

![An EF Core log entry turned into a query ready for SSMS](docs/images/sql-formatter.png)

![NuGet packages](docs/images/packages.png)

![EF Core migrations](docs/images/ef-migrations.png)

![User secrets](docs/images/secrets.png)

![Test coverage](docs/images/coverage.png)

![API client generator](docs/images/kiota.png)

![The password generator](docs/images/passwords.png)

![JWT decoder](docs/images/jwt.png)

![Hashes and checksums](docs/images/hashes.png)

![Regex tester](docs/images/regex.png)

## Using it

![Paste anything: an EF Core log opens the SQL formatter](docs/images/paste-anything.png)

- **Paste anything** (**Ctrl+Shift+V**, anywhere in the app): copy a JWT, JSON, an EF Core log, SQL, a connection string, a cron expression, a GUID, a timestamp, PEM, Base64, XML or a `web.config` transform, and the tool for it opens with it pasted in. The other tools that fit are offered under the title. A copied file path opens the file.
- **Drop a file anywhere** on the window to open it in the tool for it: `appsettings*.json` (an environment file brings its base along), `web.config` and its transforms, `.dll`/`.exe`, certificates, `.http`, `.sql`, `.csproj` and other XML, any text file. Drop **two files** to compare them.
- **Home** (click the logo): every tool by group, with the shortcuts below. The app opens on it the first time.
- **Try an example** (above most small tools) fills the tool with a made-up sample, so you can see what it does before you paste your own.
- **Workspace**: the folder that holds your repositories, picked once in the side bar. EF Core migrations, User secrets, NuGet packages, .NET SDKs, `.http` files and the repository tools all use it; picking a folder in any of them changes it for all.
- **Groups** in the side bar fold away with a click on their title.
- **Settings** (under the side bar) turns off the tools you don't use, one by one or a whole group: they leave the side bar, the home page, search, Recent and paste anything, and are never loaded. A tool turned off while open is closed and lets go of its memory.
- **Recent**: the last tools you used, as tiles under the search box.
- The window opens where you left it, with the same size.
- **Close** next to a folder (EF Core migrations, User secrets, NuGet packages, .NET SDKs, .http files) or **Close solution** (Test coverage) forgets it in that tool, so it isn't scanned again at the next start.
- **Memory**: the app keeps only a small amount of spare memory, and gives memory back to the system a few seconds after it goes to the background. **About** (under the side bar) shows the memory in use, frees it on demand and opens the logs folder.
- Messages show in a status line under the tool, never on top of its buttons.
- **Ctrl+K** jumps to the search box; type part of a tool's name or a keyword (`jwt`, `data uri`, `random`) and press **Enter** to open the first match.
- The **star** next to a tool puts it in *Favourites* at the top of the list.
- Each tool keeps what you typed while the app is open; switching tools loses nothing.
- **Theme**: follow the system, or force light or dark.
- The app checks GitHub for a new release at start-up and offers **Update and relaunch**.

### From the command line

`DevToolsHub --run <command>` hands a command to the running app and returns at once. It is meant for keyboard shortcuts set in your desktop's own settings, on systems where an app can't see keys pressed in other apps (Linux, macOS):

| Command | What it does |
|---|---|
| `appsettings.next` | appsettings ↔ flat keys, *Copy one by one*: copies the next key or value |
| `appsettings.back` | the same, one step back |

The commands answer only while the tool that offers them is on. On Windows the same keys work without any setup.

### Where things are kept

Settings live in one file: `%APPDATA%\DevToolsHub\settings.json` on Windows, `~/.config/DevToolsHub/settings.json` on Linux, `~/Library/Application Support/DevToolsHub/settings.json` on macOS. It never holds passwords or secret values. Test coverage keeps its history in `collector.sqlite`, and tools write their logs to `logs/hub-<date>.log` (kept 14 days), both in the local application data folder (`%LOCALAPPDATA%\DevToolsHub` or `~/.local/share/DevToolsHub`).

## How it's built

- `src/DevToolsHub`: the shell. Side bar, search, favourites, theme, status bar, settings file, updates.
- `src/DevToolsHub.Abstractions`: the contract with the modules (`IToolModule`, `IToolHost`, settings, dialogs, clipboard, status messages). No UI framework, no packages.
- `src/Modules/<Name>/DevToolsHub.<Name>.Core`: what a module does, without any UI. The .NET base library, plus a package only where it's needed (the `.http` module reads OpenAPI descriptions with Microsoft.OpenApi, test coverage keeps its history with EF Core and SQLite, the connection test uses Microsoft.Data.SqlClient).
- `src/Modules/<Name>/DevToolsHub.<Name>.UI`: its view models and Avalonia views.
- `external/AppKit`: shared updater and helpers ([archteck/AppKit](https://github.com/archteck/AppKit)), as a git submodule.

A module is a class that implements `IToolModule`:

```csharp
public sealed class PasswordGeneratorTool : IToolModule
{
    public string Id => "password-generator";
    public string Title => "Password generator";
    public string Description => "Random passwords of the length and characters you choose";
    public ToolGroup Group => ToolGroup.Generate;
    public string Badge => "**";
    public IReadOnlyList<string> Keywords { get; } = ["password", "random", "secret"];
    public object CreateViewModel(IToolHost host) => new PasswordGeneratorViewModel(host);
}
```

The shell lists the modules in `ModuleCatalog` (no plugin loading), creates a module's view model the first time it's opened, and shows it with the view of the same name (`XxxViewModel` → `XxxView`).

## Plan

1. **Foundation** (0.1.0): shell, contract, settings, updater, CI, and the first two small tools.
2. **EfMigrationsUI and HttpFileUI as modules** (0.2.0), and the hub's own look.
3. **SecretsUI, PackagesUI and DotnetEnvUI as modules** (0.3.0).
4. **CollectorUI and KiotaUiClient as modules** (1.0.0). The coverage history moves to the hub's own SQLite database (copied from CollectorUI the first time), Kiota's recent clients move to the settings file, and both log to the hub's log folder instead of Serilog.
5. **More small tools** (1.1.0): text encoder, JWT, timestamps, GUIDs, hashes, JSON. The old apps point to DevToolsHub and are archived.
6. **.NET and text tools** (1.2.0): appsettings ↔ flat keys for Azure, JSON to C#, regex tester, text diff, cron, certificates.
7. **IIS, web.config and SQL** (1.3.0): appsettings grid and copy one by one with global keys, SQL connection strings, web.config transforms, assembly info, machine key; files in Compare texts.
8. **More developer tools** (1.4.0): SQL formatter with EF Core parameters, XML and XPath, text and lists, number bases, GZip and Brotli; acknowledgements.
9. **Less clicking** (1.5.0): paste anything and drop anything open the right tool, recent tools, appsettings compare and environment files, changed words in Compare texts, window placement remembered.
10. **Lighter** (1.6.0): a view that stayed in memory after each visit to EF Core migrations, smaller GC budget, memory given back in the background, ReadyToRun builds; Base64 previews and Open; close folders and solutions; OpenAPI to one `.http` file per tag or per request.
11. **More for every day** (1.7.0): JSON ⇄ YAML, JSONPath in the JSON formatter, string escaper, URL parser, test data and lorem ipsum, SQL table to C#, JSON log viewer. All written here: no new packages.
12. **Easier to find your way** (1.8.0): home page, *Try an example*, one workspace folder for every tool that scans repositories, folding groups, a status line instead of the toast, clearer buttons; three views that stayed in memory after a visit (`.http` files, API client generator, .NET SDKs); and a new *Repositories* group: git repositories, forgotten secrets, project inventory. No new packages.
13. **Tidier projects** (1.9.0): turn off the tools you don't use, a simpler appsettings screen, `.sln` to `.slnx`, and package versions and shared properties moved to `Directory.Packages.props` and `Directory.Build.props`. No new packages.
14. **Day-to-day project files** (1.10.0): `.gitignore` editor with `dotnet new gitignore`, SQL Server connection test (Microsoft.Data.SqlClient), `launchSettings.json` and environment variables editor, following a log as it grows.
15. Next ideas: an `.editorconfig` editor with the .NET rules and their values, Markdown preview, colour converter, QR codes.

## Building

```bash
git clone --recurse-submodules https://github.com/archteck/DevToolsHub.git
cd DevToolsHub
dotnet build
dotnet test
dotnet run --project src/DevToolsHub
```

Needs the .NET 11 SDK. Releases are built by GitHub Actions for Windows, Linux and macOS when a `v*` tag is pushed.

## Acknowledgements

DevToolsHub stands on these open-source projects. Thank you to their authors.

**Used by the app**

| Project | Used for | License |
|---|---|---|
| [Avalonia](https://github.com/AvaloniaUI/Avalonia) | The UI framework, its Fluent theme and the Inter font package | MIT |
| [Inter](https://github.com/rsms/inter) | The UI font (shipped with Avalonia.Fonts.Inter) | SIL Open Font License 1.1 |
| [AvaloniaEdit](https://github.com/AvaloniaUI/AvaloniaEdit) | The text editor of the `.http` files tool | MIT |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | View models: observable properties and commands | MIT |
| [Microsoft.OpenApi](https://github.com/microsoft/OpenAPI.NET) (and its YAML reader) | Reading OpenAPI descriptions in the `.http` files and API client tools | MIT |
| [Microsoft.Data.SqlClient](https://github.com/dotnet/SqlClient) | The SQL Server connection test | MIT |
| [Entity Framework Core](https://github.com/dotnet/efcore) and [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) | The test coverage history, and reading the old apps' databases once | MIT |
| [SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw) | The native SQLite library under Microsoft.Data.Sqlite | Apache 2.0 |
| [SQLite](https://sqlite.org) | The database engine | Public domain |
| [.NET](https://github.com/dotnet/runtime) | The runtime and base library everything else is built on | MIT |

**Tools the app runs for you (installed separately, not shipped with it)**

| Project | Used by | License |
|---|---|---|
| [Kiota](https://github.com/microsoft/kiota) | API client generator | MIT |
| [dotnet-ef](https://github.com/dotnet/efcore) | EF Core migrations | MIT |
| [ReportGenerator](https://github.com/danielpalme/ReportGenerator) | Test coverage reports | Apache 2.0 |
| [coverlet](https://github.com/coverlet-coverage/coverlet) | Test coverage, in your test projects | MIT |
| [Azure Artifacts Credential Provider](https://github.com/microsoft/artifacts-credprovider) | NuGet packages, sign-in to Azure Artifacts feeds | MIT |

**Used to build and test it**

| Project | License |
|---|---|
| [xUnit.net](https://github.com/xunit/xunit) | Apache 2.0 |
| [NSubstitute](https://github.com/nsubstitute/NSubstitute) | BSD 3-Clause |

**Inspiration**

The idea of one app with many small developer tools comes from [DevToys](https://github.com/DevToys-app/DevToys) (MIT). DevToolsHub shares no code, design or assets with it: its tools are written from the formats' own documentation.

The web.config transform tool follows the documented XDT syntax of Visual Studio and Web Deploy, and the connection string tool the documented keywords of Microsoft.Data.SqlClient (which its connection test then uses as a package).

## License

MIT, see [LICENSE](LICENSE).
