# Packages and SDKs

[← DevToolsHub](../README.md) · [Using the app](using-the-app.md)

What your projects and your machine have installed: NuGet packages and where they come from, SDKs, runtimes, tools and templates. NuGet packages was the PackagesUI app and .NET SDKs and runtimes was DotnetEnvUI.

- [NuGet packages](#nuget-packages)
- [.NET SDKs and runtimes](#net-sdks-and-runtimes)
- [.NET tools and templates](#net-tools-and-templates)
- [Central package versions](#central-package-versions)
- [nuget.config](#nugetconfig)

## NuGet packages

Reads the package versions from the project files, `Directory.Build.props` and `Directory.Packages.props` (no restore), checks them on the feeds of your `NuGet.Config` (private feeds and Azure Artifacts too), shows outdated, vulnerable and deprecated packages, and writes new versions back into the files. A login of yours is never sent to a server that only the repository's `nuget.config` names: add the feed to your own with `dotnet nuget add source` if you trust it. **Preview** shows the lines that change in each file before they are written, and they stay on screen after an update. Was the PackagesUI app.

![NuGet packages](images/packages.png)

**Vulnerable packages inside others.** Most known vulnerabilities are in packages that no project asks for: they come with another. They are in the list too, marked **Inside another**, with the version that fixes them, who brings them and in which projects, so you know which package to update. They are read from what the last restore left in `obj` (nothing is restored or built), and checked against the list of vulnerable packages that nuget.org publishes, the same `dotnet restore` uses: the whole list is downloaded, so nobody is told which packages you have. A project that was never restored, or feeds without such a list, are said to be unchecked, never taken as clean.

![A vulnerable package that comes inside another, and who brings it](images/packages-inside.png)

## .NET SDKs and runtimes

Lists the installed SDKs and runtimes, shows which SDK each `global.json` picks, selects the superseded patches and removes them the right way for how they were installed. Was the DotnetEnvUI app.

![.NET SDKs and runtimes](images/dotnet-sdks.png)

## .NET tools and templates

The global tools (`dotnet tool install -g`) and the template packages of `dotnet new` on this machine, with the version installed and the newest on your NuGet feeds. **Update** takes the ticked ones there, one after the other, and shows each command and what `dotnet` answers; every row also has its own **Update**. Untick a package to leave it alone, now and the next times. **Stop** lets the one in progress finish, because stopping `dotnet` halfway could break a tool. Previews are only offered when you ask, or for a package already on one.

`dotnet new` removes the installed templates before it downloads the new ones. When that download fails, the tool puts the old ones back. Templates installed from a file are listed but not updated, and the ones that come with the SDK are updated with it.

![Global tools and templates with newer versions](images/dotnet-tools-templates.png)

## Central package versions

Moves a repository to central package management: every `Version` of its `PackageReference` items goes to one `Directory.Packages.props` (`ManagePackageVersionsCentrally`). When projects asked for different versions, the highest wins, or each keeps its own as `VersionOverride`. Existing `Directory.*.props` files get only what they lack, and a `ManagePackageVersionsCentrally` in `Directory.Build.props` (or in a project) moves to `Directory.Packages.props`. **Files** lists what will be written with the lines added and removed, and shows each one as a diff (or whole) before **Write the files**; the projects keep their layout, comments and line endings. It is all or nothing: if one file can't be written (open elsewhere, read-only, changed since the scan), the ones already written are put back. **Undo** puts every file back as it was, for as long as the tool is open, and leaves alone files you changed after that. **Restore**, offered once the files are written, runs `dotnet restore` to see that every package is found, and shows the errors if not.

**Properties** lists what `Directory.Build.props` already sets and what every project repeats (`TargetFramework`, `Nullable`, `ImplicitUsings`, `LangVersion`...), with the values found and where. Tick a property to move it to `Directory.Build.props`; pick one of its values or type a new one to change it. That is also how a repository changes framework: projects on `net8.0` and `net10.0` (or one project alone, or a framework already in `Directory.Build.props`) go to `net11.0` in one step, moved or left in each project. The packages tied to the framework (`Microsoft.Extensions.*`, EF Core, ASP.NET Core) keep their versions: the plan says so, and **NuGet packages** updates them.

**global.json** creates the file at the repository's root, or changes the one there: the SDK version (the installed SDKs are listed, with the one that fits the framework picked; `11.0.100` for `net11.0` when none is installed), `rollForward`, previews, and `test.runner` for Microsoft.Testing.Platform. It starts from what the file says, and its other values stay.

![Moving package versions to Directory.Packages.props](images/central-packages.png)

![Every project moved to net11.0, with global.json](images/central-packages-framework.png)

![What changes in global.json, as a diff](images/central-packages-diff.png)

## nuget.config

The package sources of each repository, and which packages may come from each one. With a private feed and nuget.org side by side, anyone can publish a package with the name of one of yours on nuget.org; saying that `MyCompany.*` only comes from your feed closes that door.

**Check** says what to fix and shows where each package of the repository would come from, as you type. **Make it safer** ignores the sources set up on each computer, sends everything else to nuget.org, and makes new versions of nuget.org wait 72 hours (.NET SDK 11 and later), the time a bad one usually takes to be found. It also warns about `http` sources and passwords in plain text, without showing them.

Only what you edit changes in the file: comments and other sections stay. For a repository without one, **Create one** starts it. After saving, **Restore** runs `dotnet restore` to check that the packages still come.

![Two sources, and what Make it safer changes in the file before it is saved](images/nuget-config.png)
