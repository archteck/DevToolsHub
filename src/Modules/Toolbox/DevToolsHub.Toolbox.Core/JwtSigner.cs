using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DevToolsHub.Toolbox.Core;

public enum JwtSignatureState
{
    /// <summary>There is no key to check it with.</summary>
    NotChecked,
    Valid,
    Invalid,

    /// <summary>The key doesn't fit the token, or can't be read: nothing is known about the signature.</summary>
    WrongKey,
}

public sealed record JwtSignatureCheck(JwtSignatureState State, string Detail);

/// <summary>How long a new token lasts; null dates leave the claims as they are written.</summary>
public sealed record JwtLifetime(string Name, TimeSpan? Length)
{
    public static IReadOnlyList<JwtLifetime> All { get; } =
    [
        new("15 minutes", TimeSpan.FromMinutes(15)),
        new("1 hour", TimeSpan.FromHours(1)),
        new("8 hours", TimeSpan.FromHours(8)),
        new("1 day", TimeSpan.FromDays(1)),
        new("30 days", TimeSpan.FromDays(30)),
        new("1 year", TimeSpan.FromDays(365)),
        new("Already expired", TimeSpan.FromHours(-1)),
        new("As in the claims", null),
    ];

    public override string ToString() => Name;
}

/// <summary>Checks the signature of a JWT and signs new ones, with what .NET has: no JWT package, nothing on the network.</summary>
public static class JwtSigner
{
    /// <summary>The algorithms of RFC 7518 that .NET signs with.</summary>
    public static IReadOnlyList<string> Algorithms { get; } =
        ["HS256", "HS384", "HS512", "RS256", "RS384", "RS512", "PS256", "PS384", "PS512", "ES256", "ES384", "ES512"];

    public static JwtKeyKind? KindOf(string algorithm) => !Algorithms.Contains(algorithm) ? null
        : algorithm[0] == 'H' ? JwtKeyKind.Secret
        : algorithm[0] == 'E' ? JwtKeyKind.Ec
        : JwtKeyKind.Rsa;

    // ---------------------------------------------------------------- checking

    public static JwtSignatureCheck Check(string? token, string? key)
    {
        var text = JwtDecoder.Clean(token);
        if (JwtDecoder.Decode(text).Token is not { } decoded)
        {
            return new(JwtSignatureState.NotChecked, string.Empty);
        }

        if (!decoded.HasSignature)
        {
            return new(JwtSignatureState.Invalid, "The token has no signature: anyone can write one like it.");
        }

        if (KindOf(decoded.Algorithm) is not { } kind)
        {
            return new(JwtSignatureState.NotChecked, $"{decoded.Algorithm} isn't one of the algorithms this tool checks (HS, RS, PS and ES).");
        }

        var (keys, error) = JwtKey.Read(key);
        if (error is not null)
        {
            return new(JwtSignatureState.WrongKey, error);
        }

        if (keys.Count == 0)
        {
            return new(JwtSignatureState.NotChecked, $"To check the signature, paste {KeyFor(kind)}.");
        }

        // The token never chooses how the key is used: a public key taken as an HS256 secret would accept forged tokens.
        var fitting = keys.Where(k => k.Kind == kind).ToList();
        if (fitting.Count == 0)
        {
            return new(JwtSignatureState.WrongKey, $"{decoded.Algorithm} needs {KeyFor(kind)}, and this is {Describe(keys[0])}.");
        }

        var lastDot = text.LastIndexOf('.');
        var signed = Encoding.ASCII.GetBytes(text[..lastDot]);
        var signature = Base64Codec.Decode(text[(lastDot + 1)..]);
        if (!signature.Success)
        {
            return new(JwtSignatureState.Invalid, "The signature isn't Base64URL: the token was cut or changed.");
        }

        string? misfit = null;
        foreach (var candidate in fitting.OrderByDescending(k => k.Id is not null && k.Id == decoded.KeyId))
        {
            if (Misfit(candidate, decoded.Algorithm) is { } why)
            {
                misfit ??= why;
                continue;
            }

            if (Verify(candidate, decoded.Algorithm, signed, signature.Bytes!))
            {
                return new(JwtSignatureState.Valid, $"Signed with this {candidate.Form}{(candidate.Id is { } id ? $" ({id})" : string.Empty)}, and not changed since.");
            }

            misfit = string.Empty;
        }

        if (!string.IsNullOrEmpty(misfit))
        {
            return new(JwtSignatureState.WrongKey, misfit);
        }

        var isSet = fitting[0].Kind != JwtKeyKind.Secret && keys.Count > 1;
        return new(JwtSignatureState.Invalid, isSet && decoded.KeyId is { } wanted && !keys.Any(k => k.Id == wanted)
            ? $"None of the keys signed it, and the set has no key with the id {wanted}."
            : isSet ? "None of the keys signed it, or the token was changed."
            : "It was signed with another key, or the token was changed.");
    }

