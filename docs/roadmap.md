# Versions and plan

[← DevToolsHub](../README.md)

What each version brought, and what comes next. Every version is on the [releases page](https://github.com/archteck/DevToolsHub/releases).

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
15. **Editor settings and colours** (1.11.0): `.editorconfig` editor with every .NET and C# rule, its values, a severity and an example for each value, naming rules and analyzer severities; colour converter (HEX, RGB, HSL, HSV, XAML, C#) with contrast. No new packages.
16. **One-click .editorconfig** (1.12.0): profiles (basics, .NET defaults written out, SDK template, Modern C#, Strict) applied whole or merged into an existing file, with every change listed before it is applied; analyzer options; more rules; links to each rule's Microsoft docs. No new packages.
17. **Every analyzer rule** (1.13.0): every CA, IDE and StyleCop rule and every CA option in the `.editorconfig` tool, with its category, default and AnalysisMode, filters by category and by what is set, links between rules and their options; a Hardened profile with Microsoft's recommended rules, and every rule written out in the complete profile. No new packages.
18. **Change framework, go down a profile** (1.14.0): central package versions lets you pick or type the value of each shared property (projects on different frameworks, `net8.0` to `net11.0`) and writes `global.json`; `.editorconfig` switches to a lighter profile (taking out what it doesn't have) and scores the file and each profile on editor basics, code style, security, reliability, performance, usage and design; close a tool (✕ or Ctrl+W); file pickers open in the workspace. No new packages.
19. **See what changes** (1.15.0): central package versions shows each file as a diff, moves `ManagePackageVersionsCentrally` out of `Directory.Build.props` instead of repeating it, starts from what `global.json` already says and offers the installed SDKs; every rule and option of the `.editorconfig` tool has an example; naming rules that Visual Studio's editor accepts without errors. No new packages.
20. **Easier on the eyes, safer to write** (1.16.0): search opens the tool you mean, a compact side bar and clearer buttons and borders, colours and Ctrl+F for JSON, SQL, XML, YAML and C#, panes you can resize, a history of messages, and Cancel on every scan; central package versions writes all its files or none, with Undo; and three new tools: settings matrix, stack trace, clean bin and obj. No new packages.
21. **Your logs, your data** (1.17.0): the log viewer (before, JSON log viewer) reads Serilog text files too, by their lines or by the app's `outputTemplate`; test data in the shape of a JSON you paste, with nested objects and lists. No new packages.
22. **Dependabot without the YAML** (1.18.0): create and edit the `dependabot.yml` of each repository with plain options, keeping its comments, and see on a calendar when it runs. No new packages.
