using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Text;

namespace DevToolsHub.Toolbox.Core;

public enum TextCodecKind
{
    Base64,
    Base64Url,
    Url,
    Html,
    Hex,
    Unicode,
}

/// <summary>The result of a conversion: the text, or why it failed.</summary>
public sealed record TextResult(string Text, string? Error = null)
{
    public bool Success => Error is null;

    public static TextResult Fail(string error) => new(string.Empty, error);
}

/// <summary>Text encodings both ways. Bytes are UTF-8.</summary>
public static class TextCodec
{
    public static TextResult Encode(TextCodecKind kind, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return kind switch
        {
            TextCodecKind.Base64 => new(Convert.ToBase64String(bytes)),
            TextCodecKind.Base64Url => new(Base64Url.EncodeToString(bytes)),
            TextCodecKind.Url => new(Uri.EscapeDataString(text)),
            TextCodecKind.Html => new(WebUtility.HtmlEncode(text)),
            TextCodecKind.Hex => new(Convert.ToHexStringLower(bytes)),
            TextCodecKind.Unicode => new(EscapeUnicode(text)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }

    public static TextResult Decode(TextCodecKind kind, string text)
    {
        try
        {
            return kind switch
            {
                TextCodecKind.Base64 or TextCodecKind.Base64Url => DecodeBase64(text),
                TextCodecKind.Url => new(Uri.UnescapeDataString(text.Replace('+', ' '))),
                TextCodecKind.Html => new(WebUtility.HtmlDecode(text)),
                TextCodecKind.Hex => DecodeHex(text),
                TextCodecKind.Unicode => new(System.Text.RegularExpressions.Regex.Unescape(text)),
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            };
        }
        catch (ArgumentException ex)
        {
            return TextResult.Fail(ex.Message);
        }
    }

    private static TextResult DecodeBase64(string text)
    {
        var result = Base64Codec.Decode(text);
        if (!result.Success)
        {
            return TextResult.Fail(result.Error ?? "Not Base64.");
        }

        return ToText(result.Bytes!);
    }

    private static TextResult DecodeHex(string text)
    {
        var clean = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (!char.IsWhiteSpace(c) && c is not ('-' or ':'))
            {
                clean.Append(c);
            }
        }

        var hex = clean.ToString();
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            hex = hex[2..];
        }

        if (hex.Length % 2 != 0)
        {
            return TextResult.Fail("Hex text needs an even number of digits.");
        }

        try
        {
            return ToText(Convert.FromHexString(hex));
        }
        catch (FormatException)
        {
            return TextResult.Fail("Only 0-9 and a-f are allowed in hex text.");
        }
    }

    private static TextResult ToText(byte[] bytes)
    {
        try
        {
            return new(new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes));
        }
        catch (DecoderFallbackException)
        {
            return TextResult.Fail($"The {bytes.Length} bytes are not UTF-8 text. Use File ↔ Base64 to save them as a file.");
        }
    }

    private static string EscapeUnicode(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is >= ' ' and <= '~' && c != '\\')
            {
                sb.Append(c);
            }
            else
            {
                sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
            }
        }

        return sb.ToString();
    }
}
