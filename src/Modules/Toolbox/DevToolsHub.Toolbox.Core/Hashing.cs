using System.Security.Cryptography;
using System.Text;

namespace DevToolsHub.Toolbox.Core;

public enum HashAlgorithmKind
{
    Md5,
    Sha1,
    Sha256,
    Sha384,
    Sha512,
}

public sealed record HashValue(HashAlgorithmKind Algorithm, string Hex, string Base64)
{
    public string Name => Hashing.NameOf(Algorithm);
}

/// <summary>Checksums of text or files, and HMACs when a key is given. MD5 and SHA-1 only for checksums.</summary>
public static class Hashing
{
    public static IReadOnlyList<HashAlgorithmKind> All { get; } = Enum.GetValues<HashAlgorithmKind>();

    public static string NameOf(HashAlgorithmKind kind) => kind switch
    {
        HashAlgorithmKind.Md5 => "MD5",
        HashAlgorithmKind.Sha1 => "SHA-1",
        HashAlgorithmKind.Sha256 => "SHA-256",
        HashAlgorithmKind.Sha384 => "SHA-384",
        HashAlgorithmKind.Sha512 => "SHA-512",
        _ => kind.ToString(),
    };

    public static IReadOnlyList<HashValue> ComputeText(string text, string? hmacKey = null) =>
        Compute(Encoding.UTF8.GetBytes(text), hmacKey);

    public static IReadOnlyList<HashValue> Compute(byte[] data, string? hmacKey = null)
    {
        var key = string.IsNullOrEmpty(hmacKey) ? null : Encoding.UTF8.GetBytes(hmacKey);
        return [.. All.Select(kind => ToValue(kind, Hash(kind, data, key)))];
    }

    public static async Task<IReadOnlyList<HashValue>> ComputeFileAsync(string path, string? hmacKey, CancellationToken ct)
    {
        var key = string.IsNullOrEmpty(hmacKey) ? null : Encoding.UTF8.GetBytes(hmacKey);
        var hashes = All.Select(kind => (kind, hash: Create(kind, key))).ToList();
        try
        {
            await using var stream = File.OpenRead(path);
            var buffer = new byte[1024 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                foreach (var (_, hash) in hashes)
                {
                    hash.AppendData(buffer, 0, read);
                }
            }

            return [.. hashes.Select(h => ToValue(h.kind, h.hash.GetHashAndReset()))];
        }
        finally
        {
            foreach (var (_, hash) in hashes)
            {
                hash.Dispose();
            }
        }
    }

    /// <summary>True when <paramref name="expected"/> is one of the values, as hex (any case) or Base64.</summary>
    public static HashValue? Match(IEnumerable<HashValue> values, string? expected)
    {
        var text = expected?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        return values.FirstOrDefault(v =>
            string.Equals(v.Hex, text, StringComparison.OrdinalIgnoreCase) || string.Equals(v.Base64, text, StringComparison.Ordinal));
    }

    private static HashValue ToValue(HashAlgorithmKind kind, byte[] hash) =>
        new(kind, Convert.ToHexStringLower(hash), Convert.ToBase64String(hash));

#pragma warning disable CA5350, CA5351 // MD5 and SHA-1 are offered as checksums, never for security.
    private static byte[] Hash(HashAlgorithmKind kind, byte[] data, byte[]? key) => (kind, key) switch
    {
        (HashAlgorithmKind.Md5, null) => MD5.HashData(data),
        (HashAlgorithmKind.Sha1, null) => SHA1.HashData(data),
        (HashAlgorithmKind.Sha256, null) => SHA256.HashData(data),
        (HashAlgorithmKind.Sha384, null) => SHA384.HashData(data),
        (HashAlgorithmKind.Sha512, null) => SHA512.HashData(data),
        (HashAlgorithmKind.Md5, _) => HMACMD5.HashData(key, data),
        (HashAlgorithmKind.Sha1, _) => HMACSHA1.HashData(key, data),
        (HashAlgorithmKind.Sha256, _) => HMACSHA256.HashData(key, data),
        (HashAlgorithmKind.Sha384, _) => HMACSHA384.HashData(key, data),
        (HashAlgorithmKind.Sha512, _) => HMACSHA512.HashData(key, data),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static IncrementalHash Create(HashAlgorithmKind kind, byte[]? key)
    {
        var name = kind switch
        {
            HashAlgorithmKind.Md5 => HashAlgorithmName.MD5,
            HashAlgorithmKind.Sha1 => HashAlgorithmName.SHA1,
            HashAlgorithmKind.Sha256 => HashAlgorithmName.SHA256,
            HashAlgorithmKind.Sha384 => HashAlgorithmName.SHA384,
            _ => HashAlgorithmName.SHA512,
        };
        return key is null ? IncrementalHash.CreateHash(name) : IncrementalHash.CreateHMAC(name, key);
    }
#pragma warning restore CA5350, CA5351
}
