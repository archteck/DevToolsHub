using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed partial class CompressionViewModel(IToolHost host) : SmallToolViewModel(host)
{
    public IReadOnlyList<CompressionFormat> Formats { get; } = Enum.GetValues<CompressionFormat>();

    [ObservableProperty]
    private string _text = string.Empty;

    [ObservableProperty]
    private string _compressed = string.Empty;

    [ObservableProperty]
    private CompressionFormat _format = CompressionFormat.GZip;

    [ObservableProperty]
    private string _summary = "Type text to compress it, or paste compressed Base64 on the right to read it.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    private bool _busy;

    public bool HasError => Error is not null;

    partial void OnTextChanged(string value)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        Compressed = value.Length == 0 ? string.Empty : Compression.Compress(value, Format).Text;
        Error = null;
        Describe();
        _busy = false;
    }

    partial void OnFormatChanged(CompressionFormat value) => OnTextChanged(Text);

    partial void OnCompressedChanged(string value)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        if (string.IsNullOrWhiteSpace(value))
        {
            Text = string.Empty;
            Error = null;
        }
        else
        {
            var (result, found, _) = Compression.Decompress(value);
            Error = result.Error;
            if (result.Success)
            {
                Text = result.Text;
                if (found is { } f)
                {
                    Format = f;
                }
            }
        }

        Describe();
        _busy = false;
    }

    [RelayCommand]
    private async Task PasteCompressedAsync()
    {
        if (await Host.Clipboard.GetTextAsync().ConfigureAwait(true) is { Length: > 0 } text)
        {
            Compressed = text.Trim();
        }
    }

    protected override string? Example => ToolExamples.TextToCompress;

    protected override void OnPaste(string text) => Text = text;

    private void Describe()
    {
        var plain = System.Text.Encoding.UTF8.GetByteCount(Text);
        var packed = Compressed.Length == 0 ? 0 : Compressed.Length * 3 / 4;
        Summary = plain == 0 ? "Type text to compress it, or paste compressed Base64 on the right to read it."
            : $"{plain:N0} bytes of text, {packed:N0} bytes {Format} ({Compressed.Length:N0} characters of Base64)";
    }
}
