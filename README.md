# DevToolsHub

One desktop app (Avalonia, .NET 11) for the tools a .NET developer reaches for every day. It brings together the ArchTeck apps (user secrets, NuGet packages, EF Core migrations, `.http` files, .NET SDKs, test coverage and Kiota) as modules of one window, next to small utilities such as Base64 and a password generator.

Everything runs on your machine: no account, no telemetry, no keys.

![Sending a request from a .http file](docs/images/http.png)

## What's in it

| Tool | What it does |
|---|---|
| **EF Core migrations** | Finds every `DbContext` in your repositories and lists its migrations from the source files, without a build. Checks which are applied, adds, removes, applies or reverts migrations, shows their code and makes SQL scripts, with `dotnet ef` underneath. A connection string typed here is only kept in memory. Was the EfMigrationsUI app. |
| **.http files** | Opens, edits (with colours) and sends the requests of `.http` files, in the Visual Studio syntax plus the REST Client and Rider extras. Environments from `http-client.env.json`, user secrets, named requests whose responses feed the next request, curl export, and new files from an OpenAPI description. Was the HttpFileUI app. |
| **File ↔ Base64** | Drop a file to get its Base64, URL-safe Base64 or `data:` URI. Paste Base64 or a data URI to get the file back: the type is recognised from its first bytes (PNG, JPEG, PDF, ZIP, JSON...), images get a preview, and it can be saved with the right extension. |
| **Password generator** | Passwords of any length from 4 to 1024, with the kinds of characters you choose, your own set of symbols, no look-alike characters if you want, and at least one character of each kind. Shows the entropy in bits. Uses the operating system's secure random number generator. |

The other apps join as modules next: see the plan below. A module that came from an app reads that app's settings the first time (and leaves its file alone), so the folders you had picked are still there.

![EF Core migrations](docs/images/ef-migrations.png)

![The password generator](docs/images/passwords.png)

## Using it

- **Ctrl+K** jumps to the search box; type part of a tool's name or a keyword (`jwt`, `data uri`, `random`) and press **Enter** to open the first match.
- The **star** next to a tool puts it in *Favourites* at the top of the list.
- Each tool keeps what you typed while the app is open; switching tools loses nothing.
- **Theme**: follow the system, or force light or dark.
- The app checks GitHub for a new release at start-up and offers **Update and relaunch**.

Settings live in one file: `%APPDATA%\DevToolsHub\settings.json` on Windows, `~/.config/DevToolsHub/settings.json` on Linux, `~/Library/Application Support/DevToolsHub/settings.json` on macOS. It never holds passwords or secret values.

## How it's built

- `src/DevToolsHub`: the shell. Side bar, search, favourites, theme, status bar, settings file, updates.
- `src/DevToolsHub.Abstractions`: the contract with the modules (`IToolModule`, `IToolHost`, settings, dialogs, clipboard, status messages). No UI framework, no packages.
- `src/Modules/<Name>/DevToolsHub.<Name>.Core`: what a module does, without any UI. The .NET base library, plus a package only where it's needed (the `.http` module reads OpenAPI descriptions with Microsoft.OpenApi).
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
3. SecretsUI, PackagesUI and DotnetEnvUI, with one working folder shared by the project tools.
4. CollectorUI and KiotaUiClient (EF Core databases, copied from the old apps on first run). Version 1.0.0.
5. More small tools: text Base64, GUIDs, JWT, hashes, JSON, URLs, timestamps, then regex, diff, JSON to C#, certificates...
6. The old apps get a last release that points to DevToolsHub and are archived.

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
