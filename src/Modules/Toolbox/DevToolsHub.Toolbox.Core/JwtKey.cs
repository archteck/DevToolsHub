using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DevToolsHub.Toolbox.Core;

public enum JwtKeyKind
{
    /// <summary>A shared secret: the same key signs and checks (HS256...).</summary>
    Secret,
    Rsa,
    Ec,
}

/// <summary>
/// A key that signs tokens or checks their signature: a shared secret, a PEM key or certificate, or a JSON Web Key.
/// It only lives in memory, and its text is never part of an error.
/// </summary>
public sealed class JwtKey
{
    private JwtKey(JwtKeyKind kind, string form)
    {
        Kind = kind;
        Form = form;
    }

    public JwtKeyKind Kind { get; }

    /// <summary>What was pasted: "secret", "PEM certificate", "JWK"...</summary>
    public string Form { get; }

    /// <summary>The key's id (<c>kid</c>), when it comes with one.</summary>
    public string? Id { get; private init; }

    /// <summary>True when the key can sign, not only check.</summary>
    public bool CanSign { get; private init; }

    internal byte[] Secret { get; private init; } = [];

    internal RSAParameters Rsa { get; private init; }

    internal ECParameters Ec { get; private init; }

    /// <summary>Reads the keys in a text: more than one for a key set (JWKS), and for a secret that may also be Base64.</summary>
    public static (IReadOnlyList<JwtKey> Keys, string? Error) Read(string? text)
    {
        // A line break at the end comes with the copy; a space may be part of the secret.
        var key = (text ?? string.Empty).Trim('\r', '\n');
        if (key.Length == 0)
        {
            return ([], null);
        }

        var trimmed = key.Trim();
        try
        {
            if (trimmed.StartsWith("-----BEGIN ", StringComparison.Ordinal))
            {
                return ReadPem(trimmed);
            }

            if (trimmed.StartsWith('{') && ReadJson(trimmed) is { } json)
            {
                return json;
            }
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException or FormatException or PlatformNotSupportedException)
        {
            return ([], "The key can't be read: it is damaged, or of a kind this computer doesn't know.");
        }

        var secrets = new List<JwtKey> { FromSecret(Encoding.UTF8.GetBytes(key), "secret") };
        if (Base64Codec.Decode(trimmed) is { Success: true, Bytes.Length: > 0 } bytes)
        {
            secrets.Add(FromSecret(bytes.Bytes, "secret read as Base64"));
        }

        return (secrets, null);
    }

    /// <summary>The key to sign with; a secret is its text, or its bytes when it is Base64.</summary>
    public static (JwtKey? Key, string? Error) ReadForSigning(string? text, bool isBase64)
    {
        var (keys, error) = Read(text);
        if (error is not null || keys.Count == 0)
        {
            return (null, error);
        }

        if (keys[0].Kind != JwtKeyKind.Secret || keys[0].Form == "JWK")
        {
            return keys.FirstOrDefault(k => k.CanSign) is { } signs
                ? (signs, null)
                : (null, $"This is a public key ({keys[0].Form}): it checks signatures. Signing needs the private key.");
        }

        return !isBase64 ? (keys[0], null)
            : keys.Count > 1 ? (keys[1], null)
            : (null, "The secret isn't Base64.");
    }

    private static JwtKey FromSecret(byte[] secret, string form, string? id = null) => new(JwtKeyKind.Secret, form) { Secret = secret, CanSign = true, Id = id };

    private static JwtKey FromRsa(RSA rsa, string form, bool isPrivate) => new(JwtKeyKind.Rsa, form) { Rsa = rsa.ExportParameters(isPrivate), CanSign = isPrivate };

    private static JwtKey FromEc(ECDsa ec, string form, bool isPrivate) => new(JwtKeyKind.Ec, form) { Ec = ec.ExportParameters(isPrivate), CanSign = isPrivate };

    private static (IReadOnlyList<JwtKey> Keys, string? Error) ReadPem(string pem)
    {
        if (pem.Contains("ENCRYPTED", StringComparison.Ordinal))
        {
            return ([], "The private key has a password. Paste it without one, or the public key to check a signature.");
        }

        if (!pem.Contains("KEY-----", StringComparison.Ordinal))
        {
            if (!pem.Contains("-----BEGIN CERTIFICATE-----", StringComparison.Ordinal))
            {
                return ([], "This PEM text has no key and no certificate.");
            }

            using var certificate = X509Certificate2.CreateFromPem(pem);
            using var certificateRsa = certificate.GetRSAPublicKey();
            using var certificateEc = certificate.GetECDsaPublicKey();
            return certificateRsa is not null ? ([FromRsa(certificateRsa, "PEM certificate", false)], null)
                : certificateEc is not null ? ([FromEc(certificateEc, "PEM certificate", false)], null)
                : ([], "The key of the certificate is neither RSA nor EC.");
        }

        var isPrivate = pem.Contains("PRIVATE KEY-----", StringComparison.Ordinal);
        var form = isPrivate ? "PEM private key" : "PEM public key";
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(pem);
            return ([FromRsa(rsa, form, isPrivate)], null);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            // Not RSA: PUBLIC KEY and PRIVATE KEY don't say which kind they hold.
        }