    // ---------------------------------------------------------------- signing

    /// <summary>
    /// Signs <paramref name="claims"/> (a JSON object). With a <paramref name="lifetime"/>, iat, nbf and exp are written
    /// for <paramref name="now"/>; without one the claims go as they are.
    /// </summary>
    public static TextResult Create(string? claims, string algorithm, JwtKey key, TimeSpan? lifetime, DateTimeOffset now, string? keyId = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (KindOf(algorithm) is not { } kind)
        {
            return TextResult.Fail($"{algorithm} isn't an algorithm this tool signs with.");
        }

        if (key.Kind != kind)
        {
            return TextResult.Fail($"{algorithm} needs {PrivateKeyFor(kind)}, and this is {Describe(key)}.");
        }

        if (!key.CanSign)
        {
            return TextResult.Fail("This is a public key: signing needs the private one.");
        }

        if (Misfit(key, algorithm) is { } misfit)
        {
            return TextResult.Fail(misfit);
        }

        JsonObject payload;
        try
        {
            if (JsonNode.Parse(string.IsNullOrWhiteSpace(claims) ? "{}" : claims, documentOptions: s_read) is not JsonObject parsed)
            {
                return TextResult.Fail("The claims have to be a JSON object: { \"sub\": \"42\" }.");
            }

            payload = parsed;
            if (lifetime is { } length)
            {
                // A token that already expired was made before that.
                var from = length < TimeSpan.Zero ? now + length + length : now;
                payload["iat"] = from.ToUnixTimeSeconds();
                payload["nbf"] = from.ToUnixTimeSeconds();
                payload["exp"] = (now + length).ToUnixTimeSeconds();
            }

            _ = payload.Count; // A name twice only shows when the object is used.
        }
        catch (JsonException)
        {
            return TextResult.Fail("Claims: " + (JsonTool.Format(claims!).Error ?? "not valid JSON."));
        }
        catch (ArgumentException)
        {
            return TextResult.Fail("Claims: the same name is there twice.");
        }

        var header = new JsonObject { ["alg"] = algorithm, ["typ"] = "JWT" };
        if ((string.IsNullOrWhiteSpace(keyId) ? key.Id : keyId.Trim()) is { Length: > 0 } id)
        {
            header["kid"] = id;
        }

        var signed = Encode(Encoding.UTF8.GetBytes(header.ToJsonString(JsonPath.Compact))) + "." + Encode(Encoding.UTF8.GetBytes(payload.ToJsonString(JsonPath.Compact)));
        try
        {
            return new(signed + "." + Encode(Sign(key, algorithm, Encoding.ASCII.GetBytes(signed))));
        }
        catch (CryptographicException)
        {
            return TextResult.Fail($"The key can't sign with {algorithm}: it may be too short.");
        }
    }

    /// <summary>A new key for an algorithm: a Base64 secret, or a private key as PEM.</summary>
    public static string NewKey(string algorithm)
    {
        switch (KindOf(algorithm))
        {
            case JwtKeyKind.Secret:
                return Convert.ToBase64String(RandomNumberGenerator.GetBytes(HashSize(algorithm)));
            case JwtKeyKind.Rsa:
                using (var rsa = RSA.Create(2048))
                {
                    return rsa.ExportPkcs8PrivateKeyPem();
                }

            case JwtKeyKind.Ec:
                using (var ec = ECDsa.Create(CurveOf(algorithm)))
                {
                    return ec.ExportPkcs8PrivateKeyPem();
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(algorithm));
        }
    }

    /// <summary>The public half of an RSA or EC key as PEM, for the API that checks the tokens; null for a secret.</summary>
    public static string? PublicKeyPem(JwtKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        switch (key.Kind)
        {
            case JwtKeyKind.Rsa:
                using (var rsa = RSA.Create(key.Rsa))
                {
                    return rsa.ExportSubjectPublicKeyInfoPem();
                }

            case JwtKeyKind.Ec:
                using (var ec = ECDsa.Create(key.Ec))
                {
                    return ec.ExportSubjectPublicKeyInfoPem();
                }

            default:
                return null;
        }
    }

