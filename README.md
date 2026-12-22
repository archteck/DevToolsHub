# DevToolsHub

One desktop app (Avalonia, .NET 11) for the tools a .NET developer reaches for every day. It brings together the ArchTeck apps (user secrets, NuGet packages, EF Core migrations, `.http` files, .NET SDKs, test coverage and Kiota) as modules of one window, next to small utilities such as Base64 and a password generator.

Everything runs on your machine: no account, no telemetry, no keys. The app only goes on the network when a tool needs it (your `.http` requests, NuGet feeds, OpenAPI descriptions for Kiota) and to look for a new release on GitHub: [what goes on the network, what is deleted, and what it can't promise](docs/safety.md).

![The home page, with every group of tools](docs/images/home.png)

## Install

1. Download the zip for your system from the [latest release](https://github.com/archteck/DevToolsHub/releases/latest): `DevToolsHub-win-x64.zip`, `DevToolsHub-linux-x64.zip` or `DevToolsHub-osx-x64.zip`.
2. Unzip it anywhere and run `DevToolsHub` (`DevToolsHub.exe` on Windows). It is self-contained: no .NET runtime to install. On Linux, `chmod +x DevToolsHub` if the file isn't executable.
3. From then on the app looks for new releases at start-up and offers **Update and relaunch**.

Some tools drive the .NET tooling on your machine (the .NET SDK, `dotnet ef`, Kiota, ReportGenerator, `git`) and say so when one is missing.

## Tools

58 tools in seven groups. Each page has what every tool does, with screenshots.

| Group | Tools |
|---|---|
| [.NET projects](docs/dotnet-projects.md) | [EF Core migrations](docs/dotnet-projects.md#ef-core-migrations), [User secrets](docs/dotnet-projects.md#user-secrets), [NuGet packages](docs/dotnet-projects.md#nuget-packages), [.NET SDKs and runtimes](docs/dotnet-projects.md#net-sdks-and-runtimes), [.NET tools and templates](docs/dotnet-projects.md#net-tools-and-templates), [Test coverage](docs/dotnet-projects.md#test-coverage), [.sln to .slnx](docs/dotnet-projects.md#sln-to-slnx), [Central package versions](docs/dotnet-projects.md#central-package-versions), [Launch settings](docs/dotnet-projects.md#launch-settings), [.editorconfig](docs/dotnet-projects.md#editorconfig), [Settings matrix](docs/dotnet-projects.md#settings-matrix), [Stack trace](docs/dotnet-projects.md#stack-trace), [.NET upgrade](docs/dotnet-projects.md#net-upgrade), [.NET Framework migration](docs/dotnet-projects.md#net-framework-migration), [nuget.config](docs/dotnet-projects.md#nugetconfig), [Azure Pipelines](docs/dotnet-projects.md#azure-pipelines), [Dependency injection](docs/dotnet-projects.md#dependency-injection), [SQL table to C#](docs/dotnet-projects.md#sql-table-to-c), [Log viewer](docs/dotnet-projects.md#log-viewer), [appsettings ↔ flat keys](docs/dotnet-projects.md#appsettings--flat-keys), [JSON to C# classes](docs/dotnet-projects.md#json-to-c-classes) |
| [Repositories](docs/repositories.md) | [Git repositories](docs/repositories.md#git-repositories), [Ready for a PR](docs/repositories.md#ready-for-a-pr), [Forgotten secrets](docs/repositories.md#forgotten-secrets), [Project inventory](docs/repositories.md#project-inventory), [.gitignore](docs/repositories.md#gitignore), [Clean bin and obj](docs/repositories.md#clean-bin-and-obj), [Dependabot](docs/repositories.md#dependabot) |
| [HTTP and APIs](docs/http-and-apis.md) | [.http files](docs/http-and-apis.md#http-files), [API client generator](docs/http-and-apis.md#api-client-generator), [Compare APIs](docs/http-and-apis.md#compare-apis), [Endpoint map](docs/http-and-apis.md#endpoint-map), [URL parser](docs/http-and-apis.md#url-parser) |
| [IIS, web.config and SQL](docs/iis-web-config-and-sql.md) | [SQL connection strings](docs/iis-web-config-and-sql.md#sql-connection-strings), [web.config transforms](docs/iis-web-config-and-sql.md#webconfig-transforms), [.NET assembly info](docs/iis-web-config-and-sql.md#net-assembly-info), [IIS machine key](docs/iis-web-config-and-sql.md#iis-machine-key), [SQL formatter](docs/iis-web-config-and-sql.md#sql-formatter) |
| [Encode and convert](docs/encode-and-convert.md) | [File ↔ Base64](docs/encode-and-convert.md#file--base64), [Text encoder](docs/encode-and-convert.md#text-encoder), [JWT decoder](docs/encode-and-convert.md#jwt-decoder), [Timestamps](docs/encode-and-convert.md#timestamps), [String escaper](docs/encode-and-convert.md#string-escaper), [Certificates](docs/encode-and-convert.md#certificates), [Number bases](docs/encode-and-convert.md#number-bases), [Colour converter](docs/encode-and-convert.md#colour-converter), [GZip and Brotli](docs/encode-and-convert.md#gzip-and-brotli) |
| [Generate](docs/generate.md) | [Password generator](docs/generate.md#password-generator), [GUIDs](docs/generate.md#guids), [Hashes and checksums](docs/generate.md#hashes-and-checksums), [Test data and lorem ipsum](docs/generate.md#test-data-and-lorem-ipsum) |
| [Text](docs/text.md) | [JSON formatter](docs/text.md#json-formatter), [JSON ⇄ YAML](docs/text.md#json--yaml), [Regex tester](docs/text.md#regex-tester), [Compare texts](docs/text.md#compare-texts), [Cron expressions](docs/text.md#cron-expressions), [XML and XPath](docs/text.md#xml-and-xpath), [Text and lists](docs/text.md#text-and-lists) |

Start with [Using the app](docs/using-the-app.md): paste anything, drop a file anywhere, the workspace folder, search, favourites, settings and the command line.

## More

- [Using the app](docs/using-the-app.md): shortcuts, where settings are kept, the `--run` command line
- [Safety and privacy](docs/safety.md): what goes on the network, what is kept, what can be deleted
- [How it's built](docs/architecture.md): the projects, the module contract, building and testing
- [Versions and plan](docs/roadmap.md): what each version brought and the next ideas
- [Acknowledgements](docs/acknowledgements.md): the open-source projects it stands on

## License

MIT, see [LICENSE](LICENSE).
