using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed record SettingsFormatOption(SettingsOutputFormat Format, string Name);

/// <summary>What the tool remembers: the choices, never the settings themselves.</summary>
public sealed class AppSettingsToolSettings
{
    public bool DoubleUnderscore { get; set; }

    public SettingsOutputFormat Format { get; set; } = SettingsOutputFormat.KeyValue;
}

[JsonSerializable(typeof(AppSettingsToolSettings))]
internal sealed partial class AppSettingsJsonContext : JsonSerializerContext;

public sealed partial class AppSettingsViewModel : SmallToolViewModel
{
    private const string SettingsId = "appsettings";
    private readonly bool _loading;
    private IReadOnlyList<SettingEntry> _all = [];

    public AppSettingsViewModel(IToolHost host)
        : base(host)
    {
        var saved = host.Settings.Load(SettingsId, AppSettingsJsonContext.Default.AppSettingsToolSettings) ?? new AppSettingsToolSettings();
        _loading = true;
        SelectedFormat = Formats.FirstOrDefault(f => f.Format == saved.Format) ?? Formats[0];
        DoubleUnderscore = saved.DoubleUnderscore;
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

    [ObservableProperty]
    private string _baseJson = string.Empty;

    [ObservableProperty]
    private string _overrideJson = string.Empty;

    [ObservableProperty]
    private string? _baseFile;

    [ObservableProperty]
    private string? _overrideFile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsColon))]
    private bool _doubleUnderscore;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAzure))]
    private SettingsFormatOption _selectedFormat = null!;

    [ObservableProperty]
    private bool _slotSetting;

    [ObservableProperty]
    private string _filter = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<SettingEntry> _entries = [];

    [ObservableProperty]
    private string _output = string.Empty;

    [ObservableProperty]
    private string _summary = string.Empty;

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

    public bool IsColon => !DoubleUnderscore;

    public bool IsAzure => SelectedFormat.Format == SettingsOutputFormat.AzureAppService;

    public bool HasError => Error is not null;

    public bool HasUnflattenError => UnflattenError is not null;

    partial void OnBaseJsonChanged(string value) => Flatten();

    partial void OnOverrideJsonChanged(string value) => Flatten();

    partial void OnFilterChanged(string value) => Show();

    partial void OnSlotSettingChanged(bool value) => Show();

    partial void OnDoubleUnderscoreChanged(bool value)
    {
        Save();
        Show();
    }

    partial void OnSelectedFormatChanged(SettingsFormatOption value)
    {
        Save();
        Show();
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

    protected override void OnPaste(string text) => BaseJson = text;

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
        var style = DoubleUnderscore ? SettingsKeyStyle.DoubleUnderscore : SettingsKeyStyle.Colon;
        Entries = [.. SettingsFlattener.Filter(_all, Filter).Select(e => e with { Key = SettingsFlattener.KeyFor(e.Key, style) })];
        Output = Entries.Count == 0
            ? string.Empty
            : SettingsFlattener.Format(SettingsFlattener.Filter(_all, Filter), style, SelectedFormat.Format, SlotSetting);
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

        Host.Settings.Save(SettingsId, new AppSettingsToolSettings { DoubleUnderscore = DoubleUnderscore, Format = SelectedFormat.Format },
            AppSettingsJsonContext.Default.AppSettingsToolSettings);
    }
}
