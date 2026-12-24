# Repositories

[← DevToolsHub](../README.md) · [Using the app](using-the-app.md)

Tools that look at every git repository under the workspace folder at once.

- [Git repositories](#git-repositories)
- [Ready for a PR](#ready-for-a-pr)
- [Forgotten secrets](#forgotten-secrets)
- [Project inventory](#project-inventory)
- [.gitignore](#gitignore)
- [Dependabot](#dependabot)

## Git repositories

Every git repository under the workspace folder in one list: branch and upstream, how many branches it has, staged, changed and new files, how far it is ahead or behind, and its last commit. Filter to the ones with changes, behind, ahead or not on `main`, or type a branch name to find the repositories that have it. **Fetch all** runs `git fetch --all --prune` everywhere; **Pull all** runs `git pull --ff-only` only in the repositories that are behind with no uncommitted changes and no local commits, and says on each row why the others were left alone. Uses the `git` on your PATH and never asks for a password.

Select a repository to see its branches below: the local ones and the ones without a local branch yet, each with its upstream, commits to pull and push, and last commit. *merged* means everything in the branch is already in the default branch, and *gone* that its remote branch was deleted.

- **Switch** changes to a branch, and **Check out** makes a local branch from a remote one. Both only run with no uncommitted changes.
- **Delete** shows on merged local branches only and runs `git branch -d`, after asking. Branches on the remote are never touched: the tool has no command that pushes.

**Fetch all** also forgets the remote branches that no longer exist, and only those: your local tags and branches stay, even when the git configuration says to prune tags. A repository whose remote is set up to write over the local branches (a mirror) is left alone.

![The repositories of the workspace, and the branches of the selected one](images/git-repos.png)

**History** shows the commits of a branch, or of all of them, newest first. Select a commit to see its whole message, the files it added, changed, renamed or deleted, and the lines that changed in each one. A merge shows what it brought into the branch.

- Search every commit by message, hash, author or file. For a file, part of its path is enough.
- **Ignore spaces** leaves out the lines where only the indentation or other spaces changed.
- The history only reads. Diff programs set up in your git configuration aren't run, and a very long diff is cut after its first 5,000 lines.

![The commits of a branch, and what one of them changed](images/git-history.png)

## Ready for a PR

Finds here what the pull request build would find later. Pick a repository and its solution, press **Check** (F5), and it runs one after the other:

- **Build**: `dotnet build` of everything, in Debug or Release. Warnings show but don't count as something to fix.
- **Tests**: `dotnet test`, on VSTest or Microsoft.Testing.Platform, whichever `global.json` says. Each failed test shows its message and the line where it failed.
- **Formatting**: `dotnet format --verify-no-changes`. It lists the files that don't follow the `.editorconfig`, and **Fix formatting** formats them.
- **Vulnerable packages**: `dotnet list package --vulnerable`, with the packages that come with others and a link to each advisory.
- **Forgotten secrets**: the search below, only in the files that go in the pull request. The ones git ignores don't count, and neither do the ones you marked as fine there.
- **Settings left in user secrets**: settings the code reads that your user secrets have and no `appsettings` file does. It works on your computer and fails everywhere else. In the file with an empty value is enough. One with a default in the code only warns, and so do all of them when the app also gets settings from a key vault or another source this app can't read. Names only: the values never show here.

Untick what you don't want; it stays unticked. The end says what is left to fix, and **Open** goes to the line in your editor (the one picked in Stack trace). A vulnerable package opens in **NuGet packages**, ready to update, and a secret in an `appsettings` file opens **User secrets** at its project. **Add...** opens a setting left in the user secrets in **Settings matrix**, which adds it to `appsettings.json`. What couldn't be checked shows as *Not checked* and never as ready: no test project, a broken build, an old-style .NET Framework project that `dotnet` can't build.

**Fix formatting** is the only thing here that changes your code, and only when you press it. It says how many files it is about and whether any has changes you haven't committed, then runs `dotnet format` on the solution that was checked. Only the formatting is checked again, so the build and the tests show that they ran before the fix. What has no automatic fix stays in the list, **Undo** puts the files back while the tool is open, and **Copy command** is there if you prefer your terminal.

The check looks at the code as it is on disk, with what you haven't committed yet, and doesn't fix, commit or push anything. Only `bin` and `obj` change, as in any build; a package lock file that is out of date is an error instead of being rewritten, and if your tests write to files of the repository, it lists them. A build runs what the projects say: only check repositories you trust.

![What is left to fix in a repository before its pull request](images/pr-check.png)

## Forgotten secrets

Reads the configuration files of the workspace's repositories (`appsettings*.json`, `web.config` and other `.config` files, `launchSettings.json`, `.env` files, publish profiles) for passwords in connection strings, settings named like `Password`, `ApiKey`, `ClientSecret` or `Token`, and known key shapes (Azure storage keys, private keys, GitHub, AWS, Google, Slack and SendGrid tokens). Placeholders such as `__Token__`, `#{Var}#`, `$(Var)` or `${VAR}` are left alone. Values are shown masked, and each finding says whether git keeps the file (then the value is in the history: change it). For an `appsettings` file, **User secrets** opens that tool at the project; the value isn't passed along and the file stays as it is. Nothing leaves your computer.

**Fine as it is** takes a finding you looked at (a password of a local database, say) out of the list and the counts, and out of [Ready for a PR](#ready-for-a-pr). Ctrl or Shift and a click pick several. It comes back when its value changes, or when the file moves. **Marked as fine** shows them, to look at one again. The value isn't kept: only the file, the name of the setting and a number from 0 to 255 made from the value, which notices nearly every change (it misses one in 256).

![Passwords and keys found in the appsettings and web.config files of the workspace](images/secret-scan.png)

## Project inventory

Every `.csproj`, `.fsproj` and `.vbproj` under the workspace: target frameworks (from the project or its `Directory.Build.props`) and how long Microsoft supports them, SDK or old-style project, the SDK of the nearest `global.json`, project references and packages (with versions from `Directory.Packages.props`). Click a framework to see its projects, tick **Needs upgrade** for the ones out of support or ending within six months, and export the list as CSV for Excel.

![The target frameworks, SDK and packages of every project](images/project-inventory.png)

## .gitignore

The `.gitignore` of every repository of the workspace, in an editor. **dotnet new gitignore** (when a .NET SDK is installed) brings the SDK's full Visual Studio / .NET file, made with `--force`, and keeps at the end the lines your old file had and the template hasn't; blocks for publish output and IIS, secrets and local settings, Rider, VS Code, Node and each OS add only the lines missing. After saving, it lists the files git still tracks although they are now ignored, and stops tracking them (`git rm --cached`, staged, files stay on disk).

![What dotnet new gitignore changes in the file before it is saved, and a file git still tracks](images/gitignore.png)

## Dependabot

Dependabot is the part of GitHub that looks for new versions of what a repository uses and opens pull requests with them. This tool creates and edits its file, `.github/dependabot.yml`, in every repository of the workspace, without knowing its syntax.

It finds what each repository has (NuGet, the SDK of `global.json`, GitHub Actions, npm, Docker, submodules, dev containers) and the folders to start from. **Create it for me** writes a file for all of it, or tick only what you want. For each one: how often, the day, time and time zone, one pull request with everything or one for each package, how many can be open, how many days a new version waits before it is offered, whether major versions are skipped, and packages never to update; labels, assignees, target branch and commit prefix are under **More options**.

**When it runs** has a calendar with the days it runs, the next runs with what each one checks, in your time zone, and a button to the page on GitHub with the last runs. When the file has no time, GitHub picks one, and it shows as *any time*.

The **File** tab has the text of `dependabot.yml`, to read or edit: the options follow it. An option changes only its own lines, so comments, private registries and groups written by hand stay. It warns about what would stop the file from working: a folder with no solution or project in it, a time without quotes, the same folder twice, a repository that isn't on GitHub. Nothing is sent anywhere: commit and push the file for GitHub to use it.

![The options of dependabot.yml and a calendar of when it runs](images/dependabot.png)
