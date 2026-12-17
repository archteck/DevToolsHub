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

public sealed partial class AppSettingsViewModel : SmallToolViewModel, IDisposable
{
    public const string NextCommandName = "appsettings.next";
    public const string BackCommandName = "appsettings.back";
    private const string SettingsId = "appsettings";
    private readonly bool _loading;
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

    [ObservableProperty]
    private string _baseJson = string.Empty;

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
    [NotifyPropertyChangedFor(nameof(ShowText))]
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

    public bool HasDotWarning => DotWarning is not null;

    public bool HasUnflattenError => UnflattenError is not null;

    public bool HasShortcutProblem => ShortcutProblem is not null;

    public string NextCommandLine => Host.Shortcuts.CommandLineFor(NextCommandName);

    public string BackCommandLine => Host.Shortcuts.CommandLineFor(BackCommandName);

    partial void OnBaseJsonChanged(string value) => Flatten();

    partial void OnOverrideJsonChanged(string value) => Flatten();

    partial void OnFilterChanged(string value) => Show();

    partial void OnSlotSettingChanged(bool value) => Show();

    partial void OnKeyStyleChanged(SettingsKeyStyle value)
    {
        Save();
        Show();
    }

    partial void OnSelectedFormatChanged(SettingsFormatOption value)
    {
        Save();
        Show();
    }

    partial void OnShowGridChanged(bool value) => Save();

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
            var text = await ReadAsync(path).ConfigureAwait(true);
            if (text is not null)
            {
                OverrideFile = Path.GetFileName(path);
                OverrideJson = text;
            }
        }
    }

    /// <summary>Opens a file as the base; an appsettings.X.json next to it is not loaded on its own.</summary>
    public async Task LoadBaseAsync(string path)
    {
        var text = await ReadAsync(path).ConfigureAwait(true);
        if (text is not null)
        {
            BaseFile = Path.GetFileName(path);
            BaseJson = text;
        }
    }

    [RelayCommand]
    private void ClearOverride()
    {
        OverrideFile = null;
        OverrideJson = string.Empty;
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

    public void Dispose() => ReleaseShortcuts();

    protected override void OnPaste(string text) => BaseJson = text;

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
        var result = SettingsFlattener.Merge(files);
        Error = result.Error;
        _all = result.Success ? result.Entries : [];
        Show();
        if (result.Success && _all.Count > 0)
        {
            Summary = $"{_all.Count} settings" + (files.Length > 1 ? $", {result.Overridden} changed by the environment file" : string.Empty);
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
        }, AppSettingsJsonContext.Default.AppSettingsToolSettings);
    }
}
