using Microsoft.OpenApi;
using Microsoft.OpenApi.Reader;

namespace DevToolsHub.HttpFile.Core.Services.OpenApi;

/// <summary>An OpenAPI description that was read, with what the reader complained about.</summary>
/// <param name="Source">Where it came from when that was a URL: it resolves relative server URLs.</param>
/// <param name="Name">The file name, without folders.</param>
internal sealed record OpenApiSource(OpenApiDocument Document, Uri? Source, string Name, IReadOnlyList<string> Warnings)
{
    /// <summary>The branch, tag or commit it was read from; empty for any other.</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>Reads a description from a file path or an http(s) URL.</summary>
    public static async Task<OpenApiSource> ReadAsync(string pathOrUrl, HttpClient? http, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pathOrUrl);
        pathOrUrl = pathOrUrl.Trim();
        byte[] bytes;
        Uri? source = null;
        if (Uri.TryCreate(pathOrUrl, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            source = uri;
            if (http is null)
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                bytes = await client.GetByteArrayAsync(uri, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                bytes = await http.GetByteArrayAsync(uri, cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            bytes = await File.ReadAllBytesAsync(pathOrUrl, cancellationToken).ConfigureAwait(false);
        }

        return await ParseAsync(bytes, source, Path.GetFileName(source?.AbsolutePath ?? pathOrUrl), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads a description (2.0, 3.0, 3.1 or 3.2, JSON or YAML) from its bytes.</summary>
    public static async Task<OpenApiSource> ParseAsync(byte[] description, Uri? source, string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(description);
        var settings = new OpenApiReaderSettings
        {
            // Never fetch other files or URLs that the description points to.
            LoadExternalRefs = false,
        };
        settings.AddYamlReader();
        using var stream = new MemoryStream(description);
        var format = LooksLikeJson(description) ? OpenApiConstants.Json : OpenApiConstants.Yaml;
        var result = await OpenApiDocument.LoadAsync(stream, format, settings, cancellationToken).ConfigureAwait(false);
        if (result.Document is not { } document || document.Paths is null)
        {
            var errors = result.Diagnostic?.Errors.Select(e => e.Message).Take(3) ?? [];
            throw new InvalidDataException($"Not an OpenAPI description. {string.Join(" ", errors)}".Trim());
        }

        List<string> warnings = result.Diagnostic?.Errors is { Count: > 0 } readErrors
            ? [$"The description has {readErrors.Count} problem(s); the first: {readErrors[0].Message}"]
            : [];
        return new OpenApiSource(document, source, name, warnings);
    }

    private static bool LooksLikeJson(byte[] bytes)
    {
        foreach (var b in bytes)
        {
            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or 0xEF or 0xBB or 0xBF)
            {
                continue;
            }

            return b is (byte)'{' or (byte)'[';
        }

        return false;
    }
}
