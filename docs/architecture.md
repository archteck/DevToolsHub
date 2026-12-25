# How it's built

[← DevToolsHub](../README.md)

- `src/DevToolsHub`: the shell. Side bar, search, favourites, theme, status bar, settings file, updates.
- `src/DevToolsHub.Abstractions`: the contract with the modules (`IToolModule`, `IToolHost`, settings, dialogs, clipboard, status messages). No UI framework, no packages.
- `src/DevToolsHub.Controls`: Avalonia controls the modules share: the code editor with colours (AvaloniaEdit), the splitter between panes, the icons, and the two pieces every tool that scans a folder uses: `ToolHeader`, which puts its buttons and summary in the title row of the window, and `FolderPicker`. A table is a list of `TableRow`s under a `TableHeader`, which has the widths of its columns, lets the user drag them and keeps them by its `Key`; long names wrap with `Breaks`, and `FullText` gives every cut text a tooltip. A `SortTitle` in the header orders the table by its column: it changes a `TableSort` of the view model, which orders the rows and gives the text to keep in the settings. Tools don't share a page layout, each has the one its work needs, but they share the pieces: `EmptyState` for a pane with nothing yet (what will be there and the button that takes the next step), `ValueRow` and `CopyButton` for values to read and copy, `RadioButton.Seg` and `TabControl.Seg` for the views of a pane, and `FileDiff` (over `DiffView`), which the tools that edit project and settings files use to show what changes. Colours come from `Syntax`, by the name of the file.
- `src/Modules/<Name>/DevToolsHub.<Name>.Core`: what a module does, without any UI. The .NET base library, plus a package only where it's needed (the `.http` module reads and compares OpenAPI descriptions with Microsoft.OpenApi, test coverage keeps its history with EF Core and SQLite, the connection test uses Microsoft.Data.SqlClient, the endpoint map, the settings matrix, the EF Core migrations and the dependency injection check read C# with Roslyn).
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
    public string Icon => "Password";
    public IReadOnlyList<string> Keywords { get; } = ["password", "random", "secret"];
    public object CreateViewModel(IToolHost host) => new PasswordGeneratorViewModel(host);
}
```

The shell lists the modules in `ModuleCatalog` (no plugin loading), creates a module's view model the first time it's opened, and shows it with the view of the same name (`XxxViewModel` → `XxxView`).

`Icon` is a name in `IconPaths.cs`, which holds the drawings of the [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons) the app uses and nothing else. To add one, put it in the list in `tools/icons/generate.py` and run it.

## Building and testing

```bash
git clone --recurse-submodules https://github.com/archteck/DevToolsHub.git
cd DevToolsHub
dotnet build
dotnet test
dotnet run --project src/DevToolsHub
```

Needs the .NET 11 SDK. Releases are built by GitHub Actions for Windows, Linux and macOS when a `v*` tag is pushed.
