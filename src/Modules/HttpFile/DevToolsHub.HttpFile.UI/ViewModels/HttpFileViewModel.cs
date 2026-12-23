using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.HttpFile.Core.Models;
using DevToolsHub.HttpFile.Core.Services;
using DevToolsHub.HttpFile.Core.Services.OpenApi;
using DevToolsHub.Controls.Syntax;
using DevToolsHub.HttpFile.UI.Services;
using DotnetCli = DevToolsHub.DotnetEnv.Core.Services.DotnetCli;
using IDotnetCli = DevToolsHub.DotnetEnv.Core.Services.IDotnetCli;

namespace DevToolsHub.HttpFile.UI.ViewModels;

public sealed partial class HttpFileViewModel : ViewModelBase, IDisposable, IClosingGuard, IAcceptsFiles
{
    public const string NoEnvironment = "(no environment)";

    private readonly IToolHost _host;
    private readonly SettingsStore _settingsStore;
    private readonly IHttpSender _sender;
    private readonly SecretResolver _secrets;
    private readonly IDotnetCli _dotnet;
    private readonly ExchangeStore _exchanges = new();
    private AppSettings _settings = new();
    private LoadedHttpFile? _file;
    private HttpFileDocument _document = new();
    private EnvironmentSet _environments = EnvironmentSet.Empty;
    private CancellationTokenSource? _sendCts;
    private bool _restoring;
    private bool _switchingFile;
    private int _caretLine;

    private bool _initialized;

    public HttpFileViewModel(IToolHost host, IHttpSender sender, SecretResolver? secrets = null, string? legacySettingsPath = null,
        IDotnetCli? dotnet = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
        _settingsStore = new SettingsStore(host.Settings, legacySettingsPath);
        Ask = (title, message, buttons) => host.Dialogs.ChooseAsync(title, message, buttons);
        _sender = sender;
        _dotnet = dotnet ?? new DotnetCli();
        _secrets = secrets ?? new SecretResolver();
    }

    public ObservableCollection<FileItemViewModel> Files { get; } = [];

    public ObservableCollection<RequestItemViewModel> Requests { get; } = [];

    public ObservableCollection<string> EnvironmentNames { get; } = [NoEnvironment];

    public ObservableCollection<NameValueRow> ResponseHeaders { get; } = [];

    public ObservableCollection<NameValueRow> UsedVariables { get; } = [];

    /// <summary>Set by the view: asks a question with buttons and returns the index pressed (-1 = closed).</summary>
    public Func<string, string, IReadOnlyList<string>, Task<int>>? Ask { get; set; }

    /// <summary>Set by the view: asks where to save a new file (given a suggested name) and returns the path (null = cancelled).</summary>
    public Func<string, Task<string?>>? PickNewFilePath { get; set; }

    /// <summary>Set by the view: asks for the path or URL of an OpenAPI description (null = cancelled).</summary>
    public Func<Task<OpenApiChoice?>>? AskOpenApiSource { get; set; }

