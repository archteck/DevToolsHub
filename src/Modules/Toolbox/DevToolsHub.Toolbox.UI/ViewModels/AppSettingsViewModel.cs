using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed record SettingsFormatOption(SettingsOutputFormat Format, string Name);

/// <summary>A pair of global keys for the copy cycle: one copies the next thing, the other goes back.</summary>
public sealed record CopyKeysOption(string Next, string Back)
{
    public string Name => $"{Pretty(Next)}  /  {Pretty(Back)}";

    private static string Pretty(string gesture) =>
        gesture.Replace("Right", "\u2192", StringComparison.Ordinal).Replace("Left", "\u2190", StringComparison.Ordinal);
}

/// <summary>What the tool remembers: the choices, never the settings themselves.</summary>
public sealed class AppSettingsToolSettings
{
    /// <summary>Kept for files written by 1.2.0; <see cref="KeyStyle"/> wins when present.</summary>
    public bool DoubleUnderscore { get; set; }

    public SettingsKeyStyle? KeyStyle { get; set; }

    public SettingsOutputFormat Format { get; set; } = SettingsOutputFormat.KeyValue;

    public bool ShowGrid { get; set; }

    public string? NextKey { get; set; }

    public bool OnlyChanges { get; set; }

    public bool CompareShowSame { get; set; }
}

/// <summary>One line of the comparison: a key with its value on each side.</summary>
public sealed class CompareRow(SettingDifference difference, string key)
{
    public string Key { get; } = key;

    public string Left { get; } = difference.Left ?? "(not set)";

    public string Right { get; } = difference.Right ?? "(not set)";

    public SettingDifferenceKind Kind { get; } = difference.Kind;

    public bool IsChanged => Kind == SettingDifferenceKind.Changed;

    public bool IsOnlyLeft => Kind == SettingDifferenceKind.OnlyLeft;

    public bool IsOnlyRight => Kind == SettingDifferenceKind.OnlyRight;

    public bool IsSame => Kind == SettingDifferenceKind.Same;

    public string Status => Kind switch
    {
        SettingDifferenceKind.Changed => "changed",
        SettingDifferenceKind.OnlyLeft => "left only",
        SettingDifferenceKind.OnlyRight => "right only",
        _ => "same",
    };
}

/// <summary>One line of the key | value grid.</summary>
public sealed partial class SettingRow(int index, string key, string value, bool dotInName) : ObservableObject
{
    public int Index { get; } = index;

    public string Number { get; } = (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

    public string Key { get; } = key;

    public string Value { get; } = value;

    /// <summary>With dotted keys, a name with a dot of its own can't be reached by Azure Pipelines substitution.</summary>
    public bool DotInName { get; } = dotInName;

    [ObservableProperty]
    private bool _isKeyNext;

    [ObservableProperty]
    private bool _isValueNext;

    [ObservableProperty]
    private bool _isDone;
}

[JsonSerializable(typeof(AppSettingsToolSettings))]
internal sealed partial class AppSettingsJsonContext : JsonSerializerContext;

public sealed partial class AppSettingsViewModel : SmallToolViewModel, IDisposable, IAcceptsFiles
{
    public const string NextCommandName = "appsettings.next";
    public const string BackCommandName = "appsettings.back";
    private const string SettingsId = "appsettings";
    private bool _loading;
    private bool _keepEnvironmentEditor;
    private string? _basePath;
    private IReadOnlyList<SettingEntry> _all = [];
    private CopyCycle _cycle = new([]);
    private readonly List<ShortcutRegistration> _shortcuts = [];

    public AppSettingsViewModel(IToolHost host)
        : base(host)
    {
        var saved = host.Settings.Load(SettingsId, AppSettingsJsonContext.Default.AppSettingsToolSettings) ?? new AppSettingsToolSettings();
        _loading = true;
        SelectedFormat = Formats.FirstOrDefault(f => f.Format == saved.Format) ?? Formats[0];
        KeyStyle = saved.KeyStyle ?? (saved.DoubleUnderscore ? SettingsKeyStyle.DoubleUnderscore : SettingsKeyStyle.Colon);
        ShowGrid = saved.ShowGrid;
        SelectedKeys = KeysOptions.FirstOrDefault(k => k.Next == saved.NextKey) ?? KeysOptions[0];
        OnlyChanges = saved.OnlyChanges;
        CompareShowSame = saved.CompareShowSame;
        _loading = false;
    }

