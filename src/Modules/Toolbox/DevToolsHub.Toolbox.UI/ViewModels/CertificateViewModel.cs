using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed class CertificateCard(CertificateInfo info, DateTime now)
{
    public CertificateInfo Info { get; } = info;

    public string Title => Info.CommonName;

    public string Kind => (Info.IsCertificateAuthority, Info.IsSelfSigned) switch
    {
        (true, true) => "Root CA",
        (true, false) => "Intermediate CA",
        (false, true) => "Self-signed",
        _ => "End entity",
    } + (Info.HasPrivateKey ? " · with private key" : string.Empty);

    public string Status => Info.IsExpiredAt(now)
        ? $"Expired {Info.NotAfter.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"
        : Info.IsNotYetValidAt(now)
            ? $"Valid from {Info.NotBefore.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"
            : $"Valid, {(int)(Info.NotAfter - now).TotalDays} days left";

    public string StatusKind => Info.IsExpiredAt(now) ? "bad" : Info.IsNotYetValidAt(now) || (Info.NotAfter - now).TotalDays < 30 ? "warn" : "good";

    public bool IsGood => StatusKind == "good";

    public bool IsWarn => StatusKind == "warn";

    public bool IsBad => StatusKind == "bad";
}

public sealed partial class CertificateViewModel(IToolHost host, TimeProvider? clock = null) : SmallToolViewModel(host), IAcceptsFiles
{
    public const long MaxFileBytes = 1024 * 1024;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private byte[]? _fileBytes;

    [ObservableProperty]
    private string _pemText = string.Empty;

    [ObservableProperty]
    private string _password = string.Empty;

    [ObservableProperty]
    private bool _needsPassword;

    [ObservableProperty]
    private string? _fileName;

    [ObservableProperty]
    private IReadOnlyList<CertificateCard> _certificates = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool HasError => Error is not null;

    public bool IsEmpty => Certificates.Count == 0;

    partial void OnCertificatesChanged(IReadOnlyList<CertificateCard> value) => OnPropertyChanged(nameof(IsEmpty));

    partial void OnPemTextChanged(string value)
    {
        if (value.Length == 0 && _fileBytes is not null)
        {
            return;
        }

        _fileBytes = null;
        FileName = null;
        NeedsPassword = false;
        Show(value.Length == 0 ? new([], null) : CertificateReader.ReadPem(value));
    }

    partial void OnPasswordChanged(string value)
    {
        if (_fileBytes is not null)
        {
            Show(CertificateReader.Read(_fileBytes, value));
        }
    }

    [RelayCommand]
    private async Task OpenFileAsync()
    {
        var path = await Host.Dialogs.OpenFileAsync("Open a certificate",
            [new FileFilter("Certificates", ["*.pem", "*.crt", "*.cer", "*.der", "*.pfx", "*.p12"]), new FileFilter("All files", ["*"])]).ConfigureAwait(true);
        if (path is not null)
        {
            await LoadFileAsync(path).ConfigureAwait(true);
        }
    }

    public Task OpenFilesAsync(IReadOnlyList<string> paths) => paths.Count > 0 ? LoadFileAsync(paths[0]) : Task.CompletedTask;

    public async Task LoadFileAsync(string path)
    {
        try
        {
            if (new FileInfo(path).Length > MaxFileBytes)
            {
                Error = "That file is too big to be a certificate.";
                return;
            }

            var bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(true);
            PemText = string.Empty;
            _fileBytes = bytes;
            FileName = Path.GetFileName(path);
            Password = string.Empty;
            var result = CertificateReader.Read(bytes);
            NeedsPassword = result.NeedsPassword;
            Show(result);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = "Couldn't read the file: " + ex.Message;
        }
    }

    protected override string? Example => ToolExamples.CertificatePem();

    protected override void OnPaste(string text) => PemText = text;

    private void Show(CertificateReadResult result)
    {
        Error = result.Error;
        NeedsPassword |= result.NeedsPassword;
        var now = _clock.GetLocalNow().DateTime;
        Certificates = [.. result.Certificates.Select(c => new CertificateCard(c, now))];
    }
}
