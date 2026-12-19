using System.Text;

namespace DevToolsHub.Toolbox.Core;

/// <summary>One name=value pair of a query string, decoded.</summary>
public sealed record QueryParameter(string Name, string Value, bool HasValue = true);

/// <summary>The parts of a URL, decoded where it helps.</summary>
public sealed record UrlParts(
    string Scheme,
    string UserInfo,
    string Host,
    string IdnHost,
    int? Port,
    bool DefaultPort,
    string Path,
    IReadOnlyList<string> Segments,
    IReadOnlyList<QueryParameter> Query,
    string Fragment,
    string Origin);

public sealed record UrlParseResult(UrlParts? Parts, string? Error = null);

/// <summary>Splits URLs and query strings into their parts, and builds them back.</summary>
public static class UrlParser
{
    public static UrlParseResult Parse(string text)
    {
        var t = text.Trim();
        if (t.Length == 0)
        {
            return new(null);
        }

        // Just a query string ("?a=1&b=2" or "a=1&b=2").
        var equals = t.IndexOf('=', StringComparison.Ordinal);
        if (t[0] == '?' || (!t.Contains("://", StringComparison.Ordinal) && equals > 0 && !t.Contains(' ', StringComparison.Ordinal)
                            && t.AsSpan(0, equals).IndexOfAny('/', '.', '?') < 0))
        {
            var query = ParseQuery(t.TrimStart('?'));
            return new(new UrlParts(string.Empty, string.Empty, string.Empty, string.Empty, null, true, string.Empty, [], query, string.Empty, string.Empty));
        }

        if (!t.Contains("://", StringComparison.Ordinal) && !t.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) && !t.StartsWith('/'))
        {
            t = "https://" + t; // "bookstore.example/api" is clearly meant as a web address.
        }

        if (t.StartsWith('/'))
        {
            t = "http://relative" + t;
            if (!Uri.TryCreate(t, UriKind.Absolute, out var relative))
            {
                return new(null, "That isn't a valid URL path.");
            }

            return new(Split(relative) with { Scheme = string.Empty, Host = string.Empty, IdnHost = string.Empty, Port = null, Origin = string.Empty });
        }

        if (!Uri.TryCreate(t, UriKind.Absolute, out var uri))
        {
            return new(null, "That isn't a valid URL.");
        }

        return new(Split(uri));
    }

    private static UrlParts Split(Uri uri)
    {
        var path = uri.AbsolutePath;
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToList();
        var query = ParseQuery(uri.Query.TrimStart('?'));
        var fragment = Uri.UnescapeDataString(uri.Fragment.TrimStart('#'));
        var origin = uri.IsDefaultPort ? $"{uri.Scheme}://{uri.Host}" : $"{uri.Scheme}://{uri.Host}:{uri.Port}";
        return new UrlParts(
            uri.Scheme,
            Uri.UnescapeDataString(uri.UserInfo),
            uri.Host,
            uri.IdnHost,
            uri.Port >= 0 ? uri.Port : null,
            uri.IsDefaultPort,
            Uri.UnescapeDataString(path),
            segments,
            query,
            fragment,
            origin);
    }

    /// <summary>The pairs of a query string; "+" is a space, as forms send it.</summary>
    public static IReadOnlyList<QueryParameter> ParseQuery(string query)
    {
        var list = new List<QueryParameter>();
        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=', StringComparison.Ordinal);
            list.Add(equals < 0
                ? new QueryParameter(Decode(part), string.Empty, HasValue: false)
                : new QueryParameter(Decode(part[..equals]), Decode(part[(equals + 1)..])));
        }

        return list;
    }

    private static string Decode(string text)
    {
        try
        {
            return Uri.UnescapeDataString(text.Replace('+', ' '));
        }
        catch (UriFormatException)
        {
            return text;
        }
    }

    /// <summary>A query string ("a=1&amp;b=two%20words") from pairs, encoded.</summary>
    public static string BuildQuery(IEnumerable<QueryParameter> parameters)
    {
        var sb = new StringBuilder();
        foreach (var p in parameters.Where(p => p.Name.Length > 0 || p.Value.Length > 0))
        {
            if (sb.Length > 0)
            {
                sb.Append('&');
            }

            sb.Append(Uri.EscapeDataString(p.Name));
            if (p.HasValue || p.Value.Length > 0)
            {
                sb.Append('=').Append(Uri.EscapeDataString(p.Value));
            }
        }

        return sb.ToString();
    }

    /// <summary>The URL with its query replaced by <paramref name="parameters"/>.</summary>
    public static string WithQuery(UrlParts parts, IEnumerable<QueryParameter> parameters)
    {
        var query = BuildQuery(parameters);
        var sb = new StringBuilder();
        if (parts.Scheme.Length > 0)
        {
            sb.Append(parts.Scheme).Append("://");
            if (parts.UserInfo.Length > 0)
            {
                sb.Append(parts.UserInfo).Append('@');
            }

            sb.Append(parts.Host);
            if (!parts.DefaultPort && parts.Port is { } port)
            {
                sb.Append(':').Append(port);
            }
        }

        sb.Append(string.Join('/', parts.Path.Split('/').Select(Uri.EscapeDataString)));
        if (query.Length > 0)
        {
            sb.Append('?').Append(query);
        }

        if (parts.Fragment.Length > 0)
        {
            sb.Append('#').Append(Uri.EscapeDataString(parts.Fragment));
        }

        return sb.ToString();
    }

    /// <summary>Is the text a URL a query value carries (redirect_uri, returnUrl...), so it can be opened in turn?</summary>
    public static bool LooksLikeUrl(string text) =>
        text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
}