        using var ec = ECDsa.Create();
        ec.ImportFromPem(pem);
        return ([FromEc(ec, form, isPrivate)], null);
    }

    /// <summary>A JWK or a set of them; null when the JSON is neither, so it is taken as a secret.</summary>
    private static (IReadOnlyList<JwtKey> Keys, string? Error)? ReadJson(string text)
    {
        JsonObject? json;
        try
        {
            json = JsonNode.Parse(text) as JsonObject;
            if (json is null || (!json.ContainsKey("kty") && !json.ContainsKey("keys")))
            {
                return null;
            }
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            return null;
        }

        if (json["keys"] is not JsonArray set)
        {
            return ReadJwk(json) is { } one ? ([one], null) : ([], "This JWK is neither RSA, EC nor a secret (oct).");
        }

        var keys = new List<JwtKey>();
        foreach (var item in set.OfType<JsonObject>())
        {
            try
            {
                if (ReadJwk(item) is { } key)
                {
                    keys.Add(key);
                }
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException or FormatException)
            {
                // One bad key of a set doesn't hide the others.
            }
        }

        return keys.Count > 0 ? (keys, null) : ([], "The key set has no RSA, EC or secret key.");
    }

    private static JwtKey? ReadJwk(JsonObject jwk)
    {
        var id = Text(jwk, "kid");
        switch (Text(jwk, "kty"))
        {
            case "oct":
                return FromSecret(Required(jwk, "k"), "JWK", id);

            case "RSA":
            {
                byte[] modulus = [.. Required(jwk, "n").SkipWhile(b => b == 0)];
                var parameters = new RSAParameters { Modulus = modulus, Exponent = Required(jwk, "e") };
                var isPrivate = jwk.ContainsKey("d") && jwk.ContainsKey("p");
                if (isPrivate)
                {
                    // .NET wants every number padded to the size of the key.
                    var half = (modulus.Length + 1) / 2;
                    parameters.D = Pad(Required(jwk, "d"), modulus.Length);
                    parameters.P = Pad(Required(jwk, "p"), half);
                    parameters.Q = Pad(Required(jwk, "q"), half);
                    parameters.DP = Pad(Required(jwk, "dp"), half);
                    parameters.DQ = Pad(Required(jwk, "dq"), half);
                    parameters.InverseQ = Pad(Required(jwk, "qi"), half);
                }

                using var rsa = RSA.Create(parameters);
                return new(JwtKeyKind.Rsa, "JWK") { Rsa = parameters, CanSign = isPrivate, Id = id };
            }

            case "EC":
            {
                var curve = Text(jwk, "crv") switch
                {
                    "P-256" => (Curve: ECCurve.NamedCurves.nistP256, Size: 32),
                    "P-384" => (Curve: ECCurve.NamedCurves.nistP384, Size: 48),
                    "P-521" => (Curve: ECCurve.NamedCurves.nistP521, Size: 66),
                    _ => default,
                };
                if (curve.Size == 0)
                {
                    return null;
                }

                var parameters = new ECParameters
                {
                    Curve = curve.Curve,
                    Q = new ECPoint { X = Pad(Required(jwk, "x"), curve.Size), Y = Pad(Required(jwk, "y"), curve.Size) },
                    D = jwk.ContainsKey("d") ? Pad(Required(jwk, "d"), curve.Size) : null,
                };
                using var ec = ECDsa.Create(parameters);
                return new(JwtKeyKind.Ec, "JWK") { Ec = parameters, CanSign = parameters.D is not null, Id = id };
            }

            default:
                return null;
        }
    }

    private static string? Text(JsonObject jwk, string name) => jwk[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static byte[] Required(JsonObject jwk, string name) =>
        Text(jwk, name) is { Length: > 0 } text && Base64Codec.Decode(text) is { Success: true, Bytes.Length: > 0 } bytes
            ? bytes.Bytes
            : throw new FormatException("The JWK has no " + name + ".");

    private static byte[] Pad(byte[] number, int size) => number.Length >= size ? number : [.. new byte[size - number.Length], .. number];
}
