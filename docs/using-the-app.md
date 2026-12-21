# Using the app

[← DevToolsHub](../README.md)

![Paste anything: an EF Core log opens the SQL formatter](images/paste-anything.png)

- **Paste anything** (**Ctrl+Shift+V**, anywhere in the app): copy a JWT, JSON, an EF Core log, SQL, a connection string, a cron expression, a GUID, a timestamp, PEM, Base64, XML, a .NET stack trace or a `web.config` transform, and the tool for it opens with it pasted in. The other tools that fit are offered under the title. A copied file path opens the file.
- **Drop a file anywhere** on the window to open it in the tool for it: `appsettings*.json` (an environment file brings its base along), `web.config` and its transforms, `.dll`/`.exe`, certificates, `.http`, `.sql`, `.csproj` and other XML, any text file. Drop **two files** to compare them.
- **Home** (click the logo): every tool by group, with the shortcuts below. The app opens on it the first time.
- **Try an example** (above most small tools) fills the tool with a made-up sample, so you can see what it does before you paste your own.
- **Workspace**: the folder that holds your repositories, picked once in the side bar. EF Core migrations, User secrets, NuGet packages, .NET SDKs, `.http` files and the repository tools all use it; picking a folder in any of them changes it for all. File and folder pickers (Test coverage's solution, the API client's OpenAPI file and output folder, appsettings, `web.config`...) open in it.
- **Close a tool** with the **✕** next to its title, or **Ctrl+W**: it asks first if it has unsaved work, lets go of its memory, files and processes, and the home page shows. Opening it again starts it fresh.
- **Groups** in the side bar fold away with a click on their title.
- **Settings** (under the side bar) turns off the tools you don't use, one by one or a whole group: they leave the side bar, the home page, search, Recent and paste anything, and are never loaded. A tool turned off while open is closed and lets go of its memory.
- **Recent**: the last tools you used, as tiles under the search box.
- The window opens where you left it, with the same size.
- **Close** next to a folder (EF Core migrations, User secrets, NuGet packages, .NET SDKs, .http files) or **Close solution** (Test coverage) forgets it in that tool, so it isn't scanned again at the next start.
- **Memory**: the app keeps only a small amount of spare memory, and gives memory back to the system a few seconds after it goes to the background. **About** (under the side bar) shows the memory in use, frees it on demand and opens the logs folder.
- Messages show in a status line under the tool, never on top of its buttons. An error stays until you dismiss it, and **Messages** lists what the tools said since the app opened, to copy or clear.
- **Cancel** (or **Esc**) stops a scan of the workspace, or a search for package versions, that takes too long.
- **Drag the gap between two panes** to resize them; the sizes are remembered. Double-click the gap to go back to the original ones.
- JSON, SQL, XML, YAML and C# show in colours. **Ctrl+F** searches in the text, and **Ctrl+Tab** leaves the editor.
- **Ctrl+K** jumps to the search box; type part of a tool's name or a keyword (`jwt`, `data uri`, `random`) and press **Enter** to open the best match, the first under *Results* (a tool with that name comes before one that only mentions it).
- The **star** next to a tool puts it in *Favourites* at the top of the list.
- Each tool keeps what you typed while the app is open; switching tools loses nothing.
- **Theme**: follow the system, or force light or dark.
- The app checks GitHub for a new release at start-up and offers **Update and relaunch**.

![Settings: turning off the tools you don't use](images/settings.png)

A module that came from an app reads that app's settings the first time (and leaves its file alone), so the folders you had picked are still there.

## From the command line

`DevToolsHub --run <command>` hands a command to the running app and returns at once. It is meant for keyboard shortcuts set in your desktop's own settings, on systems where an app can't see keys pressed in other apps (Linux, macOS):

| Command | What it does |
|---|---|
| `appsettings.next` | appsettings ↔ flat keys, *Copy one by one*: copies the next key or value |
| `appsettings.back` | the same, one step back |

The commands answer only while the tool that offers them is on. On Windows the same keys work without any setup.

## Where things are kept

Settings live in one file: `%APPDATA%\DevToolsHub\settings.json` on Windows, `~/.config/DevToolsHub/settings.json` on Linux, `~/Library/Application Support/DevToolsHub/settings.json` on macOS. It never holds passwords or secret values. Test coverage keeps its history in `collector.sqlite`, and tools write their logs to `logs/hub-<date>.log` (kept 14 days), both in the local application data folder (`%LOCALAPPDATA%\DevToolsHub` or `~/.local/share/DevToolsHub`).
