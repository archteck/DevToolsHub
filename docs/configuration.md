# Configuration

[← DevToolsHub](../README.md) · [Using the app](using-the-app.md)

The settings files of a .NET app and of its editor, each with an editor that knows what goes in it. User secrets was the SecretsUI app.

- [User secrets](#user-secrets)
- [Launch settings](#launch-settings)
- [.editorconfig](#editorconfig)
- [Settings matrix](#settings-matrix)
- [Translations](#translations)
- [appsettings ↔ flat keys](#appsettings--flat-keys)
- [web.config transforms](#webconfig-transforms)
- [IIS machine key](#iis-machine-key)

## User secrets

Lists the projects with a `UserSecretsId` and the secret stores no project uses any more. Shows the secrets hidden by default, edits, adds and removes them, copies them as JSON or environment variables, and adds a `UserSecretsId` to a project. **Changes** lists what you added, changed and removed since you opened them, with the values hidden too. Was the SecretsUI app.

![User secrets](images/secrets.png)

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

Every `appsettings.json` and `appsettings.<Environment>.json` of a project side by side, one row per key and one column per environment, to see what an environment lacks before it is deployed. A cell shows the value, greyed when it comes from the base file, or says **missing** (other environments set the key, and neither this one nor the base file does) or **needs a value** (a token such as `#{Name}#`, `$(Name)` or `__Name__` that nothing fills in, or an empty value next to a Library that lacks it). An **empty** value without a Library to compare with isn't marked: the deployment may fill it in.

**Paste Library** adds the variables of an Azure DevOps Library group for the environment you pick: the JSON of `az pipelines variable-group show`, rows copied from the grid, or `key=value` lines. The tokens they fill in stop being marked, and a variable that no file reads shows up, usually a typo. The variables stay in memory only. Filter by key, to the ones **To look at**, or to the ones that are **Different** between environments. Passwords, keys and every value of your user secrets are hidden until **Show secrets**, and **Copy CSV** takes the table to Excel as it shows.

The **Code** column says what the project's code, and the projects it references, does with each setting. It follows `IConfiguration`, `GetConnectionString`, and the classes sections are bound to (`Configure<T>`, `AddOptions<T>`, `Get<T>`, `Bind`), also through your own methods. Nothing is built or run.

| Code | Means |
|---|---|
| **required** | The code throws without it: `?? throw`, `GetRequiredSection`, `[Required]`, a record's parameter with no default |
| **read** | The code uses it. Without a value it gets null, zero or empty, or it checks first |
| **optional** | The code has a default, or the value may be absent |
| **.NET** | ASP.NET Core, the host or a package reads it by itself: `Logging`, `AllowedHosts`, `Kestrel`... |
| **can't tell** | Something may read it: a key put together when the app runs, the whole configuration given to a package, the name in a text of the code |
| **not read** | No code found that reads it: left over, or a typo |

A setting the code reads and no file has gets its own row. **Not in the files** doesn't say that it is missing on the server: environment variables, a key vault and the server's own settings can't be seen from here. **Only this machine** means that your user secrets or `launchSettings.json` set it for Development, so the other environments need their own. Select a row to see where the code reads it, and **Open code** to go to the line.

When the project has user secrets on your computer, the first column shows them. **Only here** marks a setting that the code reads and no `appsettings` file has, not even empty: it works for you, and for nobody else. **Add to appsettings.json** puts those in the base file with an empty value, never the one in your user secrets, after showing the change. A user secret that the code isn't sure to read shows without a mark. An empty value isn't the same as none: until something fills it in, a default in the code (`??`) no longer counts, and reading it as a number or as true/false fails. The app sees only the user secrets of your computer: what a colleague forgot shows as **not in the files**.

**Add missing** puts the settings the picked environment lacks in its `appsettings` file, inside the sections it already has and without a value. The change shows as a diff before it is written, comments and layout stay, and **Undo** takes it back.

**Copy missing** gives the names the picked environment needs, never a value: as variables for the Library, or as JSON for its `appsettings` file. The File Transform task of Azure Pipelines only fills keys that a file already has, so a setting that is in no file needs both.

![Settings of every environment side by side, with what the code reads](images/settings-matrix.png)

## Translations

The `.resx` files of the folder with their languages side by side: `Strings.resx`, `Strings.pt.resx` and `Strings.fr.resx` are one table, with a row for each key and a column for each language. Only texts are compared, not images or the layout of a form. A cell shows the text, or what is wrong with it:

| Cell | Means |
|---|---|
| **missing** | The language doesn't have the key, so the app shows the default text. In the default column, only some languages have it, and the others have nothing to show |
| **empty** | The key is there without a text, and the app shows nothing, not even the default |
| marked text | The placeholders (`{0}`, `{name}`) aren't the ones of the default: a number that the code doesn't fill in fails when the text is shown |
| greyed text | The same as the default, or taken from the parent language, as `pt-BR` does from `pt` |

A language that other files of the project have, and this one doesn't, shows as a column where everything is missing. `<NeutralLanguage>` in the project, or `NeutralResourcesLanguage` in `AssemblyInfo.cs`, says the language of the default file, so its own regions (`en-GB` over `en`) aren't asked for every text. Without a default file, as ASP.NET Core allows, the languages are compared with each other. Filter by key or by text, to the ones **To look at**, or to the ones that are the **Same as default** and may still need a translation. Select a row to read the whole texts and the comment, and **Open file** to go to the line.

**Copy missing** takes to Excel, or to whoever translates, the keys the picked language lacks, the text to translate and an empty column. **Paste translations** reads them back, from cells or from JSON with keys and texts, and shows the change as a diff before the file is written. Only those texts change in the file, and **Undo** takes it back. Nothing is translated by the app, and nothing leaves your computer.

![The languages of a .resx file side by side, with what each one lacks](images/translations.png)

## appsettings ↔ flat keys

Turns `appsettings.json` (plus an optional environment file on top, such as `appsettings.Production.json`) into flat keys: `Section:Key`, `Section__Key` or `Section.Key` (Azure DevOps variable groups and the File Transform task), arrays as `Section:0`. Pick an `appsettings.<Environment>.json` from the files next to the base, and tick **Only the settings this file changes or adds** to get just what the environment's variable group needs. Copy them as `key=value` lines, the JSON for **Azure App Service → Environment variables → Advanced edit** (with or without slot setting), a `.env` file, a flat JSON object or a YAML name/value list, or see them in a **key / value grid**. The options sit in three labelled rows (**Key style**, **Output**, **Filter**), and the environment file's box only opens once you open or paste one. **Copy one by one...** (under the grid) fills a grid such as an Azure DevOps library: each press of **Ctrl+Alt+→** copies the next key, then its value, then the next key; **Ctrl+Alt+←** goes back. On Windows the keys work while the browser has the focus; on Linux and macOS bind any key in the desktop's shortcut settings to `DevToolsHub --run appsettings.next` / `appsettings.back`. A small always-on-top window shows what comes next. **Back to JSON** does the reverse: paste flat keys (`:` or `__`), a `.env` file or the Azure JSON and get the nested `appsettings.json`. **Compare** puts two settings files side by side, key by key (base and environment, or Staging and Production): what changed, what only one side has, and the differences copied as text.

![appsettings to Azure App Service settings](images/appsettings-azure.png)

![appsettings as a key / value grid, with Copy one by one](images/appsettings-grid.png)

![Two environment files compared key by key](images/appsettings-compare.png)

## web.config transforms

Applies `Web.Release.config` (XDT: `Replace`, `Insert`, `InsertIfMissing`, `InsertBefore/After`, `Remove`, `RemoveAll`, `SetAttributes`, `RemoveAttributes`, with `Match`, `Condition` and `XPath`) to a `web.config` and shows the lines that change and what each transform did, before you deploy to IIS. Saves the result.

![web.config transform preview](images/web-config-transform.png)

## IIS machine key

A `<machineKey>` for `web.config` with random keys, the same on every server of a web farm.
