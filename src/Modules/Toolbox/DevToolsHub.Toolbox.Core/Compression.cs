using System.IO.Compression;
using System.Text;

namespace DevToolsHub.Toolbox.Core;

public enum CompressionFormat
{
    GZip,
    Deflate,
    Brotli,
    Zlib,
}

/// <summary>Text to compressed Base64 and back, with GZip, Deflate, zlib or Brotli (HTTP bodies, message payloads, logs).</summary>
public static class Compression
{
    public static TextResult Compress(string text, CompressionFormat format)
    {
        using var output = new MemoryStream();
        using (var stream = Open(output, format, CompressionMode.Compress))
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            stream.Write(bytes);
        }

        return new TextResult(Convert.ToBase64String(output.ToArray()));
    }

    /// <summary>Base64 in, text out. With <paramref name="format"/> null the format is recognised from the first bytes.</summary>
    public static (TextResult Result, CompressionFormat? Format, int CompressedBytes) Decompress(string base64, CompressionFormat? format = null)
    {
        byte[] data;
        try
        {
            data = Convert.FromBase64String(base64.Trim().Replace('-', '+').Replace('_', '/').PadRight((base64.Trim().Length + 3) / 4 * 4, '='));
        }
        catch (FormatException)
        {
            return (new TextResult(string.Empty, "That isn't Base64."), null, 0);
        }

        var formats = format is { } f ? [f] : Guess(data);
        foreach (var candidate in formats)
        {
            try
            {
                using var input = new MemoryStream(data);
                using var stream = Open(input, candidate, CompressionMode.Decompress);
                using var output = new MemoryStream();
                stream.CopyTo(output);
                if (output.Length == 0 && data.Length > 0 && format is null)
                {
                    continue;
                }

                return (new TextResult(new UTF8Encoding(false).GetString(output.ToArray())), candidate, data.Length);
            }
            catch (InvalidDataException)
            {
                // try the next format
            }
        }

        return (new TextResult(string.Empty, format is null ? "Not GZip, zlib, Deflate or Brotli data." : $"Not {format} data."), null, data.Length);
    }

    private static CompressionFormat[] Guess(byte[] data) =>
        data.Length >= 2 && data[0] == 0x1F && data[1] == 0x8B ? [CompressionFormat.GZip]
        : data.Length >= 2 && data[0] == 0x78 && ((data[0] << 8) | data[1]) % 31 == 0 ? [CompressionFormat.Zlib]
        : [CompressionFormat.Deflate, CompressionFormat.Brotli];

    private static Stream Open(Stream stream, CompressionFormat format, CompressionMode mode) => format switch
    {
        CompressionFormat.GZip => new GZipStream(stream, mode, leaveOpen: true),
        CompressionFormat.Deflate => new DeflateStream(stream, mode, leaveOpen: true),
        CompressionFormat.Zlib => new ZLibStream(stream, mode, leaveOpen: true),
        _ => new BrotliStream(stream, mode, leaveOpen: true),
    };
}
