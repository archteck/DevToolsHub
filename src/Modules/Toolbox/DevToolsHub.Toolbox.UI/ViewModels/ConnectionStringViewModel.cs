using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed record ConnectionPartRow(string Name, string Shown, string? Note, bool IsKnown);

public sealed record ConnectionOutput(string Title, string Text);

public sealed partial class ConnectionStringViewModel(IToolHost host) : SmallToolViewModel(host), IDisposable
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

    private CancellationTokenSource? _test;

    [ObservableProperty]
    private string _timeoutSeconds = SqlConnectionTester.DefaultTimeoutSeconds.ToString(CultureInfo.InvariantCulture);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotTesting))]
    [NotifyCanExecuteChangedFor(nameof(TestCommand))]
    private bool _isTesting;

    public bool IsNotTesting => !IsTesting;

    /// <summary>The last connection test; null until one ran (or after the connection string changed).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTestResult), nameof(TestSucceeded), nameof(TestFailed), nameof(TestTitle), nameof(TestFacts), nameof(TestHint), nameof(HasTestHint))]
    private SqlTestResult? _testResult;

    public bool HasTestResult => TestResult is not null;

    public bool TestSucceeded => TestResult?.Success == true;

    public bool TestFailed => TestResult is { Success: false };

    public string TestTitle => TestResult switch
    {
        null => string.Empty,
        { Success: true } => "Connected",
        { ErrorNumber: { } n } => string.Create(CultureInfo.InvariantCulture, $"Failed (error {n}) after {TestResult.Elapsed.TotalSeconds:0.0} s: {TestResult.Error}"),
        _ => $"Failed: {TestResult.Error}",
    };

    public IReadOnlyList<SqlFact> TestFacts => TestResult?.Facts ?? [];

    public string? TestHint => TestResult?.Hint;

    public bool HasTestHint => !string.IsNullOrEmpty(TestHint);

    private bool CanTest() => !IsTesting && _info.Success && _info.Parts.Count > 0;

    /// <summary>Opens a connection with Microsoft.Data.SqlClient and shows where it landed, or why it failed.</summary>
    [RelayCommand(CanExecute = nameof(CanTest))]
    private async Task TestAsync()
    {
        var timeout = int.TryParse(TimeoutSeconds, NumberStyles.None, CultureInfo.InvariantCulture, out var t) && t > 0 ? t : SqlConnectionTester.DefaultTimeoutSeconds;
        using var cancel = new CancellationTokenSource();
        _test = cancel;
        IsTesting = true;
        TestResult = null;
        try
        {
            TestResult = await Task.Run(() => SqlConnectionTester.TestAsync(_info.Normalized, timeout, cancel.Token)).ConfigureAwait(true);
        }
        finally
        {
            _test = null;
            IsTesting = false;
        }
    }

    [RelayCommand]
    private void StopTest() => _test?.Cancel();

    /// <summary>The tool was closed: a test still waiting for the server stops.</summary>
    public void Dispose() => _test?.Cancel();

    partial void OnInputChanged(string value)
    {
        TestResult = null;
        Update();
        TestCommand.NotifyCanExecuteChanged();
    }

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