    public IReadOnlyList<SettingsFormatOption> Formats { get; } =
    [
        new(SettingsOutputFormat.KeyValue, "key=value lines"),
        new(SettingsOutputFormat.AzureAppService, "Azure App Service (Advanced edit)"),
        new(SettingsOutputFormat.DotEnv, ".env file"),
        new(SettingsOutputFormat.FlatJson, "Flat JSON object"),
        new(SettingsOutputFormat.Yaml, "YAML name/value list"),
    ];

    public IReadOnlyList<CopyKeysOption> KeysOptions { get; } =
    [
        new("Ctrl+Alt+Right", "Ctrl+Alt+Left"),
        new("Ctrl+Alt+PageDown", "Ctrl+Alt+PageUp"),
        new("Win+Alt+Right", "Win+Alt+Left"),
        new("Ctrl+Shift+F9", "Ctrl+Shift+F8"),
    ];

    /// <summary>0 = Flatten, 1 = Compare, 2 = Back to JSON.</summary>
    [ObservableProperty]
    private int _page;

    [ObservableProperty]
    private string _baseJson = string.Empty;

    /// <summary>appsettings.X.json files next to the opened base file.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEnvironmentFiles))]
    private IReadOnlyList<string> _environmentFiles = [];

    [ObservableProperty]
    private string? _selectedEnvironmentFile;

