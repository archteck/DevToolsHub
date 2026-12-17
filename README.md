# DevToolsHub

One desktop app (Avalonia, .NET 11) for the tools a .NET developer reaches for every day. It brings together the ArchTeck apps (user secrets, NuGet packages, EF Core migrations, `.http` files, .NET SDKs, test coverage and Kiota) as modules of one window, next to small utilities such as Base64 and a password generator.

Everything runs on your machine: no account, no telemetry, no keys.

![Sending a request from a .http file](docs/images/http.png)

## What's in it

| Tool | What it does |
|---|---|
| **EF Core migrations** | Finds every `DbContext` in your repositories and lists its migrations from the source files, without a build. Checks which are applied, adds, removes, applies or reverts migrations, shows their code and makes SQL scripts, with `dotnet ef` underneath. A connection string typed here is only kept in memory. Was the EfMigrationsUI app. |
| **User secrets** | Lists the projects with a `UserSecretsId` and the secret stores no project uses any more. Shows the secrets hidden by default, edits, adds and removes them, copies them as JSON or environment variables, and adds a `UserSecretsId` to a project. Was the SecretsUI app. |
| **NuGet packages** | Reads the package versions from the project files, `Directory.Build.props` and `Directory.Packages.props` (no restore), checks them on the feeds of your `NuGet.Config` (private feeds and Azure Artifacts too), shows outdated, vulnerable and deprecated packages, and writes new versions back into the files. Was the PackagesUI app. |
| **.NET SDKs and runtimes** | Lists the installed SDKs and runtimes, shows which SDK each `global.json` picks, selects the superseded patches and removes them the right way for how they were installed. Was the DotnetEnvUI app. |
| **.http files** | Opens, edits (with colours) and sends the requests of `.http` files, in the Visual Studio syntax plus the REST Client and Rider extras. Environments from `http-client.env.json`, user secrets, named requests whose responses feed the next request, curl export, and new files from an OpenAPI description. Was the HttpFileUI app. |
| **Test coverage** | Opens a solution, finds its test projects, runs them with coverage and makes the HTML report with ReportGenerator. Keeps the history of each project, with a trend chart, and warns when a test project has no coverlet. Was the CollectorUI app (its database is copied over the first time). |
| **API client generator** | A front end for [Microsoft Kiota](https://github.com/microsoft/kiota): generates, updates and refreshes API clients from an OpenAPI URL or file, picks the endpoints in a tree, reads an existing `kiota-lock.json`, remembers recent clients and shows the equivalent `kiota` command for scripts or CI. Was the KiotaUiClient app. |
| **File ↔ Base64** | Drop a file to get its Base64, URL-safe Base64 or `data:` URI. Paste Base64 or a data URI to get the file back: the type is recognised from its first bytes (PNG, JPEG, PDF, ZIP, JSON...), images get a preview, and it can be saved with the right extension. |
| **Text encoder** | Text to and from Base64, Base64URL, URL encoding, HTML entities, hex (UTF-8) and Unicode escapes, as you type. **Swap** takes the result back as the input. |
| **JWT decoder** | Paste a token (with or without `Bearer`) to see its header, its claims with readable dates and whether it has expired. The signature is not checked: that needs the issuer's key. |
| **Timestamps** | Unix seconds, milliseconds or microseconds, .NET ticks or a date, shown as ISO 8601 (UTC and local), RFC 1123, ticks and "3 days ago". |
| **Password generator** | Passwords of any length from 4 to 1024, with the kinds of characters you choose, your own set of symbols, no look-alike characters if you want, and at least one character of each kind. Shows the entropy in bits. Uses the operating system's secure random number generator. |
| **GUIDs** | New GUIDs, random (v4) or time-ordered (v7), in any format (with or without hyphens, braces, C# initializer), up to 1000 at a time. Paste a GUID to see its version, and for v7 when it was created. |
| **Hashes and checksums** | MD5, SHA-1, SHA-256, SHA-384 and SHA-512 of text or of a file of any size, HMACs with a key, and a check against the checksum you expect. |
| **JSON formatter** | Formats (2 or 4 spaces), minifies and sorts JSON as you paste it. Accepts comments and trailing commas, and says on which line an error is. |
| **appsettings ↔ flat keys** | Turns `appsettings.json` (plus an optional environment file on top, such as `appsettings.Production.json`) into flat keys: `Section:Key`, `Section__Key` or `Section.Key` (Azure DevOps variable groups and the File Transform task), arrays as `Section:0`. Copy them as `key=value` lines, the JSON for **Azure App Service → Environment variables → Advanced edit** (with or without slot setting), a `.env` file, a flat JSON object or a YAML name/value list, or see them in a **key / value grid**. **Copy one by one** fills a grid such as an Azure DevOps library: each press of **Ctrl+Alt+→** copies the next key, then its value, then the next key; **Ctrl+Alt+←** goes back. On Windows the keys work while the browser has the focus; on Linux and macOS bind any key in the desktop's shortcut settings to `DevToolsHub --run appsettings.next` / `appsettings.back`. A small always-on-top window shows what comes next. **Back to JSON** does the reverse: paste flat keys (`:` or `__`), a `.env` file or the Azure JSON and get the nested `appsettings.json`. |
| **JSON to C# classes** | Paste JSON to get C# classes or records: types inferred from the values (int, long, double, bool, Guid, dates, lists, nested classes), properties missing from some items become nullable, and `[JsonPropertyName]` where the JSON name differs. |
| **Regex tester** | .NET regular expressions with the options (ignore case, multiline...), matches highlighted in the text, named and numbered groups, replace with `$1`/`${name}`, and the pattern copied as a C# string. Runs with a timeout. |
| **Compare texts** | Line by line diff of two texts or files (open or drop them, two at once fills both sides), ignoring case or whitespace if you want, with only the changes and some context or everything. |
| **Cron expressions** | What a cron expression means in plain English and its next runs in local time. 5 fields or 6 with seconds (Quartz, Hangfire), names like `MON` and macros like `@daily`. |
| **Certificates** | Open or drop a `.cer`, `.crt`, `.pem`, `.pfx` or `.p12` (or paste PEM) to see subject, issuer, validity (with a warning before it expires), thumbprints, SANs, key and usages. Passwords for `.pfx` are only kept in memory. |
| **SQL connection strings** | Paste a SQL Server connection string (straight from `appsettings.json` with its quotes is fine) to see each part under its usual name, and the usual mistakes: a port after `:` instead of `,`, no `Encrypt` with Microsoft.Data.SqlClient 4+, `TrustServerCertificate`, Windows login under IIS (the app pool identity), a password in the file, unknown keywords. Copies it clean for `appsettings.json`, an environment variable, an Azure DevOps variable or `web.config`. Nothing connects to the server. |
| **web.config transforms** | Applies `Web.Release.config` (XDT: `Replace`, `Insert`, `InsertIfMissing`, `InsertBefore/After`, `Remove`, `RemoveAll`, `SetAttributes`, `RemoveAttributes`, with `Match`, `Condition` and `XPath`) to a `web.config` and shows the lines that change and what each transform did, before you deploy to IIS. Saves the result. |
| **.NET assembly info** | Open or drop a DLL or EXE (from the IIS site folder, say) to see its assembly, file and product versions, target framework, Debug or Release, platform, strong name and references. The file is only read, never loaded. |
| **IIS machine key** | A `<machineKey>` for `web.config` with random keys, the same on every server of a web farm. |

A module that came from an app reads that app's settings the first time (and leaves its file alone), so the folders you had picked are still there.

![appsettings to Azure App Service settings](docs/images/appsettings-azure.png)

![appsettings copied one by one from the grid](docs/images/appsettings-grid.png)

![web.config transform preview](docs/images/web-config-transform.png)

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

- **Ctrl+K** jumps to the search box; type part of a tool's name or a keyword (`jwt`, `data uri`, `random`) and press **Enter** to open the first match.
- The **star** next to a tool puts it in *Favourites* at the top of the list.
- Each tool keeps what you typed while the app is open; switching tools loses nothing.
- **Theme**: follow the system, or force light or dark.
- The app checks GitHub for a new release at start-up and offers **Update and relaunch**.

Settings live in one file: `%APPDATA%\DevToolsHub\settings.json` on Windows, `~/.config/DevToolsHub/settings.json` on Linux, `~/Library/Application Support/DevToolsHub/settings.json` on macOS. It never holds passwords or secret values. Test coverage keeps its history in `collector.sqlite`, and tools write their logs to `logs/hub-<date>.log` (kept 14 days), both in the local application data folder (`%LOCALAPPDATA%\DevToolsHub` or `~/.local/share/DevToolsHub`).

## How it's built

- `src/DevToolsHub`: the shell. Side bar, search, favourites, theme, status bar, settings file, updates.
- `src/DevToolsHub.Abstractions`: the contract with the modules (`IToolModule`, `IToolHost`, settings, dialogs, clipboard, status messages). No UI framework, no packages.
- `src/Modules/<Name>/DevToolsHub.<Name>.Core`: what a module does, without any UI. The .NET base library, plus a package only where it's needed (the `.http` module reads OpenAPI descriptions with Microsoft.OpenApi, test coverage keeps its history with EF Core and SQLite).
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
3. **SecretsUI, PackagesUI and DotnetEnvUI as modules** (0.3.0). Each tool still keeps its own folder; one folder shared by the project tools can come later.
4. **CollectorUI and KiotaUiClient as modules** (1.0.0). The coverage history moves to the hub's own SQLite database (copied from CollectorUI the first time), Kiota's recent clients move to the settings file, and both log to the hub's log folder instead of Serilog.
5. **More small tools** (1.1.0): text encoder, JWT, timestamps, GUIDs, hashes, JSON. The old apps point to DevToolsHub and are archived.
6. **.NET and text tools** (1.2.0): appsettings ↔ flat keys for Azure, JSON to C#, regex tester, text diff, cron, certificates.
7. **IIS, web.config and SQL** (1.3.0): appsettings grid and copy one by one with global keys, SQL connection strings, web.config transforms, assembly info, machine key; files in Compare texts.
8. Next ideas: Windows services and IIS app pools (start, stop, recycle, see the identity), SQL formatter, XML formatter and XPath, colour converter...

## Building

```bash
git clone --recurse-submodules https://github.com/archteck/DevToolsHub.git
cd DevToolsHub
dotnet build
dotnet test
dotnet run --project src/DevToolsHub
```

Needs the .NET 11 SDK. Releases are built by GitHub Actions for Windows, Linux and macOS when a `v*` tag is pushed.

## License

MIT
