using System.Text;

namespace DevToolsHub.Toolbox.Core;

/// <summary>What some bytes look like: MIME type, usual extension (with the dot) and a short name.</summary>
public sealed record FileTypeInfo(string MimeType, string Extension, string Description)
{
    public bool IsImage => MimeType.StartsWith("image/", StringComparison.Ordinal);
}

/// <summary>Guesses file types from their first bytes or from their extension.</summary>
public static class FileTypes
{
    public static readonly FileTypeInfo Binary = new("application/octet-stream", ".bin", "Binary data");

    private static readonly Dictionary<string, FileTypeInfo> s_byExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = new("image/png", ".png", "PNG image"),
        [".jpg"] = new("image/jpeg", ".jpg", "JPEG image"),
        [".jpeg"] = new("image/jpeg", ".jpg", "JPEG image"),
        [".gif"] = new("image/gif", ".gif", "GIF image"),
        [".bmp"] = new("image/bmp", ".bmp", "BMP image"),
        [".webp"] = new("image/webp", ".webp", "WebP image"),
        [".ico"] = new("image/x-icon", ".ico", "Icon"),
        [".svg"] = new("image/svg+xml", ".svg", "SVG image"),
        [".pdf"] = new("application/pdf", ".pdf", "PDF document"),
        [".zip"] = new("application/zip", ".zip", "ZIP archive"),
        [".gz"] = new("application/gzip", ".gz", "GZip archive"),
        [".7z"] = new("application/x-7z-compressed", ".7z", "7-Zip archive"),
        [".json"] = new("application/json", ".json", "JSON"),
        [".xml"] = new("application/xml", ".xml", "XML"),
        [".txt"] = new("text/plain", ".txt", "Text"),
        [".csv"] = new("text/csv", ".csv", "CSV"),
        [".html"] = new("text/html", ".html", "HTML"),
        [".css"] = new("text/css", ".css", "CSS"),
        [".js"] = new("text/javascript", ".js", "JavaScript"),
        [".wasm"] = new("application/wasm", ".wasm", "WebAssembly"),
        [".woff"] = new("font/woff", ".woff", "WOFF font"),
        [".woff2"] = new("font/woff2", ".woff2", "WOFF2 font"),
        [".ttf"] = new("font/ttf", ".ttf", "TrueType font"),
        [".mp3"] = new("audio/mpeg", ".mp3", "MP3 audio"),
        [".wav"] = new("audio/wav", ".wav", "WAV audio"),
        [".mp4"] = new("video/mp4", ".mp4", "MP4 video"),
        [".pfx"] = new("application/x-pkcs12", ".pfx", "PKCS#12 certificate"),
        [".cer"] = new("application/pkix-cert", ".cer", "Certificate"),
        [".exe"] = new("application/vnd.microsoft.portable-executable", ".exe", "Windows executable"),
        [".dll"] = new("application/vnd.microsoft.portable-executable", ".dll", "Windows library"),
        [".db"] = new("application/vnd.sqlite3", ".db", "SQLite database"),
    };

    public static FileTypeInfo FromExtension(string? pathOrExtension)
    {
        var extension = Path.GetExtension(pathOrExtension ?? string.Empty);
        return extension.Length > 0 && s_byExtension.TryGetValue(extension, out var info) ? info : Binary;
    }

    /// <summary>Looks at the first bytes (magic numbers), then at whether it reads as UTF-8 text.</summary>
    public static FileTypeInfo Detect(ReadOnlySpan<byte> data)
    {
        if (StartsWith(data, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return Ext(".png");
        }

        if (StartsWith(data, [0xFF, 0xD8, 0xFF]))
        {
            return Ext(".jpg");
        }

        if (StartsWith(data, "GIF87a"u8) || StartsWith(data, "GIF89a"u8))
        {
            return Ext(".gif");
        }

        if (StartsWith(data, "BM"u8) && data.Length > 14)
        {
            return Ext(".bmp");
        }

        if (StartsWith(data, "RIFF"u8) && data.Length >= 12 && data[8..12].SequenceEqual("WEBP"u8))
        {
            return Ext(".webp");
        }

        if (StartsWith(data, "RIFF"u8) && data.Length >= 12 && data[8..12].SequenceEqual("WAVE"u8))
        {
            return Ext(".wav");
        }

        if (StartsWith(data, [0x00, 0x00, 0x01, 0x00]))
        {
            return Ext(".ico");
        }

        if (StartsWith(data, "%PDF-"u8))
        {
            return Ext(".pdf");
        }

        if (StartsWith(data, [0x50, 0x4B, 0x03, 0x04]) || StartsWith(data, [0x50, 0x4B, 0x05, 0x06]))
        {
            return Ext(".zip");
        }

        if (StartsWith(data, [0x1F, 0x8B]))
        {
            return Ext(".gz");
        }

        if (StartsWith(data, [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C]))
        {
            return Ext(".7z");
        }

        if (StartsWith(data, [0x00, 0x61, 0x73, 0x6D]))
        {
            return Ext(".wasm");
        }

        if (StartsWith(data, "wOFF"u8))
        {
            return Ext(".woff");
        }

        if (StartsWith(data, "wOF2"u8))
        {
            return Ext(".woff2");
        }

        if (StartsWith(data, "ID3"u8))
        {
            return Ext(".mp3");
        }

        if (data.Length >= 12 && data[4..8].SequenceEqual("ftyp"u8))
        {
            return Ext(".mp4");
        }

        if (StartsWith(data, "SQLite format 3\0"u8))
        {
            return Ext(".db");
        }

        if (StartsWith(data, "MZ"u8))
        {
            return Ext(".exe");
        }

        return DetectText(data) ?? Binary;
    }

    private static FileTypeInfo? DetectText(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return null;
        }

        var sample = data.Length > 64 * 1024 ? data[..(64 * 1024)] : data;
        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(sample);
        }
        catch (DecoderFallbackException) when (sample.Length < data.Length)
        {
            // The sample may cut a multi-byte character in two: try again without the last 3 bytes.
            try
            {
                text = new UTF8Encoding(false, true).GetString(sample[..^3]);
            }
            catch (DecoderFallbackException)
            {
                return null;
            }
        }
        catch (DecoderFallbackException)
        {
            return null;
        }

        if (text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t' or '\f')))
        {
            return null;
        }

        var start = text.TrimStart('\uFEFF').TrimStart();
        if (start.StartsWith('{') || start.StartsWith('['))
        {
            return Ext(".json");
        }

        if (start.StartsWith('<'))
        {
            if (start.Contains("<svg", StringComparison.OrdinalIgnoreCase))
            {
                return Ext(".svg");
            }

            return start.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase) || start.StartsWith("<html", StringComparison.OrdinalIgnoreCase)
                ? Ext(".html")
                : Ext(".xml");
        }

        return Ext(".txt");
    }

    private static FileTypeInfo Ext(string extension) => s_byExtension[extension];

    private static bool StartsWith(ReadOnlySpan<byte> data, ReadOnlySpan<byte> prefix) => data.StartsWith(prefix);
}
