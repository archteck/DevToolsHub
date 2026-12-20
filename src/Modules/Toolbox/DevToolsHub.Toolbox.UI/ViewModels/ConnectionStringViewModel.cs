using CommunityToolkit.Mvvm.ComponentModel;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed record ConnectionPartRow(string Name, string Shown, string? Note, bool IsKnown);

public sealed record ConnectionOutput(string Title, string Text);

public sealed partial class ConnectionStringViewModel(IToolHost host) : SmallToolViewModel(host)
{
    private ConnectionStringInfo _info = SqlConnectionString.Parse(null);

    [ObservableProperty]
    private string _input = string.Empty;

    [ObservableProperty]
    private string _name = "Default";

    [ObservableProperty]
    private bool _showPassword;

    [ObservableProperty]
    private IReadOnlyList<ConnectionPartRow> _parts = [];

    [ObservableProperty]
    private IReadOnlyList<string> _warnings = [];

    [ObservableProperty]
    private IReadOnlyList<ConnectionOutput> _outputs = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool HasError => Error is not null;

    public bool IsEmpty => Parts.Count == 0;

    partial void OnInputChanged(string value) => Update();

    partial void OnNameChanged(string value) => Update();

    partial void OnShowPasswordChanged(bool value) => Update();

    partial void OnPartsChanged(IReadOnlyList<ConnectionPartRow> value) => OnPropertyChanged(nameof(IsEmpty));

    protected override string? Example => ToolExamples.SqlConnectionString;

    protected override void OnPaste(string text) => Input = text;

    private void Update()
    {
        _info = SqlConnectionString.Parse(Input);
        Error = _info.Error;
        Parts = [.. _info.Parts.Select(p => new ConnectionPartRow(p.Name, p.IsSecret && !ShowPassword && p.Value.Length > 0 ? "••••••" : p.Value, p.Note, p.IsKnown))];
        Warnings = _info.Warnings;
        if (!_info.Success || _info.Parts.Count == 0)
        {
            Outputs = [];
            return;
        }

        var name = string.IsNullOrWhiteSpace(Name) ? "Default" : Name.Trim();
        var cs = _info.Normalized;
        Outputs =
        [
            new("Clean connection string", cs),
            new("appsettings.json", SqlConnectionString.ToAppSettingsJson(name, cs)),
            new("Environment variable / App Service (Linux)", $"ConnectionStrings__{name}={cs}"),
            new("Azure DevOps variable name (File Transform); the value is the clean string above", $"ConnectionStrings.{name}"),
            new("web.config", SqlConnectionString.ToWebConfig(name, cs)),
        ];
    }
}