    /// <summary>Only the keys the environment file sets to something new: what its variable group needs.</summary>
    [ObservableProperty]
    private bool _onlyChanges;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCompareError))]
    private string? _compareError;

    [ObservableProperty]
    private string _leftJson = string.Empty;

    [ObservableProperty]
    private string _rightJson = string.Empty;

    [ObservableProperty]
    private string? _leftFile;

    [ObservableProperty]
    private string? _rightFile;

    [ObservableProperty]
    private bool _compareShowSame;

    [ObservableProperty]
    private IReadOnlyList<CompareRow> _compareRows = [];

    [ObservableProperty]
    private string _compareSummary = string.Empty;

    [ObservableProperty]
    private string _overrideJson = string.Empty;

    [ObservableProperty]
    private string? _baseFile;

    [ObservableProperty]
    private string? _overrideFile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsColon), nameof(IsDoubleUnderscore), nameof(IsDot))]
    private SettingsKeyStyle _keyStyle;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAzure))]
    private SettingsFormatOption _selectedFormat = null!;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowText), nameof(CanStartCopyOneByOne))]
    private bool _showGrid;

    [ObservableProperty]
    private bool _slotSetting;

    [ObservableProperty]
    private string _filter = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<SettingEntry> _entries = [];

    [ObservableProperty]
    private IReadOnlyList<SettingRow> _rows = [];

    [ObservableProperty]
    private string _output = string.Empty;

    [ObservableProperty]
    private string _summary = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDotWarning))]
    private string? _dotWarning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    [ObservableProperty]
    private string _flatInput = string.Empty;

    [ObservableProperty]
    private string _jsonOutput = string.Empty;

    [ObservableProperty]
    private bool _typedValues = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnflattenError))]
    private string? _unflattenError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartCopyOneByOne))]
    private bool _copyMode;

    [ObservableProperty]
    private CopyKeysOption _selectedKeys = null!;

    /// <summary>What the next key press copies: "Next: value of Bookstore:PageSize (2 of 8)".</summary>
    [ObservableProperty]
    private string _cycleStatus = string.Empty;

    [ObservableProperty]
    private string _lastCopied = string.Empty;

    /// <summary>How the keys work here, or why they don't and what to do instead.</summary>
    [ObservableProperty]
    private string _shortcutHelp = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasShortcutProblem))]
    private string? _shortcutProblem;

    public bool IsColon
    {
        get => KeyStyle == SettingsKeyStyle.Colon;
        set
        {
            if (value)
            {
                KeyStyle = SettingsKeyStyle.Colon;
            }
        }
    }

    public bool IsDoubleUnderscore
    {
        get => KeyStyle == SettingsKeyStyle.DoubleUnderscore;
        set
        {
            if (value)
            {
                KeyStyle = SettingsKeyStyle.DoubleUnderscore;
            }
        }
    }

    public bool IsDot
    {
        get => KeyStyle == SettingsKeyStyle.Dot;
        set
        {
            if (value)
            {
                KeyStyle = SettingsKeyStyle.Dot;
            }
        }
    }

    public bool GlobalKeysAvailable => Host.Shortcuts.GlobalKeysUnavailableReason is null;

    public bool ShowText
    {
        get => !ShowGrid;
        set => ShowGrid = !value;
    }

    public bool IsAzure => SelectedFormat.Format == SettingsOutputFormat.AzureAppService;

    public bool HasError => Error is not null;

    public bool HasEnvironmentFiles => EnvironmentFiles.Count > 0;

    public bool HasOverride => !string.IsNullOrWhiteSpace(OverrideJson);

    /// <summary>The environment file's text box: hidden until a file is opened or pasted, so the base file gets the room.</summary>
    public bool ShowEnvironmentEditor => HasOverride || _keepEnvironmentEditor;

    /// <summary>"Copy one by one..." is offered under the grid; the panel with its keys only shows once asked for.</summary>
    public bool CanStartCopyOneByOne => ShowGrid && !CopyMode;

    public bool HasCompareError => CompareError is not null;

    public string LeftTitle => LeftFile is null ? "LEFT" : "LEFT · " + LeftFile;

    public string RightTitle => RightFile is null ? "RIGHT" : "RIGHT · " + RightFile;

    public bool HasDotWarning => DotWarning is not null;

    public bool HasUnflattenError => UnflattenError is not null;

    public bool HasShortcutProblem => ShortcutProblem is not null;

    public string NextCommandLine => Host.Shortcuts.CommandLineFor(NextCommandName);

    public string BackCommandLine => Host.Shortcuts.CommandLineFor(BackCommandName);

    partial void OnBaseJsonChanged(string value) => Flatten();

    partial void OnOverrideJsonChanged(string value)
    {
        // Once shown, the editor stays while the text is wiped to type another: only Clear hides it.
        _keepEnvironmentEditor |= HasOverride;
        OnPropertyChanged(nameof(HasOverride));
        OnPropertyChanged(nameof(ShowEnvironmentEditor));
        Flatten();
    }

    partial void OnOnlyChangesChanged(bool value)
    {
        Save();
        Flatten();
    }

    partial void OnSelectedEnvironmentFileChanged(string? value)
    {
        if (value is not null && _basePath is not null && !_loading)
        {
            _ = LoadOverrideAsync(Path.Combine(Path.GetDirectoryName(_basePath) ?? ".", value));
        }
    }

    partial void OnLeftJsonChanged(string value) => Compare();

    partial void OnRightJsonChanged(string value) => Compare();

    partial void OnLeftFileChanged(string? value) => OnPropertyChanged(nameof(LeftTitle));

    partial void OnRightFileChanged(string? value) => OnPropertyChanged(nameof(RightTitle));

    partial void OnCompareShowSameChanged(bool value)
    {
        Save();
        Compare();
    }

    partial void OnPageChanged(int value)
    {
        // The first look at Compare starts from the files of Flatten.
        if (value == 1 && LeftJson.Length == 0 && RightJson.Length == 0 && BaseJson.Length > 0)
        {
            UseFlattenFiles();
        }
    }

    partial void OnFilterChanged(string value) => Show();

    partial void OnSlotSettingChanged(bool value) => Show();

    partial void OnKeyStyleChanged(SettingsKeyStyle value)
    {
        Save();
        Show();
        Compare();
    }

    partial void OnSelectedFormatChanged(SettingsFormatOption value)
    {
        Save();
        Show();
    }

    partial void OnShowGridChanged(bool value)
    {
        Save();
        if (!value)
        {
            CopyMode = false;
        }
    }

    partial void OnSelectedKeysChanged(CopyKeysOption value)
    {
        Save();
        if (CopyMode && !_loading)
        {
            _ = RegisterShortcutsAsync();
        }
    }

    partial void OnCopyModeChanged(bool value)
    {
        if (value)
        {
            ShowGrid = true;
            _cycle.Reset();
            UpdateCycle();
            _ = RegisterShortcutsAsync();
        }
        else
        {
            ReleaseShortcuts();
            ShortcutHelp = string.Empty;
            ShortcutProblem = null;
            UpdateCycle();
        }
    }

    partial void OnFlatInputChanged(string value) => Unflatten();

    partial void OnTypedValuesChanged(bool value) => Unflatten();

    [RelayCommand]
    private async Task OpenBaseAsync()
    {
        var path = await PickAsync("Open appsettings.json").ConfigureAwait(true);
        if (path is not null)
        {
            await LoadBaseAsync(path).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task OpenOverrideAsync()
    {
        var path = await PickAsync("Open the environment file (appsettings.Production.json...)").ConfigureAwait(true);
        if (path is not null)
        {
            await LoadOverrideAsync(path).ConfigureAwait(true);
        }
    }

    public async Task LoadOverrideAsync(string path)
    {
        var text = await ReadAsync(path).ConfigureAwait(true);
        if (text is not null)
        {
            OverrideFile = Path.GetFileName(path);
            OverrideJson = text;
        }
    }

    /// <summary>
    /// appsettings.json opens as the base; appsettings.Production.json goes on top (with its base
    /// next to it opened first when there is none yet); a .env or key=value file goes to Back to JSON.
    /// Two JSON files that aren't base + environment are compared.
    /// </summary>
    public async Task OpenFilesAsync(IReadOnlyList<string> paths)
    {
        var json = paths.Where(p => p.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).ToList();
        var other = paths.Except(json).FirstOrDefault();
        if (json.Count == 0 && other is not null)
        {
            if (await ReadAsync(other).ConfigureAwait(true) is { } flat)
            {
                FlatInput = flat;
                Page = 2;
            }

            return;
        }

        var environments = json.Where(p => SettingsComparer.EnvironmentOf(p) is not null).ToList();
        var bases = json.Except(environments).ToList();
        if (json.Count == 2 && (bases.Count != 1 || environments.Count != 1))
        {
            await LoadCompareAsync(json[0], left: true).ConfigureAwait(true);
            await LoadCompareAsync(json[1], left: false).ConfigureAwait(true);
            Page = 1;
            return;
        }

        Page = 0;
        if (bases.Count > 0)
        {
            await LoadBaseAsync(bases[0]).ConfigureAwait(true);
        }
        else if (environments.Count > 0 && BaseJson.Length == 0
                 && SettingsComparer.BaseNameOf(environments[0]) is { } baseName
                 && Path.Combine(Path.GetDirectoryName(environments[0]) ?? ".", baseName) is var sibling && File.Exists(sibling))
        {
            await LoadBaseAsync(sibling).ConfigureAwait(true);
        }

        if (environments.Count > 0)
        {
            await LoadOverrideAsync(environments[0]).ConfigureAwait(true);
            _loading = true;
            SelectedEnvironmentFile = EnvironmentFiles.FirstOrDefault(f => string.Equals(f, Path.GetFileName(environments[0]), StringComparison.OrdinalIgnoreCase));
            _loading = false;
        }
    }

    [RelayCommand]
    private async Task OpenLeftAsync()
    {
        if (await PickAsync("Open the left file").ConfigureAwait(true) is { } path)
        {
            await LoadCompareAsync(path, left: true).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task OpenRightAsync()
    {
        if (await PickAsync("Open the right file").ConfigureAwait(true) is { } path)
        {
            await LoadCompareAsync(path, left: false).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task PasteLeftAsync()
    {
        if (await Host.Clipboard.GetTextAsync().ConfigureAwait(true) is { Length: > 0 } text)
        {
            LeftFile = null;
            LeftJson = text;
        }
    }

    [RelayCommand]
    private async Task PasteRightAsync()
    {
        if (await Host.Clipboard.GetTextAsync().ConfigureAwait(true) is { Length: > 0 } text)
        {
            RightFile = null;
            RightJson = text;
        }
    }

    [RelayCommand]
    private void SwapSides()
    {
        (LeftFile, RightFile) = (RightFile, LeftFile);
        var left = LeftJson;
        _loading = true;
        LeftJson = RightJson;
        _loading = false;
        RightJson = left;
    }

    /// <summary>Compares the base and environment files of Flatten.</summary>
    [RelayCommand]
    private void UseFlattenFiles()
    {
        LeftFile = BaseFile ?? (BaseJson.Length > 0 ? "base" : null);
        RightFile = OverrideFile ?? (OverrideJson.Length > 0 ? "environment" : null);
        _loading = true;
        LeftJson = BaseJson;
        _loading = false;
        RightJson = OverrideJson;
    }

    /// <summary>The differences as text: key, then left → right.</summary>
    [RelayCommand]
    private Task CopyDifferencesAsync() =>
        CopyCommand.ExecuteAsync(string.Join(Environment.NewLine, CompareRows
            .Where(r => !r.IsSame)
            .Select(r => $"{r.Key}: {r.Left} -> {r.Right}")));

    private async Task LoadCompareAsync(string path, bool left)
    {
        if (await ReadAsync(path).ConfigureAwait(true) is not { } text)
        {
            return;
        }

        if (left)
        {
            LeftFile = Path.GetFileName(path);
            LeftJson = text;
        }
        else
        {
            RightFile = Path.GetFileName(path);
            RightJson = text;
        }
    }

    /// <summary>Opens a file as the base; an appsettings.X.json next to it is not loaded on its own.</summary>
    public async Task LoadBaseAsync(string path)
    {
        var text = await ReadAsync(path).ConfigureAwait(true);
        if (text is not null)
        {
            _basePath = path;
            BaseFile = Path.GetFileName(path);
            BaseJson = text;
            _loading = true;
            EnvironmentFiles = [.. SettingsComparer.EnvironmentFilesNextTo(path).Select(Path.GetFileName).OfType<string>()];
            SelectedEnvironmentFile = null;
            _loading = false;
        }
    }

    [RelayCommand]
    private void StartCopyOneByOne() => CopyMode = true;

    [RelayCommand]
    private void StopCopyOneByOne() => CopyMode = false;

    [RelayCommand]
    private async Task PasteOverrideAsync()
    {
        var text = await Host.Clipboard.GetTextAsync().ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(text))
        {
            Host.Notifier.ShowError("The clipboard has no text: copy appsettings.Production.json or the like first.");
            return;
        }

        OverrideFile = null;
        _loading = true;
        SelectedEnvironmentFile = null;
        _loading = false;
        OverrideJson = text;
    }

    [RelayCommand]
    private void ClearOverride()
    {
        _keepEnvironmentEditor = false;
        OverrideFile = null;
        OverrideJson = string.Empty;
        _loading = true;
        SelectedEnvironmentFile = null;
        _loading = false;
    }

    [RelayCommand]
    private Task CopyOutputAsync() => CopyCommand.ExecuteAsync(Output);

    [RelayCommand]
    private Task CopyJsonAsync() => CopyCommand.ExecuteAsync(JsonOutput);

    [RelayCommand]
    private async Task PasteFlatAsync()
    {
        var text = await Host.Clipboard.GetTextAsync().ConfigureAwait(true);
        if (!string.IsNullOrEmpty(text))
        {
            FlatInput = text;
        }
    }

    /// <summary>Copies the next key or value (key, value, next key...).</summary>
    [RelayCommand]
    private Task CopyNextAsync()
    {
        if (_cycle.Count == 0)
        {
            return Task.CompletedTask;
        }

        var step = _cycle.Next();
        if (step is null)
        {
            LastCopied = $"All {_cycle.Count} settings were copied. Back goes to the last value; a key or value in the grid starts from there.";
            return Task.CompletedTask;
        }

        return CopyStepAsync(step);
    }

    [RelayCommand]
    private Task CopyBackAsync() => _cycle.Previous() is { } step ? CopyStepAsync(step) : Task.CompletedTask;

    [RelayCommand]
    private Task CopyRowKeyAsync(SettingRow row) => _cycle.MoveTo(row.Index, CopyPart.Key) is { } step ? CopyStepAsync(step) : Task.CompletedTask;

    [RelayCommand]
    private Task CopyRowValueAsync(SettingRow row) => _cycle.MoveTo(row.Index, CopyPart.Value) is { } step ? CopyStepAsync(step) : Task.CompletedTask;

    [RelayCommand]
    private void RestartCycle()
    {
        _cycle.Reset();
        LastCopied = string.Empty;
        UpdateCycle();
    }

    /// <summary>Raised when the tool is closed: its copy window closes with it.</summary>
    public event EventHandler? Closed;

    public void Dispose()
    {
        ReleaseShortcuts();
        Closed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>JSON is the base file; key=value lines, a .env or the Azure list go to Back to JSON.</summary>
    protected override bool HasCustomExample => true;

    public override void LoadExample()
    {
        OnPaste(ToolExamples.AppSettings);
        OverrideFile = null;
        OverrideJson = ToolExamples.AppSettingsProduction;
    }

    protected override void OnPaste(string text)
    {
        var trimmed = text.TrimStart();
        if (trimmed.StartsWith('{') || trimmed.Length == 0)
        {
            BaseFile = null;
            _basePath = null;
            EnvironmentFiles = [];
            BaseJson = text;
            Page = 0;
        }
        else
        {
            FlatInput = text;
            Page = 2;
        }
    }

    private async Task CopyStepAsync(CopyStep step)
    {
        await Host.Clipboard.SetTextAsync(step.Text).ConfigureAwait(true);
        var key = Rows[step.Index].Key;
        LastCopied = step.Part == CopyPart.Key ? $"Copied the key {key}" : $"Copied the value of {key}";
        UpdateCycle();
    }

    private void UpdateCycle()
    {
        var current = _cycle.Current;
        var upcoming = CopyMode ? _cycle.Upcoming : null;
        foreach (var row in Rows)
        {
            row.IsKeyNext = upcoming is { Part: CopyPart.Key } && upcoming.Index == row.Index;
            row.IsValueNext = upcoming is { Part: CopyPart.Value } && upcoming.Index == row.Index;
            row.IsDone = current is not null && (row.Index < current.Index || (row.Index == current.Index && current.Part == CopyPart.Value));
        }

        if (_cycle.Count == 0)
        {
            CycleStatus = "Nothing to copy yet: paste or open an appsettings.json.";
        }
        else if (_cycle.Upcoming is { } next)
        {
            CycleStatus = $"Next: {(next.Part == CopyPart.Key ? "key" : "value")} of {Rows[next.Index].Key}  ({next.Index + 1} of {_cycle.Count})";
        }
        else
        {
            CycleStatus = $"Done: all {_cycle.Count} settings copied.";
        }
    }

    private async Task RegisterShortcutsAsync()
    {
        ReleaseShortcuts();
        var keys = SelectedKeys;
        var next = await Host.Shortcuts.RegisterAsync(NextCommandName, keys.Next, () => CopyNextCommand.Execute(null)).ConfigureAwait(true);
        var back = await Host.Shortcuts.RegisterAsync(BackCommandName, keys.Back, () => CopyBackCommand.Execute(null)).ConfigureAwait(true);
        if (!CopyMode)
        {
            next.Dispose();
            back.Dispose();
            return;
        }

        _shortcuts.Add(next);
        _shortcuts.Add(back);
        if (next.KeyRegistered && back.KeyRegistered)
        {
            ShortcutHelp = $"{keys.Name} work in any app: paste into the browser, press the key, paste again.";
            ShortcutProblem = null;
        }
        else
        {
            ShortcutHelp = "Use the buttons, or bind keys in your desktop's shortcut settings to these commands:";
            ShortcutProblem = next.KeyProblem ?? back.KeyProblem ?? Host.Shortcuts.GlobalKeysUnavailableReason;
        }
    }

    private void ReleaseShortcuts()
    {
        foreach (var registration in _shortcuts)
        {
            registration.Dispose();
        }

        _shortcuts.Clear();
    }

    private Task<string?> PickAsync(string title) =>
        Host.Dialogs.OpenFileAsync(title, [new FileFilter("JSON", ["*.json"]), new FileFilter("All files", ["*"])]);

    private async Task<string?> ReadAsync(string path)
    {
        try
        {
            return await File.ReadAllTextAsync(path).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't read the file: " + ex.Message);
            return null;
        }
    }

    private void Flatten()
    {
        var files = string.IsNullOrWhiteSpace(OverrideJson) ? new[] { BaseJson } : [BaseJson, OverrideJson];
        var changesOnly = OnlyChanges && files.Length > 1;
        var result = changesOnly ? SettingsComparer.Changes(BaseJson, OverrideJson) : SettingsFlattener.Merge(files);
        Error = result.Error;
        _all = result.Success ? result.Entries : [];
        Show();
        if (result.Success && _all.Count > 0)
        {
            Summary = changesOnly
                ? $"{_all.Count} settings the environment file changes or adds"
                : $"{_all.Count} settings" + (files.Length > 1 ? $", {result.Overridden} changed by the environment file" : string.Empty);
        }
        else
        {
            Summary = string.Empty;
        }
    }

    private void Show()
    {
        var filtered = SettingsFlattener.Filter(_all, Filter);
        Entries = [.. filtered.Select(e => e with { Key = SettingsFlattener.KeyFor(e.Key, KeyStyle) })];
        var dots = KeyStyle == SettingsKeyStyle.Dot ? filtered.Count(e => SettingsFlattener.HasDotInName(e.Key)) : 0;
        Rows = [.. filtered.Select((e, i) => new SettingRow(i, Entries[i].Key, e.Value, dots > 0 && SettingsFlattener.HasDotInName(e.Key)))];
        DotWarning = dots == 0
            ? null
            : $"{dots} key{(dots == 1 ? " has" : "s have")} a dot in a name (like Microsoft.AspNetCore): Azure Pipelines can't tell it from a deeper key, so set {(dots == 1 ? "it" : "them")} another way.";
        Output = Entries.Count == 0
            ? string.Empty
            : SettingsFlattener.Format(filtered, KeyStyle, SelectedFormat.Format, SlotSetting);
        _cycle = new CopyCycle(Entries);
        UpdateCycle();
    }

    private void Compare()
    {
        if (_loading)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(LeftJson) || string.IsNullOrWhiteSpace(RightJson))
        {
            CompareRows = [];
            CompareError = null;
            CompareSummary = "Open or paste a file on each side: base and environment, or Staging and Production.";
            return;
        }

        var result = SettingsComparer.Compare(LeftJson, RightJson);
        CompareError = result.Error;
        CompareRows = [.. result.Rows
            .Where(r => CompareShowSame || r.Kind != SettingDifferenceKind.Same)
            .OrderBy(r => r.Kind == SettingDifferenceKind.Same)
            .Select(r => new CompareRow(r, SettingsFlattener.KeyFor(r.Key, KeyStyle)))];
        CompareSummary = !result.Success
            ? string.Empty
            : result.Rows.All(r => r.Kind == SettingDifferenceKind.Same)
                ? $"The same {result.Rows.Count} settings on both sides."
                : $"{result.Count(SettingDifferenceKind.Changed)} changed · {result.Count(SettingDifferenceKind.OnlyLeft)} only left · {result.Count(SettingDifferenceKind.OnlyRight)} only right · {result.Count(SettingDifferenceKind.Same)} the same";
    }

    private void Unflatten()
    {
        var result = SettingsFlattener.Unflatten(FlatInput, TypedValues);
        UnflattenError = result.Error;
        if (result.Success)
        {
            JsonOutput = result.Text;
        }
    }

    private void Save()
    {
        if (_loading)
        {
            return;
        }

        Host.Settings.Save(SettingsId, new AppSettingsToolSettings
        {
            DoubleUnderscore = KeyStyle == SettingsKeyStyle.DoubleUnderscore,
            KeyStyle = KeyStyle,
            Format = SelectedFormat.Format,
            ShowGrid = ShowGrid,
            NextKey = SelectedKeys?.Next,
            OnlyChanges = OnlyChanges,
            CompareShowSame = CompareShowSame,
        }, AppSettingsJsonContext.Default.AppSettingsToolSettings);
    }
}
