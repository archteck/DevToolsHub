using System.IO.Compression;
using System.Text;

namespace DevToolsHub.Toolbox.Core;

/// <summary>One file inside a ZIP (or .nupkg, .docx...): its path and size.</summary>
public sealed record ArchiveEntry(string Name, long Size);

/// <summary>What can be shown of some bytes without another app: text, or the list of a ZIP's files.</summary>
public sealed record FilePreviewResult(string? Text, IReadOnlyList<ArchiveEntry>? Entries, bool Truncated)
{
    public static readonly FilePreviewResult None = new(null, null, false);
}

public static class FilePreview
{
    public const int MaxTextChars = 200_000;
    private const int MaxEntries = 2000;

    public static FilePreviewResult For(byte[] bytes, FileTypeInfo type)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentNullException.ThrowIfNull(type);
        if (IsText(type))
        {
            var text = ReadText(bytes, out var truncated);
            if (text is null)
            {
                return FilePreviewResult.None;
            }

            if (type.Extension == ".json" && !truncated && JsonTool.Format(text) is { Success: true } pretty)
            {
                text = pretty.Text;
            }

            return new(text, null, truncated);
        }

        if (type.Extension == ".zip")
        {
            return ZipEntries(bytes);
        }

        return FilePreviewResult.None;
    }

    public static bool IsText(FileTypeInfo type) =>
        type.MimeType.StartsWith("text/", StringComparison.Ordinal)
        || type.MimeType is "application/json" or "application/xml" or "image/svg+xml";

    private static string? ReadText(byte[] bytes, out bool truncated)
    {
        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            truncated = false;
            return null;
        }

        truncated = text.Length > MaxTextChars;
        return truncated ? text[..MaxTextChars] : text.TrimStart('\uFEFF');
    }

    private static FilePreviewResult ZipEntries(byte[] bytes)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
            var entries = zip.Entries
                .Where(e => !e.FullName.EndsWith('/'))
                .Take(MaxEntries + 1)
                .Select(e => new ArchiveEntry(e.FullName, e.Length))
                .ToList();
            var truncated = entries.Count > MaxEntries;
            return new(null, truncated ? entries[..MaxEntries] : entries, truncated);
        }
        catch (InvalidDataException)
        {
            return FilePreviewResult.None;
        }
    }
}
