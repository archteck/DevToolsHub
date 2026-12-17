using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed partial class MachineKeyViewModel : SmallToolViewModel
{
    public MachineKeyViewModel(IToolHost host)
        : base(host) => Generate();

    public IReadOnlyList<string> Validations { get; } = MachineKey.Validations;

    public IReadOnlyList<string> Decryptions { get; } = MachineKey.Decryptions;

    [ObservableProperty]
    private string _validation = "HMACSHA256";

    [ObservableProperty]
    private string _decryption = "AES";

    [ObservableProperty]
    private string _key = string.Empty;

    partial void OnValidationChanged(string value) => Generate();

    partial void OnDecryptionChanged(string value) => Generate();

    [RelayCommand]
    private void Generate() => Key = MachineKey.Generate(Validation, Decryption);

    protected override void OnPaste(string text)
    {
    }
}
