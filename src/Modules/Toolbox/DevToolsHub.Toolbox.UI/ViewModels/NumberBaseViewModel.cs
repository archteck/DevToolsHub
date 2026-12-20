using CommunityToolkit.Mvvm.ComponentModel;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed record BaseOption(int Base, string Name);

public sealed partial class NumberBaseViewModel(IToolHost host) : SmallToolViewModel(host)
{
    public IReadOnlyList<BaseOption> Bases { get; } =
        [new(0, "Guess from 0x / 0b / 0o"), new(10, "Decimal"), new(16, "Hexadecimal"), new(2, "Binary"), new(8, "Octal")];

    [ObservableProperty]
    private string _input = string.Empty;

    [ObservableProperty]
    private BaseOption? _selectedBase;

    [ObservableProperty]
    private NumberViews _views = NumberBases.Convert(string.Empty);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool HasError => Error is not null;

    partial void OnInputChanged(string value) => Run();

    partial void OnSelectedBaseChanged(BaseOption? value) => Run();

    protected override string? Example => ToolExamples.NumberInput;

    protected override void OnPaste(string text) => Input = text.Trim();

    private void Run()
    {
        Views = NumberBases.Convert(Input, SelectedBase?.Base ?? 0);
        Error = Views.Error;
    }
}
