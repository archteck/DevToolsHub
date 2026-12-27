# Safety and privacy

[← DevToolsHub](../README.md)

## What goes on the network

The app has no telemetry, no account and no server of its own. These are all the connections it makes:

| When | Where | What is sent |
|---|---|---|
| The app starts, or you check for updates | `api.github.com`; the download comes from `github.com` | The app's name and version, as in any GitHub request |
| NuGet packages, .NET upgrade, .NET tools and templates | The feeds of your `NuGet.Config` | Package names, a request for the list of known vulnerable packages, and your login for that feed over HTTPS |
| `.http` files: Send, or an OpenAPI address | The address in your request | Your request |
| Compare APIs, when you give an address instead of a file | That address | A request for the description, without any login |
| SQL connection strings: Test | Your SQL Server | Your login |
| Git repositories: Fetch or Pull | The remotes of the repository | What `git` sends |
| Pull requests | GitHub, through its own program, `gh` | Your GitHub login, which `gh` keeps and the app never sees; what you search for; and the approvals, merges and branches to delete that you confirmed |
| Upgrade all repositories | GitHub, through `gh` and `git`; your NuGet feeds | Your GitHub login, which `gh` keeps and lends to `git`; the names of your repositories; the new branches and their pull requests, once you started; and the names of the packages |
| Repository check-up | GitHub, through `gh` | Your GitHub login, which `gh` keeps and the app never sees; the names of your repositories; and the branches to delete that you confirmed |
| Who uses a package | GitHub, through `gh`; if you tick the estimate, the feeds of your `NuGet.Config` and of the ones in the repositories | Your GitHub login, which `gh` keeps and the app never sees; and the names of your repositories. With the estimate, the names and versions of the packages in your repositories, and your login for a feed over HTTPS, never to a server that only a repository names |

The home page and the solution page connect to nothing: they read the disk, and what the last fetch, the last package check and the last test run found.

A test fails when any other part of the app gains the means to open a connection.

Some tools start other programs: `dotnet`, `dotnet ef`, your test projects, Kiota, ReportGenerator, the Azure Artifacts credential provider, `git` and `gh`. They get the variables that turn their telemetry off (`DOTNET_CLI_TELEMETRY_OPTOUT`, `TESTINGPLATFORM_TELEMETRY_OPTOUT`, `KIOTA_CLI_TELEMETRY_OPTOUT`, `AVALONIA_TELEMETRY_OPTOUT`, `GH_TELEMETRY`), and so does an editor opened from the app. What they do beyond that is theirs: `dotnet` restores packages and, in Ready for a PR, asks your NuGet feeds for known vulnerabilities; **Restore** and **Add the package** ask them for packages; and Kiota looks for its own updates on GitHub. Test coverage and the API client generator install ReportGenerator and Kiota as global .NET tools when they are missing.

## What is kept

- The settings hold folders and choices, never passwords, tokens or connection strings. For the home page and the solution page they also keep how many packages the last check found, the names, versions and projects of the vulnerable ones, and the names and places of the tests that failed in the last run of each solution, never what they said. Feed logins and connection strings stay in memory.
- Pull requests keeps which list you had open, how you like to merge, the commits whose files you read (their hashes) and the repositories and branches of the last merge, to show their builds. The code of the pull requests stays in memory.
- Repository check-up keeps which list and which owner you had open. What it read stays in memory.
- Who uses a package keeps the owner and the order you chose. The packages of your repositories, and the one you look for, stay in memory.
- Upgrade all repositories keeps your choices (owner, version, prefix, branches and work folder) in the settings, and in the work folder the clones and a file with the state of each branch, to go on later. What the builds and tests wrote stays in memory.
- What you marked as fine is kept in the settings by its file or project and its name. For a secret, never the value: a number from 0 to 255 made from it says whether it changed.
- **Since main** in Endpoint map copies the old code of the repositories with changes to a temporary folder of your user, and deletes it when it ends.
- Settings matrix reads the values of your user secrets, hides them until you ask, and keeps them only in memory. Ready for a PR and the solution page only say the names of the settings.
- The log viewer keeps your saved filters and the words you typed to replace in what you copy. The made-up names, and what they stand for, stay in memory until you open another log, or for as long as you have marked events. The marked events and your notes are only in memory, until you close the tool, unless you save them.
- JWT keeps tokens, secrets and keys only in memory, until you close the tool.
- The responses of `.http` files, in the history too, are only in memory until the app closes.
- The logs stay on your machine for 14 days. What your tests print isn't logged, and what looks like a password or token is hidden.

## What can be deleted or changed

| Tool | What | Before it does |
|---|---|---|
| Git repositories | Local branches already merged, with `git branch -d`; never a remote one | Asks |
| Pull requests | On GitHub: approves, merges and, if you ticked it, deletes the merged branch; never a branch that stays, such as `develop` or `release/2.0`, a protected one, one that pull requests went into or one merged before | Asks, with the list of all of them |
| Upgrade all repositories | On GitHub: adds branches with your prefix and opens pull requests; never changes, forces or deletes a branch that is there. On the disk: deletes only the folders it made in the work folder | Asks before it starts, and before it deletes a folder with something that isn't in a pull request |
| Repository check-up | On GitHub: deletes branches whose pull request was merged; never the main one, a protected one, one that stays, one that pull requests went into, one merged more than once, one that an open pull request uses or one with newer commits | Asks, with the list of all of them |
| Clean bin and obj | `bin` and `obj` next to a project, for good; never one with files git keeps or a repository inside | Asks |
| .NET SDKs | A version's folder in your own user folder; the rest goes through the system's uninstaller | Asks |
| User secrets | A store no scanned project uses | Asks |
| .sln to .slnx | The old `.sln`, once the `.slnx` exists | Asks |
| API client generator: Refresh | Everything in the output folder | Asks, and lists files Kiota didn't write |
| EF Core migrations | Migration files, or the database schema on update and revert | Asks |
| .NET tools and templates | The version of the global tools and `dotnet new` templates you update; nothing is uninstalled for good | Waits for you to press Update |
| Ready for a PR: Fix formatting | The code files `dotnet format` changes; the check itself changes nothing | Asks, and Undo puts them back |
| EF Core migrations and Test coverage: Add the package | The project file, or `Directory.Packages.props` too, with `dotnet add package` | Asks, with the project and the package |
| `.http` files: Trust the certificate | The certificates your user trusts, browsers included: adds the ASP.NET Core development one, with `dotnet dev-certs https --trust` | Asks |
| Tools that edit files | The file or files on screen | Waits for you to press Save, Write or Update |

A program or script is never opened from the app, because opening it would run it.

## What it can't promise

- **Building runs code.** EF Core migrations, Test coverage and Ready for a PR build your projects, and a build runs whatever the project says. Don't use them on a repository you don't trust.
- **Copied repositories.** A folder with a `.git` that came in a zip from someone else can name programs in its git config. The app turns off the one that plain status checks would run, but a fetch, pull or switch may run others. A repository you cloned yourself doesn't have this problem.
- **Updates are as safe as the GitHub account.** The updater only takes files of this repository's releases and checks their SHA-256, which GitHub publishes next to them. The files aren't signed, so someone who took over the account could publish a bad one.
- **Hiding secrets in the logs is a guess** by name and shape, not a guarantee. So is **Replace private data** in the log viewer: read what you copied before you share it.
