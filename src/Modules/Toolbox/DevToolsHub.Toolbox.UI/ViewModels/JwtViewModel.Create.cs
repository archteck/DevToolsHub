using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

/// <summary>The page that signs a test token.</summary>
public sealed partial class JwtViewModel
{
    private const string FirstClaims = """
        {
          "iss": "https://localhost:5001",
          "aud": "my-api",
          "sub": "1",
          "name": "Test User",
          "role": ["admin"]
        }
        """;

    private JwtKey? _signingKey;

    public IReadOnlyList<string> Algorithms { get; } = JwtSigner.Algorithms;

    public IReadOnlyList<JwtLifetime> Lifetimes { get; } = JwtLifetime.All;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesSecret), nameof(SigningKeyLabel))]
    private string _algorithm = "HS256";

    [ObservableProperty]
    private string _signingKeyText = string.Empty;

    [ObservableProperty]
    private bool _showSigningKey;

    [ObservableProperty]
    private bool _secretIsBase64;

    [ObservableProperty]
    private string _keyId = string.Empty;

    [ObservableProperty]
    private JwtLifetime _lifetime = JwtLifetime.All[1];

    [ObservableProperty]
    private string _claims = FirstClaims;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCreated), nameof(NeedsKey))]
    private string _createdToken = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCreateError), nameof(NeedsKey))]
    private string? _createError;

    /// <summary>A key that signs, but that an API may refuse.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasKeyWarning))]
    private string? _keyWarning;

    [ObservableProperty]
    private bool _hasPublicKey;

    public bool UsesSecret => JwtSigner.KindOf(Algorithm) == JwtKeyKind.Secret;

    public string SigningKeyLabel => UsesSecret ? "SECRET" : "PRIVATE KEY";

    public bool HasCreated => CreatedToken.Length > 0;

    public bool NeedsKey => !HasCreated && !HasCreateError;

    public bool HasCreateError => CreateError is not null;

    public bool HasKeyWarning => KeyWarning is not null;

    partial void OnAlgorithmChanged(string value) => Create();

    partial void OnSigningKeyTextChanged(string value) => Create();

    partial void OnSecretIsBase64Changed(bool value) => Create();

    partial void OnKeyIdChanged(string value) => Create();

    partial void OnLifetimeChanged(JwtLifetime value) => Create();

    partial void OnClaimsChanged(string value) => Create();

    private void Create()
    {
        var (key, error) = JwtKey.ReadForSigning(SigningKeyText, SecretIsBase64);
        _signingKey = key;
        HasPublicKey = key is { Kind: not JwtKeyKind.Secret };
        var result = key is null ? new TextResult(string.Empty, error)
            : JwtSigner.Create(Claims, Algorithm, key, Lifetime.Length, _clock.GetUtcNow(), KeyId);
        CreatedToken = result.Text;
        CreateError = result.Error;
        KeyWarning = key is not null && result.Success ? JwtSigner.Weakness(key, Algorithm) : null;
    }

    [RelayCommand]
    private void NewKey()
    {
        // The new secret is Base64: whether it is read as text or as bytes has to be the same here and in the API.
        SigningKeyText = JwtSigner.NewKey(Algorithm);
    }

    [RelayCommand]
    private async Task CopySigningKeyAsync()
    {
        if (SigningKeyText.Length > 0)
        {
            await Host.Clipboard.SetTextAsync(SigningKeyText).ConfigureAwait(true);
            Host.Notifier.ShowInfo(UsesSecret ? "Secret copied." : "Private key copied.");
        }
    }

    [RelayCommand]
    private async Task CopyPublicKeyAsync()
    {
        if (_signingKey is { } key && JwtSigner.PublicKeyPem(key) is { } pem)
        {
            await Host.Clipboard.SetTextAsync(pem).ConfigureAwait(true);
            Host.Notifier.ShowInfo("Public key copied, for the API that checks the tokens.");
        }
    }

    [RelayCommand]
    private Task CopyCreatedAsync() => CopyFreshAsync(string.Empty, "Token copied.");

    [RelayCommand]
    private Task CopyHeaderAsync() => CopyFreshAsync("Authorization: Bearer ", "Header copied: paste it under the request of an .http file.");

    /// <summary>Signs again first: the time counts from the copy, not from the last key pressed.</summary>
    private async Task CopyFreshAsync(string before, string said)
    {
        Create();
        if (HasCreated)
        {
            await Host.Clipboard.SetTextAsync(before + CreatedToken).ConfigureAwait(true);
            Host.Notifier.ShowInfo(said);
        }
    }

    /// <summary>Takes the claims of the token that was read, to change them and sign it again with a key of yours.</summary>
    [RelayCommand]
    private void EditClaims()
    {
        if (Decoded is not { } token)
        {
            return;
        }

        Claims = token.PayloadJson;
        KeyId = token.KeyId ?? string.Empty;
        if (JwtSigner.KindOf(token.Algorithm) is not null)
        {
            Algorithm = token.Algorithm;
        }

        Page = 1;
    }

    /// <summary>Shows the new token on the other page, checked with the same key.</summary>
    [RelayCommand]
    private void ReadCreated()
    {
        if (HasCreated)
        {
            CheckKey = SigningKeyText;
            Token = CreatedToken;
            Page = 0;
        }
    }

    private void LoadCreateExample()
    {
        Algorithm = "HS256";
        SecretIsBase64 = false;
        KeyId = string.Empty;
        Lifetime = JwtLifetime.All[1];
        Claims = FirstClaims;
        SigningKeyText = ToolExamples.JwtSecret;
    }
}
