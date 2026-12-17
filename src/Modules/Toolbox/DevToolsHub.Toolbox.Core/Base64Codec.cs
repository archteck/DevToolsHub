using System.Buffers.Text;
using System.Text;

namespace DevToolsHub.Toolbox.Core;

public enum Base64Variant
{
    /// <summary>RFC 4648 alphabet with + and / and padding.</summary>
    Standard,

    /// <summary>RFC 4648 URL alphabet with - and _ and no padding (JWT, URLs).</summary>
    UrlSafe,
}

/// <summary>Result of reading Base64 text: the bytes, or why it can't be read.</summary>
public sealed record Base64DecodeResult(byte[]? Bytes, string? Error, string? DataUriMimeType)
{
    public bool Success => Bytes is not null;
}

/// <summary>Base64 both ways, including data URIs, URL-safe text, line breaks and missing padding.</summary>
public static class Base64Codec
{
    /// <summary>Line length of MIME Base64 (RFC 2045).</summary>
    public const int MimeLineLength = 76;

    public static string Encode(ReadOnlySpan<byte> data, Base64Variant variant = Base64Variant.Standard, bool lineBreaks = false)
    {
        if (variant == Base64Variant.UrlSafe)
        {
            return Base64Url.EncodeToString(data);
        }

        return Convert.ToBase64String(data, lineBreaks ? Base64FormattingOptions.InsertLineBreaks : Base64FormattingOptions.None);
    }

    /// <summary><c>data:image/png;base64,....</c></summary>
    public static string EncodeDataUri(ReadOnlySpan<byte> data, string mimeType) =>
        $"data:{mimeType};base64,{Convert.ToBase64String(data)}";

    /// <summary>
    /// Reads plain Base64, URL-safe Base64 or a data URI. Whitespace and line breaks are ignored
    /// and missing padding is added.
    /// </summary>
    public static Base64DecodeResult Decode(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return new Base64DecodeResult(null, "Nothing to decode.", null);
        }

        var text = input.Trim();
        string? mime = null;
        if (text.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var comma = text.IndexOf(',', StringComparison.Ordinal);
            if (comma < 0)
            {
                return new Base64DecodeResult(null, "The data URI has no comma before the data.", null);
            }

            var header = text[5..comma];
            if (!header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
            {
                return new Base64DecodeResult(null, "The data URI isn't Base64 (it has no ;base64).", null);
            }

            mime = header[..^";base64".Length];
            if (mime.Length == 0)
            {
                mime = null;
            }

            text = text[(comma + 1)..];
        }

        var builder = new StringBuilder(text.Length + 3);
        var position = 0;
        foreach (var c in text)
        {
            position++;
            if (char.IsWhiteSpace(c))
            {
                continue;
            }

            var normalized = c switch
            {
                '-' => '+',
                '_' => '/',
                _ => c,
            };
            if (!IsBase64Char(normalized))
            {
                return new Base64DecodeResult(null, $"'{c}' at position {position} isn't a Base64 character.", mime);
            }

            builder.Append(normalized);
        }

        var firstPad = builder.ToString().IndexOf('=', StringComparison.Ordinal);
        if (firstPad >= 0 && builder.ToString()[firstPad..].Any(ch => ch != '='))
        {
            return new Base64DecodeResult(null, "Padding (=) can only be at the end.", mime);
        }

        var withoutPadding = builder.ToString().TrimEnd('=');
        if (withoutPadding.Length % 4 == 1)
        {
            return new Base64DecodeResult(null, "The length isn't valid for Base64 (one character too many or too few).", mime);
        }

        var padded = withoutPadding + new string('=', (4 - (withoutPadding.Length % 4)) % 4);
        try
        {
            return new Base64DecodeResult(Convert.FromBase64String(padded), null, mime);
        }
        catch (FormatException ex)
        {
            return new Base64DecodeResult(null, ex.Message, mime);
        }
    }

    private static bool IsBase64Char(char c) => char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=';
}
