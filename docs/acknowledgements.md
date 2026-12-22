# Acknowledgements

[← DevToolsHub](../README.md)

DevToolsHub stands on these open-source projects. Thank you to their authors.

**Used by the app**

| Project | Used for | License |
|---|---|---|
| [Avalonia](https://github.com/AvaloniaUI/Avalonia) | The UI framework, its Fluent theme and the Inter font package | MIT |
| [Inter](https://github.com/rsms/inter) | The UI font (shipped with Avalonia.Fonts.Inter) | SIL Open Font License 1.1 |
| [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons) | The icons (their drawings, copied into the source) | MIT |
| [AvaloniaEdit](https://github.com/AvaloniaUI/AvaloniaEdit) | The text editor of the `.http` files tool | MIT |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | View models: observable properties and commands | MIT |
| [Microsoft.OpenApi](https://github.com/microsoft/OpenAPI.NET) (and its YAML reader) | Reading OpenAPI descriptions in the `.http` files and API client tools | MIT |
| [Roslyn](https://github.com/dotnet/roslyn) (Microsoft.CodeAnalysis.CSharp) | Reading C# in the endpoint map, the settings matrix, EF Core migrations and the dependency injection check | MIT |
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

The `.editorconfig` tool's list of analyzer rules and options comes from the [.NET SDK analyzers' rule list](https://github.com/dotnet/sdk) (MIT), the [.NET documentation](https://github.com/dotnet/docs) (CC BY 4.0, © Microsoft: rule titles, descriptions and options, some shortened) and the [StyleCop.Analyzers documentation](https://github.com/DotNetAnalyzers/StyleCopAnalyzers) (MIT, © Tunnel Vision Laboratories). The app doesn't ship or run StyleCop.Analyzers.

The web.config transform tool follows the documented XDT syntax of Visual Studio and Web Deploy, and the connection string tool the documented keywords of Microsoft.Data.SqlClient (which its connection test then uses as a package).
