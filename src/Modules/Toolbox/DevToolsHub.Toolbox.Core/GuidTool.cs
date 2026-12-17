using System.Globalization;

namespace DevToolsHub.Toolbox.Core;

public enum GuidVersion
{
    /// <summary>Random (RFC 9562 version 4).</summary>
    Random,

    /// <summary>Time-ordered (RFC 9562 version 7): sorts by creation time, good for database keys.</summary>
    TimeOrdered,
}

/// <summary>What a GUID says about itself.</summary>
public sealed record GuidInfo(Guid Value, int Version, string Variant, DateTimeOffset? Timestamp)
{
    public string VersionText => Version switch
    {
        0 when Value == Guid.Empty => "Nil (all zeros)",
        1 => "1 (time and MAC address)",
        3 => "3 (MD5 of a name)",
        4 => "4 (random)",
        5 => "5 (SHA-1 of a name)",
        6 => "6 (reordered time)",
        7 => "7 (Unix time, sortable)",
        8 => "8 (custom)",
        15 when Value == Guid.AllBitsSet => "Max (all ones)",
        _ => Version.ToString(CultureInfo.InvariantCulture),
    };
}

public static class GuidTool
{
    /// <summary>
    /// D: 00000000-0000-0000-0000-000000000000, N: 32 digits, B: {braces}, P: (parentheses),
    /// X: C# initializer {0x00000000,0x0000,...}.
    /// </summary>
    public static IReadOnlyList<string> Formats { get; } = ["D", "N", "B", "P", "X"];

    public static IReadOnlyList<string> Generate(int count, GuidVersion version, string format, bool uppercase)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        var list = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            var guid = version == GuidVersion.TimeOrdered ? Guid.CreateVersion7() : Guid.NewGuid();
            var text = guid.ToString(format, CultureInfo.InvariantCulture);
            list.Add(uppercase ? text.ToUpperInvariant() : text);
        }

        return list;
    }

    /// <summary>Reads a GUID in any of the usual forms; null when it isn't one.</summary>
    public static GuidInfo? Inspect(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || !Guid.TryParse(text.Trim(), out var guid))
        {
            return null;
        }

        var version = guid.Version;
        var variant = (guid.Variant >> 1) switch
        {
            0b100 or 0b101 => "RFC 9562",
            0b110 => "Microsoft (legacy)",
            0b111 => "Reserved",
            _ => "NCS (legacy)",
        };
        return new GuidInfo(guid, version, variant, version == 7 ? ReadUnixMilliseconds(guid) : null);
    }

    // The first 48 bits of a version 7 GUID are the Unix time in milliseconds, big-endian.
    private static DateTimeOffset ReadUnixMilliseconds(Guid guid)
    {
        Span<byte> bytes = stackalloc byte[16];
        guid.TryWriteBytes(bytes, bigEndian: true, out _);
        long ms = 0;
        for (var i = 0; i < 6; i++)
        {
            ms = (ms << 8) | bytes[i];
        }

        return DateTimeOffset.FromUnixTimeMilliseconds(ms);
    }
}
