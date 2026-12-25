# DevToolsHub

One desktop app (Avalonia, .NET 11) for the tools a .NET developer reaches for every day. It brings together the ArchTeck apps (user secrets, NuGet packages, EF Core migrations, `.http` files, .NET SDKs, test coverage and Kiota) as modules of one window, next to small utilities such as Base64 and a password generator.

Everything runs on your machine: no account, no telemetry, no keys. The app only goes on the network when a tool needs it (your `.http` requests, NuGet feeds, OpenAPI descriptions for Kiota) and to look for a new release on GitHub: [what goes on the network, what is deleted, and what it can't promise](docs/safety.md).

![The home page: the state of the workspace, favourites and recent tools](docs/images/home.png)

## Install

1. Download the zip for your system from the [latest release](https://github.com/archteck/DevToolsHub/releases/latest): `DevToolsHub-win-x64.zip`, `DevToolsHub-linux-x64.zip` or `DevToolsHub-osx-x64.zip`.
2. Unzip it anywhere and run `DevToolsHub` (`DevToolsHub.exe` on Windows). It is self-contained: no .NET runtime to install. On Linux, `chmod +x DevToolsHub` if the file isn't executable.
3. From then on the app looks for new releases at start-up and offers **Update and relaunch**.

Some tools drive the .NET tooling on your machine (the .NET SDK, `dotnet ef`, Kiota, ReportGenerator, `git`) and say so when one is missing.

## Tools

64 tools in eleven groups. Each page has what every tool does, with screenshots.

| Group | Tools |
|---|---|
| [Repositories](docs/repositories.md) | [Git repositories](docs/repositories.md#git-repositories), [Ready for a PR](docs/repositories.md#ready-for-a-pr), [Forgotten secrets](docs/repositories.md#forgotten-secrets), [Project inventory](docs/repositories.md#project-inventory), [.gitignore](docs/repositories.md#gitignore), [Dependabot](docs/repositories.md#dependabot) |
| [GitHub](docs/github.md) | [Pull requests](docs/github.md#pull-requests), [Repository check-up](docs/github.md#repository-check-up), [Upgrade all repositories](docs/github.md#upgrade-all-repositories), [Who uses a package](docs/github.md#who-uses-a-package) |
| [Packages and SDKs](docs/packages-and-sdks.md) | [NuGet packages](docs/packages-and-sdks.md#nuget-packages), [.NET SDKs and runtimes](docs/packages-and-sdks.md#net-sdks-and-runtimes), [.NET tools and templates](docs/packages-and-sdks.md#net-tools-and-templates), [Central package versions](docs/packages-and-sdks.md#central-package-versions), [nuget.config](docs/packages-and-sdks.md#nugetconfig) |
| [Configuration](docs/configuration.md) | [User secrets](docs/configuration.md#user-secrets), [Launch settings](docs/configuration.md#launch-settings), [.editorconfig](docs/configuration.md#editorconfig), [Settings matrix](docs/configuration.md#settings-matrix), [Translations](docs/configuration.md#translations), [appsettings ↔ flat keys](docs/configuration.md#appsettings--flat-keys), [web.config transforms](docs/configuration.md#webconfig-transforms), [IIS machine key](docs/configuration.md#iis-machine-key) |
| [Build and diagnose](docs/build-and-diagnose.md) | [Test coverage](docs/build-and-diagnose.md#test-coverage), [Stack trace](docs/build-and-diagnose.md#stack-trace), [Clean bin and obj](docs/build-and-diagnose.md#clean-bin-and-obj), [Azure Pipelines](docs/build-and-diagnose.md#azure-pipelines), [Dependency injection](docs/build-and-diagnose.md#dependency-injection), [.NET assembly info](docs/build-and-diagnose.md#net-assembly-info), [Log viewer](docs/build-and-diagnose.md#log-viewer) |
| [Upgrade](docs/upgrade.md) | [.sln to .slnx](docs/upgrade.md#sln-to-slnx), [.NET upgrade](docs/upgrade.md#net-upgrade), [.NET Framework migration](docs/upgrade.md#net-framework-migration) |
| [HTTP and APIs](docs/http-and-apis.md) | [.http files](docs/http-and-apis.md#http-files), [API client generator](docs/http-and-apis.md#api-client-generator), [Compare APIs](docs/http-and-apis.md#compare-apis), [Endpoint map](docs/http-and-apis.md#endpoint-map), [URL parser](docs/http-and-apis.md#url-parser) |
| [Data and SQL](docs/data-and-sql.md) | [EF Core migrations](docs/data-and-sql.md#ef-core-migrations), [SQL connection strings](docs/data-and-sql.md#sql-connection-strings), [SQL formatter](docs/data-and-sql.md#sql-formatter), [SQL table to C#](docs/data-and-sql.md#sql-table-to-c) |
| [Encode and convert](docs/encode-and-convert.md) | [File ↔ Base64](docs/encode-and-convert.md#file--base64), [Text encoder](docs/encode-and-convert.md#text-encoder), [JWT](docs/encode-and-convert.md#jwt), [Timestamps](docs/encode-and-convert.md#timestamps), [JSON to C# classes](docs/encode-and-convert.md#json-to-c-classes), [Certificates](docs/encode-and-convert.md#certificates), [Number bases](docs/encode-and-convert.md#number-bases), [Colour converter](docs/encode-and-convert.md#colour-converter), [GZip and Brotli](docs/encode-and-convert.md#gzip-and-brotli), [String escaper](docs/encode-and-convert.md#string-escaper) |
| [Generate](docs/generate.md) | [Password generator](docs/generate.md#password-generator), [GUIDs](docs/generate.md#guids), [Hashes and checksums](docs/generate.md#hashes-and-checksums), [Test data and lorem ipsum](docs/generate.md#test-data-and-lorem-ipsum) |
| [Text](docs/text.md) | [JSON formatter](docs/text.md#json-formatter), [JSON ⇄ YAML](docs/text.md#json--yaml), [JSON ⇄ table](docs/text.md#json--table), [Regex tester](docs/text.md#regex-tester), [Compare texts](docs/text.md#compare-texts), [Cron expressions](docs/text.md#cron-expressions), [XML and XPath](docs/text.md#xml-and-xpath), [Text and lists](docs/text.md#text-and-lists) |

[One solution](docs/using-the-app.md#one-solution) puts what eight of them find in a solution on a single page, worst first, and opens each tool at the problem.

Start with [Using the app](docs/using-the-app.md): paste anything, drop a file anywhere, the workspace folder, search, favourites, settings and the command line.

## More

- [Using the app](docs/using-the-app.md): shortcuts, where settings are kept, the `--run` command line
- [Safety and privacy](docs/safety.md): what goes on the network, what is kept, what can be deleted
- [How it's built](docs/architecture.md): the projects, the module contract, building and testing
- [Versions and plan](docs/roadmap.md): what each version brought and the next ideas
- [Acknowledgements](docs/acknowledgements.md): the open-source projects it stands on

## License

MIT, see [LICENSE](LICENSE).
