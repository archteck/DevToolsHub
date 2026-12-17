using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DevToolsHub.Toolbox.Core;

/// <summary>A claim with a readable value (dates for exp, iat and nbf).</summary>
public sealed record JwtClaim(string Name, string Value, string Description);

public sealed record JwtDecoded(
    string HeaderJson,
    string PayloadJson,
    string Algorithm,
    IReadOnlyList<JwtClaim> Claims,
    DateTimeOffset? Expires,
    DateTimeOffset? NotBefore,
    bool HasSignature)
{
    public bool IsExpiredAt(DateTimeOffset now) => Expires is { } e && e <= now;

    public bool IsNotYetValidAt(DateTimeOffset now) => NotBefore is { } n && n > now;
}

public sealed record JwtResult(JwtDecoded? Token, string? Error);

/// <summary>Reads a JWT (JWS compact form) without checking its signature: that needs the issuer's key.</summary>
public static class JwtDecoder
{
    private static readonly JsonSerializerOptions s_indented = new() { WriteIndented = true };

    private static readonly Dictionary<string, string> s_known = new(StringComparer.Ordinal)
    {
        ["iss"] = "Issuer",
        ["sub"] = "Subject",
        ["aud"] = "Audience",
        ["exp"] = "Expires",
        ["nbf"] = "Not before",
        ["iat"] = "Issued at",
        ["jti"] = "Token id",
        ["name"] = "Name",
        ["email"] = "E-mail",
        ["scope"] = "Scopes",
        ["scp"] = "Scopes",
        ["roles"] = "Roles",
        ["azp"] = "Authorized party",
        ["tid"] = "Tenant id",
        ["oid"] = "Object id",
        ["nonce"] = "Nonce",
        ["auth_time"] = "Signed in at",
    };

    public static JwtResult Decode(string? token)
    {
        var text = token?.Trim() ?? string.Empty;
        if (text.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            text = text[7..].Trim();
        }

        if (text.Length == 0)
        {
            return new(null, null);
        }

        var parts = text.Split('.');
        if (parts.Length == 5)
        {
            return new(null, "This is an encrypted token (JWE): its content can't be read without the key.");
        }

        if (parts.Length != 3)
        {
            return new(null, "A JWT has three parts separated by dots: header.payload.signature.");
        }

        if (!TryReadJson(parts[0], out var header, out var error))
        {
            return new(null, "Header: " + error);
        }

        if (!TryReadJson(parts[1], out var payload, out error))
        {
            return new(null, "Payload: " + error);
        }

        var claims = new List<JwtClaim>();
        DateTimeOffset? expires = null, notBefore = null;
        if (payload is JsonObject obj)
        {
            foreach (var (name, value) in obj)
            {
                var description = s_known.GetValueOrDefault(name, string.Empty);
                var shown = value is JsonValue v && v.TryGetValue<string>(out var s) ? s : value?.ToJsonString() ?? "null";
                if (name is "exp" or "nbf" or "iat" or "auth_time" && value is JsonValue n && n.TryGetValue<long>(out var seconds))
                {
                    var date = DateTimeOffset.FromUnixTimeSeconds(seconds);
                    shown = $"{seconds}  ({date.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)})";
                    if (name == "exp")
                    {
                        expires = date;
                    }
                    else if (name == "nbf")
                    {
                        notBefore = date;
                    }
                }

                claims.Add(new JwtClaim(name, shown, description));
            }
        }

        var algorithm = header is JsonObject h && h["alg"] is JsonValue alg && alg.TryGetValue<string>(out var a) ? a : "?";
        return new(new JwtDecoded(
            header.ToJsonString(s_indented),
            payload.ToJsonString(s_indented),
            algorithm,
            claims,
            expires,
            notBefore,
            parts[2].Length > 0), null);
    }

    private static bool TryReadJson(string part, out JsonNode node, out string error)
    {
        node = null!;
        var bytes = Base64Codec.Decode(part);
        if (!bytes.Success)
        {
            error = "not Base64URL.";
            return false;
        }

        try
        {
            node = JsonNode.Parse(Encoding.UTF8.GetString(bytes.Bytes!)) ?? throw new JsonException("Empty.");
            error = string.Empty;
            return true;
        }
        catch (JsonException ex)
        {
            error = "not JSON (" + ex.Message + ")";
            return false;
        }
    }
}
