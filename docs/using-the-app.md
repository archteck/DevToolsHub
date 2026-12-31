# Using the app

[← DevToolsHub](../README.md)

![Paste anything: an EF Core log opens the SQL formatter](images/paste-anything.png)

- **Paste anything** (**Ctrl+Shift+V**, anywhere in the app): copy a JWT, JSON, an EF Core log, SQL, a connection string, a cron expression, a GUID, a timestamp, PEM, Base64, XML, a .NET stack trace or a `web.config` transform, and the tool for it opens with it pasted in. The other tools that fit are offered under the title. A copied file path opens the file.
- **Drop a file anywhere** on the window to open it in the tool for it: `appsettings*.json` (an environment file brings its base along), `web.config` and its transforms, `.dll`/`.exe`, certificates, `.http`, `.sql`, `.csproj` and other XML, any text file. Drop **two files** to compare them, a **folder with logs** to read them as one, or a **published folder** to see its assemblies.
- **Home** (click the logo): your favourites, your recent tools and what the workspace needs: repositories with changes not committed or behind their remote, projects on a .NET out of support, and vulnerable packages. A click on a number opens the tool for it. It only reads what is on the disk: *Behind the remote* is as of the last fetch, and *Vulnerable packages* as of the last time you opened NuGet packages. **All tools**, at the bottom, says what each one does. The app opens on it the first time.
- **Solution** (in the side bar, under the workspace): one page with what the tools find in a solution. [More below](#one-solution).
- **Try an example** (above most small tools) fills the tool with a made-up sample, so you can see what it does before you paste your own.
- **Workspace**: the folder that holds your repositories, picked once in the side bar or with the folder button at the top of any tool that scans it (click it to type, paste or browse for another). EF Core migrations, User secrets, NuGet packages, .NET SDKs, `.http` files and the repository tools all use it; picking a folder in any of them changes it for all. A new folder closes the solution of the solution page; if it has only one, that one opens in its place. File and folder pickers (Test coverage's solution, the API client's OpenAPI file and output folder, appsettings, `web.config`...) open in it.
- **Close a tool** with the **✕** next to its title, or **Ctrl+W**: it asks first if it has unsaved work, lets go of its memory, files and processes, and the home page shows. Opening it again starts it fresh.
- **Groups** in the side bar fold away with a click on their title.
- **Ctrl+B**, or the button next to the logo, shrinks the side bar to its icons, and back. A narrow window does it by itself. **Ctrl+K** opens it for a search and closes it again.
- **Settings** (under the side bar) turns off the tools you don't use, one by one or a whole group: they leave the side bar, the home page, search, Recent and paste anything, and are never loaded. A tool turned off while open is closed and lets go of its memory.
- **Recent**: the last tools you used, as icons above the list, and on the home page.
- The app opens on the tool you were using when you closed it, with the window in the same place and size.
- **Close the folder**, in the folder button (EF Core migrations, User secrets, NuGet packages, .http files), **Close** (.NET SDKs) or **Close solution** (Test coverage) forgets it in that tool, so it isn't scanned again at the next start.
- **Memory**: the app keeps only a small amount of spare memory, and gives memory back to the system a few seconds after it goes to the background. **About** (under the side bar) shows the memory in use, frees it on demand and opens the logs folder.
- Messages show in a status line under the tool, never on top of its buttons. An error stays until you dismiss it, and **Messages** lists what the tools said since the app opened, to copy or clear.
- **Cancel** (or **Esc**) stops a scan of the workspace, or a search for package versions, that takes too long.
- **Drag the gap between two panes** to resize them; the sizes are remembered. Double-click the gap to go back to the original ones.
- **Drag the line between two column titles** of a table to make a column wider or narrower; the widths are remembered. Double-click the line to fit the column to its text, and right-click the titles to fit every column or go back to the original widths. When the table is wider than its pane it scrolls sideways, and the name of each row stays in view.
- A text cut with "..." shows whole when you **point at it**.
- **See what changes in a file**: the tools that edit project and settings files have a **Changes** view, with the lines before and after in the colours of the language and the changed words marked. Its button counts the lines added and removed, it opens by itself when a tool changes the file for you, and it stays there after you save.
- The **copy** button next to a value turns into a tick when the value is copied.
- JSON, SQL, XML, YAML, C#, `.http`, `.editorconfig` and `.gitignore` show in colours. **Ctrl+F** searches in the text, and **Ctrl+Tab** leaves the editor.
- **Ctrl+K** jumps to the search box; type part of a tool's name or a keyword (`jwt`, `data uri`, `random`) and press **Enter** to open the best match, the first under *Results* (a tool with that name comes before one that only mentions it).
- The **star** next to a tool's name puts it in *Favourites*, at the top of the side bar and on the home page.
- Each tool keeps what you typed while the app is open; switching tools loses nothing.
- **Theme**: the button under the side bar follows the system, or forces light or dark; **Settings** has it too.
- The app checks GitHub for a new release at start-up and offers **Update and relaunch**.

![Settings: turning off the tools you don't use](images/settings.png)

A module that came from an app reads that app's settings the first time (and leaves its file alone), so the folders you had picked are still there.

## One solution

![A solution, with what the tools find in it](images/solution.png)

Open a `.slnx`, `.sln` or `.slnf` from the side bar (**Change...** picks another one), and one page shows what eight of the tools find in its projects, worst first. The tools stay where they are, and work as before: the page only puts them together.

| Check | What it shows |
|---|---|
| EF Core migrations | What the migrations new since the main branch, or not committed, delete, change or block. Without git, the newest of each `DbContext` |
| Forgotten secrets | Passwords and keys in the files of its projects |
| NuGet packages | The vulnerable packages of the last check of that tool, without the ones you updated since |
| Dependency injection | Services nobody registered, and scoped ones that singletons keep |
| Endpoint map | Endpoints with no authorization defined, or where the code doesn't settle it |
| Settings matrix | Settings the code reads, or other environments set, and a file lacks, and the ones only your user secrets have |
| Test coverage | The tests that failed in its last run |
| Project inventory | Projects on a .NET out of support, or about to be |

- **Fix first** has what fails, loses data or lets someone in; **Worth a look** has what may be right, and only you can tell. Pick a check or a project on the left to see only its own.
- Click a line to see why, then **Open in** its tool, which opens at that very problem; **Back to** the solution, or **Alt+Left**, returns. **Open code** goes to the line in your editor.
- **Fine as it is** leaves a secret, a service or an endpoint out until it changes, here and in its tool.
- The page only reads files and git: it doesn't build, run or change anything, and connects to nothing. That is why packages and tests show what their tools found last, with a button to go there.
- It reads again by itself when a file changed since, each time you come back to it, or with **F5**. Tools you turned off aren't checked. A solution of 80 projects and 1.2 million lines took about ten seconds on a small machine; the quick checks show first.

## From the command line

`DevToolsHub --run <command>` hands a command to the running app and returns at once. It is meant for keyboard shortcuts set in your desktop's own settings, on systems where an app can't see keys pressed in other apps (Linux, macOS):

| Command | What it does |
|---|---|
| `appsettings.next` | appsettings ↔ flat keys, *Copy one by one*: copies the next key or value |
| `appsettings.back` | the same, one step back |

The commands answer only while the tool that offers them is on. On Windows the same keys work without any setup.

## Where things are kept

Settings live in one file: `%APPDATA%\DevToolsHub\settings.json` on Windows, `~/.config/DevToolsHub/settings.json` on Linux, `~/Library/Application Support/DevToolsHub/settings.json` on macOS. It never holds passwords or secret values. Test coverage keeps its history in `collector.sqlite`, and tools write their logs to `logs/hub-<date>.log` (kept 14 days), both in the local application data folder (`%LOCALAPPDATA%\DevToolsHub` or `~/.local/share/DevToolsHub`).
