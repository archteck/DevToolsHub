using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed record GuidFormatOption(string Format, string Example);

public sealed partial class GuidViewModel : SmallToolViewModel
{
    public const int MaxCount = 1000;

    public GuidViewModel(IToolHost host)
        : base(host)
    {
        _selectedFormat = Formats[0];
        Generate();
    }

    public IReadOnlyList<GuidFormatOption> Formats { get; } =
    [
        new("D", "xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx"),
        new("N", "32 digits, no hyphens"),
        new("B", "{xxxxxxxx-...}"),
        new("P", "(xxxxxxxx-...)"),
        new("X", "{0x...,0x...,{0x...}} (C#)"),
    ];

    public ObservableCollection<string> Guids { get; } = [];

    [ObservableProperty]
    private decimal _count = 5;

    [ObservableProperty]
    private bool _timeOrdered;

    [ObservableProperty]
    private bool _uppercase;

    [ObservableProperty]
    private GuidFormatOption _selectedFormat;

    [ObservableProperty]
    private string _inspectText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInspection))]
    private IReadOnlyList<TimestampView> _inspection = [];

    [ObservableProperty]
    private string? _inspectError;

    public bool HasInspection => Inspection.Count > 0;

    partial void OnTimeOrderedChanged(bool value) => Generate();

    partial void OnUppercaseChanged(bool value) => Generate();

    partial void OnSelectedFormatChanged(GuidFormatOption value) => Generate();

    partial void OnCountChanged(decimal value) => Generate();

    partial void OnInspectTextChanged(string value)
    {
        var info = GuidTool.Inspect(value);
        InspectError = info is null && !string.IsNullOrWhiteSpace(value) ? "Not a GUID." : null;
        if (info is null)
        {
            Inspection = [];
            return;
        }

        var rows = new List<TimestampView>
        {
            new("Version", info.VersionText),
            new("Variant", info.Variant),
            new("Standard form", info.Value.ToString("D", CultureInfo.InvariantCulture)),
            new("Bytes (.NET order)", System.Convert.ToHexStringLower(info.Value.ToByteArray())),
        };
        if (info.Timestamp is { } created)
        {
            rows.Add(new("Created", created.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture)));
        }

        Inspection = rows;
    }

    [RelayCommand]
    private void Generate()
    {
        Guids.Clear();
        var count = Math.Clamp((int)Count, 1, MaxCount);
        foreach (var guid in GuidTool.Generate(count, TimeOrdered ? GuidVersion.TimeOrdered : GuidVersion.Random, SelectedFormat.Format, Uppercase))
        {
            Guids.Add(guid);
        }
    }

    [RelayCommand]
    private Task CopyAllAsync() => CopyCommand.ExecuteAsync(string.Join(Environment.NewLine, Guids));

    protected override string? Example => ToolExamples.GuidText;

    protected override void OnPaste(string text) => InspectText = text.Trim();
}
