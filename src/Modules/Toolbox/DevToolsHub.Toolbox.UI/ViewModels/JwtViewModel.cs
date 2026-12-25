using CommunityToolkit.Mvvm.ComponentModel;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

/// <summary>
/// Reads a token, checks its signature with a key, and signs new ones. Tokens and keys are secrets: they are only in
/// memory while the tool is open, never in the settings or the log.
/// </summary>
public sealed partial class JwtViewModel(IToolHost host, TimeProvider? clock = null) : SmallToolViewModel(host), IDisposable
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    [ObservableProperty]
    private string _token = string.Empty;

    /// <summary>0 reads a token, 1 creates one.</summary>
    [ObservableProperty]
    private int _page;

    /// <summary>What the signature is checked with: a secret, a PEM key or certificate, or a JWK.</summary>
    [ObservableProperty]
    private string _checkKey = string.Empty;

    [ObservableProperty]
    private bool _showCheckKey;

    /// <summary>The signature in two words, for its pill; empty while there is no key.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSignature))]
    private string _signature = string.Empty;

    /// <summary>good, warn or bad: the colour of the signature's pill.</summary>
    [ObservableProperty]
    private string _signatureKind = "good";

    [ObservableProperty]
    private string _signatureDetail = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasToken), nameof(IsEmpty))]
    private JwtDecoded? _decoded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    [ObservableProperty]
    private string _status = string.Empty;

    /// <summary>good, warn or bad: the colour of the status pill.</summary>
    [ObservableProperty]
    private string _statusKind = "good";

    public bool HasSignature => Signature.Length > 0;

    public bool HasToken => Decoded is not null;

    public bool HasError => Error is not null;

    public bool IsEmpty => Decoded is null && Error is null;

    partial void OnTokenChanged(string value)
    {
        var result = JwtDecoder.Decode(value);
        Decoded = result.Token;
        Error = result.Error;
        OnPropertyChanged(nameof(IsEmpty));
        CheckSignature();
    }

    private void ShowStatus()
    {
        if (Decoded is not { } token)
        {
            Status = string.Empty;
            return;
        }

        var now = _clock.GetUtcNow();
        if (token.IsExpiredAt(now))
        {
            (Status, StatusKind) = ($"Expired {Timestamps.Relative(token.Expires!.Value - now)}", "bad");
        }
        else if (token.IsNotYetValidAt(now))
        {
            (Status, StatusKind) = ($"Not valid yet: starts {Timestamps.Relative(token.NotBefore!.Value - now)}", "warn");
        }
        else if (token.Expires is { } expires)
        {
            (Status, StatusKind) = SignatureKind == "good"
                ? ($"Valid, expires {Timestamps.Relative(expires - now)}", "good")
                : ($"Expires {Timestamps.Relative(expires - now)}", "warn");
        }
        else
        {
            (Status, StatusKind) = ("No expiry (exp)", "warn");
        }
    }

    partial void OnCheckKeyChanged(string value) => CheckSignature();

    private void CheckSignature()
    {
        var check = JwtSigner.Check(Token, CheckKey);
        SignatureDetail = check.Detail;
        (Signature, SignatureKind) = check.State switch
        {
            JwtSignatureState.Valid => ("Signature valid", "good"),
            JwtSignatureState.Invalid => ("Signature not valid", "bad"),
            JwtSignatureState.WrongKey => ("Not the right key", "warn"),
            _ => (string.Empty, "good"),
        };

        // A token with a wrong signature is never called valid, whatever its dates say.
        ShowStatus();
    }

    protected override bool HasCustomExample => true;

    /// <summary>A token with the secret that signed it, or claims to sign with a new one, by the page that shows.</summary>
    public override void LoadExample()
    {
        if (Page == 1)
        {
            LoadCreateExample();
            return;
        }

        CheckKey = ToolExamples.JwtSecret;
        Token = ToolExamples.Jwt(_clock.GetUtcNow());
    }

    protected override void OnPaste(string text)
    {
        Page = 0;
        Token = text.Trim();
    }

    /// <summary>The tool was closed: nothing keeps the tokens and keys.</summary>
    public void Dispose()
    {
        Token = CheckKey = SigningKeyText = CreatedToken = string.Empty;
        Claims = FirstClaims;
    }
}
