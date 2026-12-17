using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed partial class Base64FileViewModel(IToolHost host) : ObservableObject, IDisposable, IAcceptsText, IAcceptsFiles
{
    /// <summary>Bigger files make Base64 text that no text box can show or a clipboard hold comfortably.</summary>
    public const long MaxFileBytes = 64L * 1024 * 1024;

    /// <summary>Longer Base64 is not put in the text box (it gets slow); copy and save still work.</summary>
    public const int MaxDisplayedChars = 2_000_000;

    private byte[]? _fileBytes;
    private string _encoded = string.Empty;
    private byte[]? _decodedBytes;

    // ---------------------------------------------------------------- file → Base64
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasFile))]
    private string? _fileName;

    [ObservableProperty]
    private string _fileInfo = "Drop a file here, or choose one.";

    [ObservableProperty]
    private string _encodedText = string.Empty;

    [ObservableProperty]
    private bool _isEncodedTooLarge;

    [ObservableProperty]
    private bool _asDataUri;

    [ObservableProperty]
    private bool _urlSafe;

    [ObservableProperty]
    private bool _lineBreaks;

    [ObservableProperty]
    private string _mimeType = FileTypes.Binary.MimeType;

    public bool HasFile => FileName is not null;

    // ---------------------------------------------------------------- Base64 → file
    [ObservableProperty]
    private string _decodeInput = string.Empty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasDecodeError))]
    private string? _decodeError;

    [ObservableProperty]
    private string _decodeInfo = "Paste Base64 or a data URI.";

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanSaveDecoded))]
    private FileTypeInfo? _decodedType;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasPreview))]
    private Bitmap? _preview;

    public bool HasDecodeError => DecodeError is not null;

    public bool CanSaveDecoded => DecodedType is not null;

    public bool HasPreview => Preview is not null;

    /// <summary>0 = File → Base64, 1 = Base64 → File.</summary>
    [ObservableProperty]
    private int _page;

    public void ReceiveText(string text)
    {
        DecodeInput = text.Trim();
        Page = 1;
    }

    public Task OpenFilesAsync(IReadOnlyList<string> paths)
    {
        Page = 0;
        return paths.Count > 0 ? LoadFileAsync(paths[0]) : Task.CompletedTask;
    }

    public async Task LoadFileAsync(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                host.Notifier.ShowError($"File not found: {path}");
                return;
            }

            if (info.Length > MaxFileBytes)
            {
                host.Notifier.ShowError($"{info.Name} is {Sizes.Format(info.Length)}; the limit is {Sizes.Format(MaxFileBytes)}.");
                return;
            }

            _fileBytes = await File.ReadAllBytesAsync(path).ConfigureAwait(true);
            var type = FileTypes.FromExtension(path);
            if (type == FileTypes.Binary)
            {
                type = FileTypes.Detect(_fileBytes);
            }

            MimeType = type.MimeType;
            FileName = info.Name;
            Encode();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            host.Notifier.ShowError($"Couldn't read the file: {ex.Message}");
        }
    }

    partial void OnAsDataUriChanged(bool value) => Encode();

    partial void OnUrlSafeChanged(bool value) => Encode();

    partial void OnLineBreaksChanged(bool value) => Encode();

    partial void OnMimeTypeChanged(string value) => Encode();

    private void Encode()
    {
        if (_fileBytes is null)
        {
            return;
        }

        _encoded = AsDataUri
            ? Base64Codec.EncodeDataUri(_fileBytes, string.IsNullOrWhiteSpace(MimeType) ? FileTypes.Binary.MimeType : MimeType.Trim())
            : Base64Codec.Encode(_fileBytes, UrlSafe ? Base64Variant.UrlSafe : Base64Variant.Standard, LineBreaks && !UrlSafe);
        IsEncodedTooLarge = _encoded.Length > MaxDisplayedChars;
        EncodedText = IsEncodedTooLarge ? string.Empty : _encoded;
        FileInfo = $"{FileName} · {Sizes.Format(_fileBytes.LongLength)} → {_encoded.Length:N0} characters";
    }

    [RelayCommand]
    private async Task ChooseFileAsync()
    {
        var path = await host.Dialogs.OpenFileAsync("Choose a file to encode").ConfigureAwait(true);
        if (path is not null)
        {
            await LoadFileAsync(path).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task CopyEncodedAsync()
    {
        if (_encoded.Length == 0)
        {
            return;
        }

        await host.Clipboard.SetTextAsync(_encoded).ConfigureAwait(true);
        host.Notifier.ShowInfo($"Copied {_encoded.Length:N0} characters.");
    }

    [RelayCommand]
    private async Task SaveEncodedAsync()
    {
        if (_encoded.Length == 0)
        {
            return;
        }

        var path = await host.Dialogs.SaveFileAsync("Save the Base64 text", $"{FileName}.b64.txt",
            [new FileFilter("Text", ["*.txt"])]).ConfigureAwait(true);
        if (path is null)
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(path, _encoded).ConfigureAwait(true);
            host.Notifier.ShowInfo($"Saved to {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            host.Notifier.ShowError($"Couldn't save: {ex.Message}");
        }
    }

    partial void OnDecodeInputChanged(string value) => Decode();

    private void Decode()
    {
        var old = Preview;
        Preview = null;
        old?.Dispose();
        _decodedBytes = null;
        DecodedType = null;
        if (string.IsNullOrWhiteSpace(DecodeInput))
        {
            DecodeError = null;
            DecodeInfo = "Paste Base64 or a data URI.";
            return;
        }

        var result = Base64Codec.Decode(DecodeInput);
        if (!result.Success)
        {
            DecodeError = result.Error;
            DecodeInfo = string.Empty;
            return;
        }

        DecodeError = null;
        _decodedBytes = result.Bytes!;
        var detected = FileTypes.Detect(_decodedBytes);
        if (detected == FileTypes.Binary && result.DataUriMimeType is { } mime)
        {
            detected = detected with { MimeType = mime };
        }

        DecodedType = detected;
        DecodeInfo = $"{Sizes.Format(_decodedBytes.LongLength)} · {detected.Description} ({detected.MimeType})";
        if (detected.IsImage && detected.Extension != ".svg")
        {
            Preview = TryLoadBitmap(_decodedBytes);
        }
    }

    private static Bitmap? TryLoadBitmap(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            return new Bitmap(stream);
        }
#pragma warning disable CA1031 // A preview that can't be decoded is just not shown
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    [RelayCommand]
    private async Task PasteAsync()
    {
        var text = await host.Clipboard.GetTextAsync().ConfigureAwait(true);
        if (!string.IsNullOrEmpty(text))
        {
            DecodeInput = text;
        }
    }

    [RelayCommand]
    private void ClearDecode() => DecodeInput = string.Empty;

    [RelayCommand]
    private async Task SaveDecodedAsync()
    {
        if (_decodedBytes is null || DecodedType is null)
        {
            return;
        }

        var extension = DecodedType.Extension;
        var path = await host.Dialogs.SaveFileAsync("Save the decoded file", $"decoded{extension}",
            [new FileFilter(DecodedType.Description, [$"*{extension}"]), new FileFilter("All files", ["*"])]).ConfigureAwait(true);
        if (path is null)
        {
            return;
        }

        try
        {
            await File.WriteAllBytesAsync(path, _decodedBytes).ConfigureAwait(true);
            host.Notifier.ShowInfo($"Saved {Sizes.Format(_decodedBytes.LongLength)} to {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            host.Notifier.ShowError($"Couldn't save: {ex.Message}");
        }
    }

    public void Dispose() => Preview?.Dispose();
}