    [ObservableProperty] private string _statusMessage = "Ready.";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _rootFolder;
    [ObservableProperty] private FileItemViewModel? _selectedFile;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasFile))] [NotifyPropertyChangedFor(nameof(FileTitle))]
    private string? _filePath;
    [ObservableProperty] private string _editorText = string.Empty;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(FileTitle))]
    private bool _isDirty;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    private RequestItemViewModel? _selectedRequest;
    [ObservableProperty] private int _environmentIndex;
    [ObservableProperty] private string _environmentInfo = "No http-client.env.json found.";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(SendCommand))] [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool _isSending;
    [ObservableProperty] private bool _followRedirects = true;
    [ObservableProperty] private bool _trustLocalhostCertificates;
    [ObservableProperty] private int _timeoutSeconds = 100;
    [ObservableProperty] private bool _wrapResponse;

    // Response
    [ObservableProperty] private bool _hasResponse;
    [ObservableProperty] private string _responseStatus = string.Empty;
    [ObservableProperty] private bool _responseIsGood;
    [ObservableProperty] private bool _responseIsBad;
    [ObservableProperty] private string _responseMeta = string.Empty;
    [ObservableProperty] private string _responseBody = string.Empty;
    [ObservableProperty] private SyntaxLanguage _responseLanguage;
    [ObservableProperty] private string _requestText = string.Empty;
    [ObservableProperty] private string? _problemText;
    [ObservableProperty] private string? _warningText;

    /// <summary>The request failed because localhost's certificate isn't trusted.</summary>
    [ObservableProperty] private bool _canTrustCertificate;
    [ObservableProperty] private string _responseTitle = string.Empty;

    public bool HasFile => FilePath is not null;

    public string FileTitle => FilePath is null ? "No file open" : Path.GetFileName(FilePath) + (IsDirty ? " •" : string.Empty);

    public string? SelectedEnvironment => EnvironmentIndex > 0 && EnvironmentIndex < EnvironmentNames.Count
        ? EnvironmentNames[EnvironmentIndex]
        : null;

    /// <summary>The last response body (for "Save body").</summary>
    public byte[]? LastResponseBody { get; private set; }

    /// <summary>The last request as sent, with its secrets (for "Copy as curl").</summary>
    public PreparedRequest? LastRequest { get; private set; }

    internal HttpFileDocument Document => _document;

    /// <summary>Restores the last folder and file. Runs once, the first time the tool is shown.</summary>
    public Task InitializeAsync()
    {
        if (_initialized)
        {
            return Task.CompletedTask;
        }

        _initialized = true;
        _restoring = true;
        _settings = _settingsStore.Load();
        RootFolder = _host.Workspace.Adopt(_settings.RootFolder);
        _host.Workspace.FolderChanged += OnWorkspaceFolderChanged;
        FollowRedirects = _settings.FollowRedirects;
        TrustLocalhostCertificates = _settings.TrustLocalhostCertificates;
        TimeoutSeconds = Math.Clamp(_settings.TimeoutSeconds, 1, 3600);
        WrapResponse = _settings.WrapResponse;
        _restoring = false;

        if (!string.IsNullOrWhiteSpace(RootFolder) && Directory.Exists(RootFolder))
        {
            ScanFiles();
        }

        if (_settings.LastFile is { } last && File.Exists(last))
        {
            OpenFile(last);
        }

        return Task.CompletedTask;
    }

    /// <summary>The hub is closing: offer to save the open file.</summary>
    public Task<bool> CanCloseAsync() => ConfirmLeaveAsync();

    /// <summary>Messages also show in the hub's status toast.</summary>
    partial void OnStatusMessageChanged(string value)
    {
        if (value.Length > 0 && value != "Ready.")
        {
            _host.Notifier.ShowInfo(value);
        }
    }

    // ------------------------------------------------------------------ files

    [RelayCommand]
    private void Scan()
    {
        if (string.IsNullOrWhiteSpace(RootFolder))
        {
            StatusMessage = "Pick a folder to search for .http files.";
            return;
        }

        var root = RootFolder.Trim();
        if (!Directory.Exists(root))
        {
            StatusMessage = $"Folder not found: {root}";
            return;
        }

        RootFolder = root;
        _settings.RootFolder = root;
        SaveSettings();
        ScanFiles();
        _host.Workspace.SetFolder(root);
    }

    // ---------------------------------------------------------------- workspace

    /// <summary>The workspace changed (in the side bar or another tool): scan the new folder.</summary>
    private void OnWorkspaceFolderChanged(object? sender, EventArgs e)
    {
        var folder = _host.Workspace.Folder;
        if (folder is null || Workspace.SamePath(folder, RootFolder) || IsBusy)
        {
            return;
        }

        RootFolder = folder;
        Scan();
    }


    private void ScanFiles()
    {
        var root = RootFolder!;
        var files = HttpFileScanner.Scan(root);
        _switchingFile = true;
        Files.Clear();
        foreach (var file in files)
        {
            Files.Add(new FileItemViewModel(file, root));
        }

        SelectedFile = Files.FirstOrDefault(f => SamePath(f.Path, FilePath));
        _switchingFile = false;
        StatusMessage = files.Count == 0
            ? $"No .http or .rest files under {root}."
            : $"{files.Count} .http file(s) under {root}.";
    }

    partial void OnSelectedFileChanged(FileItemViewModel? oldValue, FileItemViewModel? newValue)
    {
        if (_switchingFile || newValue is null || SamePath(newValue.Path, FilePath))
        {
            return;
        }

        _ = SwitchToAsync(newValue.Path, oldValue);
    }

    private async Task SwitchToAsync(string path, FileItemViewModel? previous)
    {
        if (!await ConfirmLeaveAsync())
        {
            _switchingFile = true;
            SelectedFile = previous;
            _switchingFile = false;
            return;
        }

        OpenFile(path);
    }

    public Task OpenFilesAsync(IReadOnlyList<string> paths) => paths.Count > 0 ? OpenPathAsync(paths[0]) : Task.CompletedTask;

    /// <summary>Opens a file picked outside the list (File > Open).</summary>
    public async Task OpenPathAsync(string path)
    {
        if (await ConfirmLeaveAsync())
        {
            OpenFile(path);
        }
    }

    internal void OpenFile(string path)
    {
        try
        {
            _file = HttpFileStore.Load(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = $"Couldn't open {path}: {ex.Message}";
            return;
        }

        FilePath = path;
        _restoring = true;
        EditorText = _file.Text;
        _restoring = false;
        IsDirty = false;
        Reparse();
        LoadEnvironments();
        ClearResponse();

        _switchingFile = true;
        SelectedFile = Files.FirstOrDefault(f => SamePath(f.Path, path));
        _switchingFile = false;
        _settings.LastFile = path;
        SaveSettings();
        StatusMessage = $"{Path.GetFileName(path)}: {Requests.Count} request(s).";
    }

    /// <summary>Closes the open file (asking to save it first): the editor and the response are emptied.</summary>
    [RelayCommand]
    private async Task CloseFileAsync()
    {
        if (_file is null && FilePath is null)
        {
            return;
        }

        if (!await ConfirmLeaveAsync())
        {
            return;
        }

        CloseFileNow();
        StatusMessage = "File closed.";
    }

    [RelayCommand]
    private async Task BrowseAsync()
    {
        if (await _host.Dialogs.PickFolderAsync("Pick the folder with your .http files", RootFolder) is { } path)
        {
            RootFolder = path;
            Scan();
        }
    }

    /// <summary>Forgets the folder and its file list, and closes the open file.</summary>
    [RelayCommand]
    private async Task CloseFolderAsync()
    {
        if (!await ConfirmLeaveAsync())
        {
            return;
        }

        CloseFileNow();
        _switchingFile = true;
        Files.Clear();
        SelectedFile = null;
        _switchingFile = false;
        RootFolder = null;
        _settings.RootFolder = null;
        SaveSettings();
        StatusMessage = "Folder closed.";
    }

    private void CloseFileNow()
    {
        _file = null;
        FilePath = null;
        _restoring = true;
        EditorText = string.Empty;
        _restoring = false;
        IsDirty = false;
        Reparse();
        LoadEnvironments();
        ClearResponse();
        _switchingFile = true;
        SelectedFile = null;
        _switchingFile = false;
        _settings.LastFile = null;
        SaveSettings();
    }

    /// <summary>True when it's fine to leave the current file (saved, discarded, or nothing to save).</summary>
    public async Task<bool> ConfirmLeaveAsync()
    {
        if (!IsDirty || _file is null)
        {
            return true;
        }

        var choice = Ask is null
            ? 1
            : await Ask("Unsaved changes", $"Save the changes to {Path.GetFileName(_file.Path)}?", ["Save", "Don't save", "Cancel"]);
        return choice switch
        {
            0 => await SaveAsync(),
            1 => true,
            _ => false,
        };
    }

    [RelayCommand]
    private async Task<bool> SaveAsync()
    {
        if (_file is null)
        {
            return false;
        }

        if (HttpFileStore.ChangedOnDisk(_file) && !string.IsNullOrEmpty(_file.Hash))
        {
            var choice = Ask is null
                ? 1
                : await Ask("File changed on disk", $"{Path.GetFileName(_file.Path)} was changed by another program since it was opened. Overwrite it?",
                    ["Overwrite", "Cancel"]);
            if (choice != 0)
            {
                StatusMessage = "Not saved. Use File > Reload to see the other changes.";
                return false;
            }
        }

        try
        {
            _file = HttpFileStore.Save(_file, EditorText);
            IsDirty = false;
            StatusMessage = $"Saved {_file.Path}.";
            if (RootFolder is not null && Files.All(f => !SamePath(f.Path, _file.Path)) && IsUnder(_file.Path, RootFolder))
            {
                ScanFiles();
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = $"Couldn't save: {ex.Message}";
            return false;
        }
    }

    [RelayCommand]
    private async Task ReloadAsync()
    {
        if (_file is null)
        {
            return;
        }

        if (IsDirty && Ask is not null
                    && await Ask("Reload", $"Throw away the changes to {Path.GetFileName(_file.Path)} and read it again?", ["Reload", "Cancel"]) != 0)
        {
            return;
        }

        OpenFile(_file.Path);
    }

    [RelayCommand]
    private async Task NewFileAsync()
    {
        if (PickNewFilePath is null || !await ConfirmLeaveAsync() || await PickNewFilePath("requests.http") is not { } path)
        {
            return;
        }

        CreateFile(path, NewFileTemplate);
    }

    /// <summary>
    /// Writes .http files from an OpenAPI description: one file, or one per tag or per operation in a
    /// folder you pick (which becomes the folder of the list). Then opens the (first) file.
    /// </summary>
    [RelayCommand]
    private async Task NewFromOpenApiAsync()
    {
        if (AskOpenApiSource is null || PickNewFilePath is null || !await ConfirmLeaveAsync()
            || await AskOpenApiSource() is not { Source.Length: > 0 } choice)
        {
            return;
        }

        var source = choice.Source;
        OpenApiHttpResult result;
        IsBusy = true;
        StatusMessage = $"Reading {source}...";
        try
        {
            using var http = HttpSender.CreateClient(CurrentSendOptions());
            result = await OpenApiHttpGenerator.GenerateAsync(source, http, choice.Split);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or InvalidDataException
                                       or TaskCanceledException or ArgumentException or NotSupportedException or System.Text.Json.JsonException)
        {
            StatusMessage = $"Couldn't read the OpenAPI description: {ex.Message}";
            return;
        }
        finally
        {
            IsBusy = false;
        }

        var warnings = result.Warnings.Count > 0 ? " " + string.Join(" ", result.Warnings) : string.Empty;
        if (choice.Split == OpenApiSplit.OneFile || result.Files.Count == 0)
        {
            StatusMessage = $"Found {result.RequestCount} operation(s) in {result.Title}. Pick where to save the .http file.";
            if (await PickNewFilePath(SuggestFileName(result.Title)) is not { } path)
            {
                StatusMessage = "Not created.";
                return;
            }

            if (CreateFile(path, result.Text))
            {
                StatusMessage = $"Wrote {result.RequestCount} request(s) from {result.Title}." + warnings;
            }

            return;
        }

        StatusMessage = $"Found {result.RequestCount} operation(s) in {result.Title}: {result.Files.Count} files. Pick the folder for them.";
        var start = RootFolder is { } root && Directory.Exists(root) ? root : null;
        if (await _host.Dialogs.PickFolderAsync($"Folder for the {result.Files.Count} .http files of {result.Title}", start) is not { } folder)
        {
            StatusMessage = "Not created.";
            return;
        }

        var existing = result.Files.Count(f => File.Exists(Path.Combine(folder, f.FileName)));
        if (existing > 0 && Ask is not null
            && await Ask("Files already there", $"{existing} of the {result.Files.Count} files already exist in {folder}. Replace them?", ["Replace", "Cancel"]) != 0)
        {
            StatusMessage = "Not created.";
            return;
        }

        var written = new List<string>();
        try
        {
            foreach (var file in result.Files)
            {
                var path = Path.Combine(folder, file.FileName);
                HttpFileStore.Save(HttpFileStore.New(path), file.Text);
                written.Add(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = $"Wrote {written.Count} of {result.Files.Count} files, then: {ex.Message}";
        }

        if (written.Count == 0)
        {
            return;
        }

        // The new files go in the list: the folder becomes the list's folder unless it is already inside it.
        if (RootFolder is null || !IsUnder(folder, RootFolder))
        {
            RootFolder = folder;
            _settings.RootFolder = folder;
            SaveSettings();
        }

        ScanFiles();
        OpenFile(written[0]);
        if (written.Count == result.Files.Count)
        {
            StatusMessage = $"Wrote {result.RequestCount} request(s) from {result.Title} into {written.Count} files in {folder}." + warnings;
        }
    }

    internal static string SuggestFileName(string title)
    {
        var name = new string(title.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        while (name.Contains("--", StringComparison.Ordinal))
        {
            name = name.Replace("--", "-", StringComparison.Ordinal);
        }

        return (name.Length == 0 ? "requests" : name) + ".http";
    }

    private bool CreateFile(string path, string text)
    {
        if (!HttpFileScanner.IsHttpFile(path))
        {
            path += ".http";
        }

        try
        {
            _file = HttpFileStore.Save(HttpFileStore.New(path), text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = $"Couldn't create {path}: {ex.Message}";
            return false;
        }

        if (RootFolder is not null && IsUnder(path, RootFolder))
        {
            ScanFiles();
        }

        OpenFile(path);
        return true;
    }

    internal const string NewFileTemplate =
        "@HostAddress = https://localhost:5001\n\n### List the books\nGET {{HostAddress}}/books\nAccept: application/json\n\n###\n";

    partial void OnEditorTextChanged(string value)
    {
        if (_restoring)
        {
            return;
        }

        IsDirty = _file is not null && HttpFileStore.Normalize(value) != _file.Text;
        Reparse();
    }

    private void Reparse()
    {
        _document = HttpFileParser.Parse(EditorText);
        var selectedLine = SelectedRequest?.Block.RequestLine;
        Requests.Clear();
        foreach (var block in _document.Requests)
        {
            Requests.Add(new RequestItemViewModel(block));
        }

        SelectedRequest = Requests.FirstOrDefault(r => r.Block.StartLine <= _caretLine && _caretLine <= r.Block.EndLine)
                          ?? Requests.FirstOrDefault(r => r.Block.RequestLine == selectedLine)
                          ?? Requests.FirstOrDefault();
    }

    /// <summary>The view tells where the caret is (0-based line), so Send picks the request under it.</summary>
    public void SetCaretLine(int line)
    {
        _caretLine = line;
        if (_document.RequestAtLine(line) is { } block && SelectedRequest?.Block != block)
        {
            SelectedRequest = Requests.FirstOrDefault(r => r.Block == block);
        }
    }

    // ------------------------------------------------------------------ environments

    private void LoadEnvironments()
    {
        _environments = FilePath is null ? EnvironmentSet.Empty : EnvironmentLoader.LoadFor(FilePath);
        var wanted = SelectedEnvironment ?? _settings.Environment;
        _restoring = true;
        EnvironmentNames.Clear();
        EnvironmentNames.Add(NoEnvironment);
        foreach (var name in _environments.Names)
        {
            EnvironmentNames.Add(name);
        }

        var index = wanted is null ? -1 : EnvironmentNames.IndexOf(wanted);
        EnvironmentIndex = index > 0 ? index : _environments.Names.Count > 0 ? 1 : 0;
        _restoring = false;

        EnvironmentInfo = _environments.Directory is null
            ? "No http-client.env.json in this folder or above it."
            : $"{string.Join(", ", _environments.Files.Select(Path.GetFileName))} in {_environments.Directory}"
              + (_environments.Errors.Count > 0 ? $" - {string.Join("; ", _environments.Errors)}" : string.Empty);
    }

    partial void OnEnvironmentIndexChanged(int value)
    {
        if (_restoring)
        {
            return;
        }

        _settings.Environment = SelectedEnvironment;
        SaveSettings();
    }

    [RelayCommand]
    private void ReloadEnvironments()
    {
        _secrets.ClearCache();
        LoadEnvironments();
        StatusMessage = _environments.Directory is null ? "No environment files found." : $"Environments: {_environments.Names.Count}.";
    }

    // ------------------------------------------------------------------ sending

    private bool CanSend() => SelectedRequest is not null && !IsSending;

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync()
    {
        if (SelectedRequest is not { } item || FilePath is null)
        {
            return;
        }

        // Pick up edits to the environment files and user secrets.
        _secrets.ClearCache();
        LoadEnvironments();

        var block = item.Block;
        var prepared = Prepare(block);
        ShowPrepared(TitleOf(block), prepared);
        if (!prepared.CanSend)
        {
            ProblemText = string.Join(Environment.NewLine, prepared.Errors);
            StatusMessage = "Not sent: fix the problems shown on the right.";
            return;
        }

        using var sending = new CancellationTokenSource();
        _sendCts = sending;
        IsSending = true;
        IsBusy = true;
        StatusMessage = $"Sending {prepared.Method} {RequestPreparer.Mask(prepared.Url, prepared.SecretValues)}...";
        try
        {
            var response = await _sender.SendAsync(prepared, CurrentSendOptions(), sending.Token);
            var exchange = new Exchange(prepared, response, null, DateTimeOffset.Now);
            _exchanges.Record(FilePath, block.Name, exchange);
            ShowResponse(response);
            Remember(block, exchange);
            StatusMessage = $"{prepared.Method} {RequestPreparer.Mask(prepared.Url, prepared.SecretValues)}: {response.StatusCode} {response.ReasonPhrase}.";
        }
        catch (HttpSendException ex)
        {
            var exchange = new Exchange(prepared, null, ex.Message, DateTimeOffset.Now);
            _exchanges.Record(FilePath, block.Name, exchange);
            ShowProblem(ex.Message);
            CanTrustCertificate = ex.IsUntrustedLocalhost;
            Remember(block, exchange);
            StatusMessage = "The request failed.";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Cancelled.";
            ResponseStatus = "Cancelled";
        }
        finally
        {
            IsSending = false;
            IsBusy = false;
            _sendCts = null;
        }
    }

    /// <summary>
    /// <c>dotnet dev-certs https --trust</c>, after asking: it changes the certificates of this user, so it never runs by itself.
    /// </summary>
    [RelayCommand]
    private async Task TrustCertificateAsync()
    {
        if (!CanTrustCertificate || IsSending || Ask is null
            || await Ask("Trust the development certificate?",
                "Runs dotnet dev-certs https --trust: programs of your user, browsers included, will trust the certificate ASP.NET Core uses for https on this computer. The system may ask you too. It doesn't help when the app on localhost uses another certificate.",
                ["Trust it", "Cancel"]) != 0)
        {
            return;
        }

        using var running = new CancellationTokenSource();
        _sendCts = running;
        IsSending = true;
        IsBusy = true;
        StatusMessage = "Trusting the development certificate...";
        var lines = new List<string>();
        try
        {
            var exitCode = await _dotnet.StreamAsync(null, ["dev-certs", "https", "--trust"], TimeSpan.FromMinutes(5), (line, _) => lines.Add(line), running.Token);
            if (exitCode == 0)
            {
                CanTrustCertificate = false;
                ProblemText = "The development certificate is trusted now: send the request again.";
                StatusMessage = "Trusted the development certificate.";
            }
            else
            {
                var why = string.Join(Environment.NewLine, lines.Where(l => !string.IsNullOrWhiteSpace(l)).TakeLast(6));
                ProblemText = "The certificate wasn't trusted." + (why.Length > 0 ? Environment.NewLine + why : string.Empty);
                StatusMessage = "The certificate wasn't trusted.";
            }
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Cancelled.";
        }
        finally
        {
            IsSending = false;
            IsBusy = false;
            _sendCts = null;
        }
    }

    /// <summary>The tool was closed: a request still waiting stops, and lets go of its token by itself.</summary>
    public void Dispose() => _sendCts?.Cancel();

    private bool CanCancel() => IsSending;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _sendCts?.Cancel();

    internal PreparedRequest Prepare(HttpRequestBlock block)
    {
        var dotEnvPath = FilePath is null ? null : DotEnvFile.Find(FilePath, _environments.Directory ?? RootFolder);
        Dictionary<string, string>? dotEnv = null;
        var context = new VariableContext
        {
            Environment = _environments.Resolve(SelectedEnvironment),
            EnvironmentName = SelectedEnvironment,
            EnvironmentDirectory = _environments.Directory,
            Secrets = _secrets,
            NamedExchange = name => FilePath is null ? null : _exchanges.Find(FilePath, name),
            DotEnv = name => (dotEnv ??= DotEnvFile.Load(dotEnvPath)).GetValueOrDefault(name),
        };
        return RequestPreparer.Prepare(_document, block, FilePath, context);
    }

    internal SendOptions CurrentSendOptions() => new()
    {
        Timeout = TimeSpan.FromSeconds(TimeoutSeconds),
        FollowRedirects = FollowRedirects,
        TrustLocalhostCertificates = TrustLocalhostCertificates,
    };

    private void ClearResponse()
    {
        HasResponse = false;
        ResponseStatus = string.Empty;
        ResponseMeta = string.Empty;
        ResponseLanguage = SyntaxLanguage.None;
        ResponseBody = string.Empty;
        RequestText = string.Empty;
        ProblemText = null;
        CanTrustCertificate = false;
        WarningText = null;
        ResponseIsGood = ResponseIsBad = false;
        ResponseHeaders.Clear();
        UsedVariables.Clear();
        LastResponseBody = null;
        LastRequest = null;
        ResponseTitle = "No response yet";
        Mark(null);
    }

    private static string TitleOf(HttpRequestBlock block) => block.Name ?? block.Title ?? block.Comment ?? $"{block.Method} request";

    private void ShowProblem(string message)
    {
        ProblemText = message;
        ResponseStatus = "Failed";
        ResponseIsBad = true;
    }

    private void ShowPrepared(string title, PreparedRequest prepared)
    {
        ClearResponse();
        HasResponse = true;
        LastRequest = prepared;
        ResponseTitle = title;
        WarningText = prepared.Warnings.Count > 0 ? string.Join(Environment.NewLine, prepared.Warnings) : null;

        var text = new StringBuilder();
        text.Append(prepared.Method).Append(' ').Append(prepared.Url);
        if (prepared.Version is not null)
        {
            text.Append(' ').Append(prepared.Version);
        }

        text.AppendLine();
        foreach (var header in prepared.Headers)
        {
            text.Append(header.Name).Append(": ").AppendLine(header.Value);
        }

        if (prepared.BodyText is { } body)
        {
            text.AppendLine().Append(body);
        }

        RequestText = RequestPreparer.Mask(text.ToString(), prepared.SecretValues);
        foreach (var variable in prepared.Variables.OrderBy(v => v.Name, StringComparer.Ordinal))
        {
            var value = variable.IsSecret ? "•••••• (hidden)" : RequestPreparer.Mask(variable.Value, prepared.SecretValues);
            UsedVariables.Add(new NameValueRow(variable.Name, value, variable.Source));
        }
    }

    private void ShowResponse(ReceivedResponse response)
    {
        ResponseStatus = $"{response.StatusCode} {response.ReasonPhrase}";
        ResponseIsGood = response.StatusCode < 400;
        ResponseIsBad = response.StatusCode >= 400;
        var size = response.Body.Length;
        ResponseMeta = $"{FormatDuration(response.Elapsed)} · {FormatSize(size)}{(response.Truncated ? " (cut)" : string.Empty)} · {response.Version}";
        LastResponseBody = response.Body;
        foreach (var header in response.Headers)
        {
            ResponseHeaders.Add(new NameValueRow(header.Name, header.Value));
        }

        var decoded = BodyDecoder.Decode(response);
        ResponseLanguage = decoded.Kind switch
        {
            BodyKind.Json => SyntaxLanguage.Json,
            BodyKind.Xml or BodyKind.Html => SyntaxLanguage.Xml,
            _ => SyntaxLanguage.None,
        };
        ResponseBody = decoded.Kind switch
        {
            BodyKind.Empty => "(empty body)",
            BodyKind.Binary => $"Binary content ({response.ContentType ?? "unknown type"}, {FormatSize(size)}). Use \"Save body\" to keep it.",
            _ => decoded.Display,
        };
        if (response.Truncated)
        {
            WarningText = (WarningText is null ? string.Empty : WarningText + Environment.NewLine)
                          + $"The body was cut at {FormatSize(size)}.";
        }
    }

    internal static string FormatDuration(TimeSpan elapsed) =>
        elapsed.TotalSeconds >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{elapsed.TotalSeconds:0.00} s")
            : string.Create(CultureInfo.InvariantCulture, $"{elapsed.TotalMilliseconds:0} ms");

    internal static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes} B"),
        < 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.0} KB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0 / 1024.0:0.0} MB"),
    };

    /// <summary>The selected request as a curl command, with every value filled in (secrets too).</summary>
    public string? BuildCurl()
    {
        if (SelectedRequest is not { } item)
        {
            return null;
        }

        var prepared = Prepare(item.Block);
        if (!prepared.CanSend)
        {
            StatusMessage = $"Can't build the command: {prepared.Errors[0]}";
            return null;
        }

        string? bodyFile = null;
        if (item.Block.BodyFile is { } file && !item.Block.BodyFileHasVariables && FilePath is not null)
        {
            bodyFile = Path.IsPathRooted(file) ? file : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(FilePath)!, file));
        }

        return CurlExporter.ToCurl(prepared, bodyFile);
    }

    // ------------------------------------------------------------------ options

    partial void OnFollowRedirectsChanged(bool value)
    {
        _settings.FollowRedirects = value;
        SaveSettings();
    }

    partial void OnTrustLocalhostCertificatesChanged(bool value)
    {
        _settings.TrustLocalhostCertificates = value;
        SaveSettings();
    }

    partial void OnTimeoutSecondsChanged(int value)
    {
        _settings.TimeoutSeconds = value;
        SaveSettings();
    }

    partial void OnWrapResponseChanged(bool value)
    {
        _settings.WrapResponse = value;
        SaveSettings();
    }

    [RelayCommand]
    private void SetTimeout(string? seconds)
    {
        if (int.TryParse(seconds, CultureInfo.InvariantCulture, out var value) && value > 0)
        {
            TimeoutSeconds = value;
            StatusMessage = $"Timeout: {value} s.";
        }
    }

    private void SaveSettings()
    {
        if (!_restoring)
        {
            _settingsStore.Save(_settings);
        }
    }

    private static bool SamePath(string? a, string? b) =>
        a is not null && b is not null
                      && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b),
                          OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static bool IsUnder(string path, string root)
    {
        var relative = Path.GetRelativePath(root, path);
        return !relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
    }
}

/// <summary>The OpenAPI dialog's answer: the description and how many files to make of it.</summary>
public sealed record OpenApiChoice(string Source, OpenApiSplit Split);
