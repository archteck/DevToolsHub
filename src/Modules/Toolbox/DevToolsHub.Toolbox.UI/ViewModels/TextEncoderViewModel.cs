using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed record TextCodecOption(TextCodecKind Kind, string Name, string Example);

public sealed partial class TextEncoderViewModel : SmallToolViewModel
{
    public TextEncoderViewModel(IToolHost host)
        : base(host)
    {
        _selectedCodec = Codecs[0];
    }

    public IReadOnlyList<TextCodecOption> Codecs { get; } =
    [
        new(TextCodecKind.Base64, "Base64", "SGVsbG8="),
        new(TextCodecKind.Base64Url, "Base64URL", "no + / or ="),
        new(TextCodecKind.Url, "URL", "a%20b%26c"),
        new(TextCodecKind.Html, "HTML", "&lt;b&gt;"),
        new(TextCodecKind.Hex, "Hex (UTF-8)", "48656c6c6f"),
        new(TextCodecKind.Unicode, "Unicode escapes", "\\u00e9"),
    ];

    [ObservableProperty]
    private TextCodecOption _selectedCodec;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InputLabel), nameof(OutputLabel))]
    private bool _decode;

    [ObservableProperty]
    private string _input = string.Empty;

    [ObservableProperty]
    private string _output = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool HasError => Error is not null;

    public string InputLabel => Decode ? SelectedCodec.Name.ToUpperInvariant() : "TEXT";

    public string OutputLabel => Decode ? "TEXT" : SelectedCodec.Name.ToUpperInvariant();

    partial void OnSelectedCodecChanged(TextCodecOption value)
    {
        OnPropertyChanged(nameof(InputLabel));
        OnPropertyChanged(nameof(OutputLabel));
        Convert();
    }

    partial void OnDecodeChanged(bool value) => Convert();

    partial void OnInputChanged(string value) => Convert();

    /// <summary>Takes the result as the new input and turns the direction round.</summary>
    [RelayCommand]
    private void Swap()
    {
        var output = Output;
        Decode = !Decode;
        Input = output;
    }

    [RelayCommand]
    private void Clear() => Input = string.Empty;

    protected override string? Example => ToolExamples.TextToEncode;

    protected override void OnPaste(string text) => Input = text;

    private void Convert()
    {
        if (string.IsNullOrEmpty(Input))
        {
            Output = string.Empty;
            Error = null;
            return;
        }

        var result = Decode ? TextCodec.Decode(SelectedCodec.Kind, Input) : TextCodec.Encode(SelectedCodec.Kind, Input);
        Output = result.Text;
        Error = result.Error;
    }
}
