using System.Globalization;
using System.Numerics;
using System.Text;

namespace DevToolsHub.Toolbox.Core;

public sealed record NumberViews(string Base10, string Hex, string Binary, string Octal, string? Signed32, string? Signed64, string? Error)
{
    /// <summary>The number itself; null when the text isn't one.</summary>
    public BigInteger? Value { get; init; }

    /// <summary>How many bits show it: 32 when it fits in an int or a uint, 64 in a long or a ulong, else 0.</summary>
    public int BitCount => Value switch
    {
        null => 0,
        { } v when v >= int.MinValue && v <= uint.MaxValue => 32,
        { } v when v >= long.MinValue && v <= ulong.MaxValue => 64,
        _ => 0,
    };
}

/// <summary>Whole numbers between bases 2, 8, 10 and 16, of any size, with the two's complement views of int and long.</summary>
public static class NumberBases
{
    /// <summary>Reads "255", "0xFF", "FFh", "0b1111_1111", "0o377", "-42". <paramref name="fromBase"/> 0 means "guess from the prefix".</summary>
    public static NumberViews Convert(string text, int fromBase = 0)
    {
        var s = text.Trim().Replace("_", string.Empty, StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace(",", string.Empty, StringComparison.Ordinal);
        if (s.Length == 0)
        {
            return new NumberViews(string.Empty, string.Empty, string.Empty, string.Empty, null, null, null);
        }

        var negative = s.StartsWith('-');
        if (negative)
        {
            s = s[1..];
        }

        var b = fromBase;
        if (b == 0)
        {
            (b, s) = s.ToLowerInvariant() switch
            {
                var x when x.StartsWith("0x", StringComparison.Ordinal) => (16, s[2..]),
                var x when x.StartsWith("0b", StringComparison.Ordinal) => (2, s[2..]),
                var x when x.StartsWith("0o", StringComparison.Ordinal) => (8, s[2..]),
                var x when x.EndsWith('h') => (16, s[..^1]),
                var x when x.Any(c => c is >= 'a' and <= 'f') => (16, s),
                _ => (10, s),
            };
        }

        if (!TryParse(s, b, out var value))
        {
            return new NumberViews(string.Empty, string.Empty, string.Empty, string.Empty, null, null, $"'{text.Trim()}' isn't a base {b} number.");
        }

        if (negative)
        {
            value = -value;
        }

        string? s32 = null;
        string? s64 = null;
        if (value >= int.MinValue && value <= uint.MaxValue)
        {
            var bits = (uint)(value & uint.MaxValue);
            s32 = $"{((int)bits).ToString(CultureInfo.InvariantCulture)}  (0x{bits.ToString("X8", CultureInfo.InvariantCulture)})";
        }

        if (value >= long.MinValue && value <= ulong.MaxValue)
        {
            var bits = (ulong)(value & ulong.MaxValue);
            s64 = $"{((long)bits).ToString(CultureInfo.InvariantCulture)}  (0x{bits.ToString("X16", CultureInfo.InvariantCulture)})";
        }

        var sign = value.Sign < 0 ? "-" : string.Empty;
        var abs = BigInteger.Abs(value);
        return new NumberViews(
            value.ToString("N0", CultureInfo.InvariantCulture),
            sign + Regroup(ToBase(abs, 16), 4, ' '),
            sign + Regroup(ToBase(abs, 2), 4, ' '),
            sign + ToBase(abs, 8),
            s32,
            s64,
            null) { Value = value };
    }

    /// <summary>
    /// The number with one bit turned round, in the two's complement of <paramref name="bitCount"/> bits. A negative number
    /// stays one while its sign bit is on.
    /// </summary>
    public static BigInteger ToggleBit(BigInteger value, int bit, int bitCount)
    {
        var all = (BigInteger.One << bitCount) - 1;
        var bits = (value & all) ^ (BigInteger.One << bit);
        var signed = value.Sign < 0 && !(bits >> (bitCount - 1)).IsZero;
        return signed ? bits - all - 1 : bits;
    }

    /// <summary>The number as it is typed in a base: "0xFF", "0b1010", "0o377", "255".</summary>
    public static string Write(BigInteger value, int toBase, bool withPrefix)
    {
        var prefix = !withPrefix ? string.Empty : toBase switch { 16 => "0x", 2 => "0b", 8 => "0o", _ => string.Empty };
        return (value.Sign < 0 ? "-" : string.Empty) + prefix + ToBase(BigInteger.Abs(value), toBase);
    }

    private static bool TryParse(string s, int b, out BigInteger value)
    {
        value = BigInteger.Zero;
        if (s.Length == 0)
        {
            return false;
        }

        foreach (var c in s.ToLowerInvariant())
        {
            var digit = c switch
            {
                >= '0' and <= '9' => c - '0',
                >= 'a' and <= 'z' => c - 'a' + 10,
                _ => 99,
            };
            if (digit >= b)
            {
                return false;
            }

            value = (value * b) + digit;
        }

        return true;
    }

    private static string ToBase(BigInteger value, int b)
    {
        if (value.IsZero)
        {
            return "0";
        }

        var sb = new StringBuilder();
        while (value > 0)
        {
            var digit = (int)(value % b);
            sb.Insert(0, (char)(digit < 10 ? '0' + digit : 'A' + digit - 10));
            value /= b;
        }

        return sb.ToString();
    }

    private static string Regroup(string digits, int size, char separator)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < digits.Length; i++)
        {
            if (i > 0 && (digits.Length - i) % size == 0)
            {
                sb.Append(separator);
            }

            sb.Append(digits[i]);
        }

        return sb.ToString();
    }
}
