using System.Text.RegularExpressions;

namespace DevToolsHub.Abstractions;

/// <summary>
/// Hides what looks like a secret in a line for the log. The tools don't log secrets on purpose, but the output of a
/// program or an address may hold one.
/// </summary>
public static partial class LogRedactor
{
    public static string Redact(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        text = UrlLogin().Replace(text, "$1***@");
        text = Header().Replace(text, "$1***");
        return NamedValue().Replace(text, "$1***");
    }

    // https://user:password@host
    [GeneratedRegex(@"(\b[a-z][a-z0-9+.-]*://)[^\s/@""']+@", RegexOptions.IgnoreCase)]
    private static partial Regex UrlLogin();

    // Authorization: Bearer abc
    [GeneratedRegex(@"(\b(?:bearer|basic)\s+)[A-Za-z0-9+/=_.~-]{8,}", RegexOptions.IgnoreCase)]
    private static partial Regex Header();

    // Password=abc; ?api_key=abc, "ClientSecret": "abc"
    [GeneratedRegex(@"((?:password|passwd|pwd|secret|token|api[-_]?key|access[-_]?key|account[-_]?key|client[-_]?secret|[?&;](?:sig|code|key))[""']?\s*[=:]\s*)(?:""[^""]*""|'[^']*'|[^;&,""'\r\n]*(?=;)|[^\s;&,""']+)", RegexOptions.IgnoreCase)]
    private static partial Regex NamedValue();
}