    /// <summary>Why a key that works here may be refused by the API; null when nothing is wrong with it.</summary>
    public static string? Weakness(JwtKey key, string algorithm)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Kind == JwtKeyKind.Secret)
        {
            var needed = HashSize(algorithm);
            return key.Secret.Length < needed
                ? $"The secret has {key.Secret.Length} bytes and {algorithm} asks for {needed} or more: ASP.NET Core may refuse the token."
                : null;
        }

        return key.Kind == JwtKeyKind.Rsa && key.Rsa.Modulus!.Length < 256 ? "RSA keys under 2048 bits are weak: ASP.NET Core may refuse the token." : null;
    }

    private static readonly JsonDocumentOptions s_read = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    // ---------------------------------------------------------------- the algorithms

    private static bool Verify(JwtKey key, string algorithm, byte[] data, byte[] signature)
    {
        try
        {
            switch (key.Kind)
            {
                case JwtKeyKind.Secret:
                    return CryptographicOperations.FixedTimeEquals(Hmac(algorithm, key.Secret, data), signature);
                case JwtKeyKind.Rsa:
                    using (var rsa = RSA.Create(key.Rsa))
                    {
                        return rsa.VerifyData(data, signature, HashOf(algorithm), PaddingOf(algorithm));
                    }

                default:
                    using (var ec = ECDsa.Create(key.Ec))
                    {
                        return ec.VerifyData(data, signature, HashOf(algorithm));
                    }
            }
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static byte[] Sign(JwtKey key, string algorithm, byte[] data)
    {
        switch (key.Kind)
        {
            case JwtKeyKind.Secret:
                return Hmac(algorithm, key.Secret, data);
            case JwtKeyKind.Rsa:
                using (var rsa = RSA.Create(key.Rsa))
                {
                    return rsa.SignData(data, HashOf(algorithm), PaddingOf(algorithm));
                }

            default:
                using (var ec = ECDsa.Create(key.Ec))
                {
                    return ec.SignData(data, HashOf(algorithm));
                }
        }
    }

    private static byte[] Hmac(string algorithm, byte[] key, byte[] data) => HashSize(algorithm) switch
    {
        32 => HMACSHA256.HashData(key, data),
        48 => HMACSHA384.HashData(key, data),
        _ => HMACSHA512.HashData(key, data),
    };

    private static HashAlgorithmName HashOf(string algorithm) => HashSize(algorithm) switch
    {
        32 => HashAlgorithmName.SHA256,
        48 => HashAlgorithmName.SHA384,
        _ => HashAlgorithmName.SHA512,
    };

    private static int HashSize(string algorithm) => algorithm[2..] switch
    {
        "256" => 32,
        "384" => 48,
        _ => 64,
    };

    private static RSASignaturePadding PaddingOf(string algorithm) => algorithm[0] == 'P' ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1;

    private static ECCurve CurveOf(string algorithm) => HashSize(algorithm) switch
    {
        32 => ECCurve.NamedCurves.nistP256,
        48 => ECCurve.NamedCurves.nistP384,
        _ => ECCurve.NamedCurves.nistP521,
    };

    /// <summary>ES256, ES384 and ES512 each go with one curve.</summary>
    private static string? Misfit(JwtKey key, string algorithm)
    {
        if (key.Kind != JwtKeyKind.Ec)
        {
            return null;
        }

        var (size, curve) = HashSize(algorithm) switch
        {
            32 => (32, "P-256"),
            48 => (48, "P-384"),
            _ => (66, "P-521"),
        };
        return key.Ec.Q.X!.Length == size ? null : $"{algorithm} goes with a key on the curve {curve}, and this one is on another.";
    }

    private static string KeyFor(JwtKeyKind kind) => kind switch
    {
        JwtKeyKind.Secret => "the shared secret",
        JwtKeyKind.Rsa => "the issuer's RSA public key",
        _ => "the issuer's EC public key",
    };

    private static string PrivateKeyFor(JwtKeyKind kind) => kind switch
    {
        JwtKeyKind.Secret => "a shared secret",
        JwtKeyKind.Rsa => "an RSA private key",
        _ => "an EC private key",
    };

    private static string Describe(JwtKey key) => key.Kind switch
    {
        JwtKeyKind.Secret => "a secret",
        JwtKeyKind.Rsa => "an RSA key",
        _ => "an EC key",
    };

    private static string Encode(byte[] bytes) => Base64Codec.Encode(bytes, Base64Variant.UrlSafe);
}
