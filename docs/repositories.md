# Repositories

[← DevToolsHub](../README.md) · [Using the app](using-the-app.md)

Tools that look at every git repository under the workspace folder at once.

- [Git repositories](#git-repositories)
- [Forgotten secrets](#forgotten-secrets)
- [Project inventory](#project-inventory)
- [.gitignore](#gitignore)
- [Clean bin and obj](#clean-bin-and-obj)

## Git repositories

Every git repository under the workspace folder in one list: branch and upstream, staged, changed and new files, how far it is ahead or behind, and its last commit. Filter to the ones with changes, behind, ahead or not on `main`. **Fetch all** runs `git fetch --all --prune` everywhere; **Pull all** runs `git pull --ff-only` only in the repositories that are behind with no uncommitted changes and no local commits, and says on each row why the others were left alone. Uses the `git` on your PATH and never asks for a password.

![Every git repository of the workspace, with branch, changes and Pull all](images/git-repos.png)

## Forgotten secrets

Reads the configuration files of the workspace's repositories (`appsettings*.json`, `web.config` and other `.config` files, `launchSettings.json`, `.env` files, publish profiles) for passwords in connection strings, settings named like `Password`, `ApiKey`, `ClientSecret` or `Token`, and known key shapes (Azure storage keys, private keys, GitHub, AWS, Google, Slack and SendGrid tokens). Placeholders such as `__Token__`, `#{Var}#`, `$(Var)` or `${VAR}` are left alone. Values are shown masked, and each finding says whether git keeps the file (then the value is in the history: change it). Nothing leaves your computer.

![Passwords and keys found in the appsettings and web.config files of the workspace](images/secret-scan.png)

## Project inventory

Every `.csproj`, `.fsproj` and `.vbproj` under the workspace: target frameworks (from the project or its `Directory.Build.props`) and how long Microsoft supports them, SDK or old-style project, the SDK of the nearest `global.json`, project references and packages (with versions from `Directory.Packages.props`). Click a framework to see its projects, tick **Needs upgrade** for the ones out of support or ending within six months, and export the list as CSV for Excel.

![The target frameworks, SDK and packages of every project](images/project-inventory.png)

## .gitignore

The `.gitignore` of every repository of the workspace, in an editor. **dotnet new gitignore** (when a .NET SDK is installed) brings the SDK's full Visual Studio / .NET file, made with `--force`, and keeps at the end the lines your old file had and the template hasn't; blocks for publish output and IIS, secrets and local settings, Rider, VS Code, Node and each OS add only the lines missing. After saving, it lists the files git still tracks although they are now ignored, and stops tracking them (`git rm --cached`, staged, files stay on disk).

![The .gitignore from dotnet new gitignore, with a file git still tracks](images/gitignore.png)

## Clean bin and obj

The `bin` and `obj` folders of every project of the workspace, with their size and when they were last built, the biggest first. Tick the ones to delete, all of them, or the ones **Not built for a month**. Only folders next to a project file are listed, never a link, and never one with files git tracks. They are deleted for good after a confirmation, and the next build makes them again; a folder in use by a running app is reported.

![The bin and obj folders of the workspace, with their size](images/clean-output.png)
