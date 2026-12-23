using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace DevToolsHub.Repos.Core;

public enum SecretKind
{
    /// <summary>A connection string with a password in it.</summary>
    ConnectionStringPassword,

    /// <summary>A setting whose name says secret (Password, ApiKey, ClientSecret, Token...) with a value.</summary>
    SecretSetting,

    /// <summary>A value with the shape of a known key: storage account key, private key, GitHub token...</summary>
    KnownKey,
}

/// <summary>One value that looks like a secret, where it is and whether git keeps the file.</summary>
public sealed record SecretFinding(
    string File,
    int Line,
    SecretKind Kind,
    string Name,
    string MaskedValue,
    string What,
    string? Repository,
    bool? TrackedByGit)
{
    /// <summary>A number made from the value, to notice that it changed. Too small to find the value from it.</summary>
    public byte Check { get; init; }
}

/// <summary>
/// Looks for secrets left in configuration files: appsettings*.json, web.config and other .config files,
/// launchSettings.json, .env files and publish profiles. Line by line, so it also reads broken files.
/// Values that are clearly placeholders (empty, __Token__, #{Var}#, $(Var), ${VAR}, ***) don't count.
/// </summary>
public static partial class SecretScanner
{
    /// <summary>Largest file read: configuration files are small, anything bigger is something else.</summary>
    public const long MaxFileSize = 2 * 1024 * 1024;

    private static readonly string[] s_secretWords =
    [
        "password", "passwd", "pwd", "secret", "apikey", "api_key", "api-key", "accesskey", "access_key", "privatekey",
        "private_key", "clientsecret", "client_secret", "token", "sharedaccesskey", "accountkey", "subscriptionkey",
        "instrumentationkey", "sas", "credential", "pat",
    ];

    // Names with a secret word in them that hold no secret.
    private static readonly string[] s_notSecretNames =
    [
        "passwordlength", "passwordpolicy", "requirepassword", "passwordexpiry", "passworddays", "tokenlifetime", "tokenexpiry",
        "tokenexpiration", "tokenendpoint", "tokenurl", "tokenuri", "tokenissuer", "tokenaudience", "tokentype", "tokenvalidation",
        "secretname", "secretsid", "usersecretsid", "keyvault", "keyvaulturl", "keyvaultname", "patterns", "pattern", "path",
        "secretversion", "credentialtype", "usepassword", "savetokens", "passwordrequired", "passwordhash",
    ];

    /// <summary>True for the files the scan reads.</summary>
    public static bool IsCandidate(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        var name = fileName.ToLowerInvariant();
        return (name.StartsWith("appsettings", StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal))
               || name.EndsWith(".config", StringComparison.Ordinal)
               || name is "launchsettings.json" or "secrets.json" or "local.settings.json" or "connectionstrings.json"
               || name == ".env" || name.StartsWith(".env.", StringComparison.Ordinal) || name.EndsWith(".env", StringComparison.Ordinal)
               || name.EndsWith(".pubxml", StringComparison.Ordinal);
    }

    /// <summary>
    /// The project that would read the value from its user secrets instead: the one an appsettings file belongs to. Null for
    /// other files, which user secrets don't replace.
    /// </summary>
    public static string? SecretsProjectOf(string file)
    {
        var name = Path.GetFileName(file);
        if (!name.StartsWith("appsettings", StringComparison.OrdinalIgnoreCase) || !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var repository = FolderWalker.RepositoryOf(file);
        for (var folder = Path.GetDirectoryName(file); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            try
            {
                if (Directory.EnumerateFiles(folder, "*.*proj").Where(ProjectInventory.IsProjectFile).Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault() is { } project)
                {
                    return project;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }

            if (repository is null || folder == repository)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>Scans every candidate file under <paramref name="root"/>.</summary>
    public static IReadOnlyList<SecretFinding> Scan(string root, CancellationToken cancellationToken = default)
    {
        var findings = new List<SecretFinding>();
        foreach (var file in FolderWalker.Files(root, IsCandidate, cancellationToken: cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (new FileInfo(file).Length > MaxFileSize)
                {
                    continue;
                }

                var repository = FolderWalker.RepositoryOf(file);
                findings.AddRange(ScanText(file, File.ReadAllText(file), repository));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Locked or unreadable: skip it.
            }
        }

        return findings;
    }

    /// <summary>The findings in one file's text (the file name decides nothing here; the scan picks the files).</summary>
    public static IEnumerable<SecretFinding> ScanText(string file, string text, string? repository = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (line.Length > 4000)
            {
                continue;
            }

            var found = new List<(SecretKind Kind, string Name, string Value, string What)>();
            foreach (var (name, value) in Pairs(line))
            {
                if (ConnectionPassword(value) is { } password)
                {
                    found.Add((SecretKind.ConnectionStringPassword, name, password, "A connection string with its password"));
                }
                else if (IsSecretName(name) && !IsPlaceholder(value) && !LooksLikeNoSecret(value))
                {
                    found.Add((SecretKind.SecretSetting, name, value, $"A value for \"{name}\""));
                }
            }

            foreach (var (what, match) in KnownKeys(line))
            {
                if (!found.Exists(f => f.Value.Contains(match, StringComparison.Ordinal) || match.Contains(f.Value, StringComparison.Ordinal)))
                {
                    found.Add((SecretKind.KnownKey, what, match, what));
                }
            }

            foreach (var (kind, name, value, what) in found.DistinctBy(f => f.Value))
            {
                yield return new SecretFinding(file, i + 1, kind, name, Mask(value), what, repository, null) { Check = SHA256.HashData(Encoding.UTF8.GetBytes(value))[0] };
            }
        }
    }

    /// <summary>"Abcdef123" → "Abc•••••• (9 characters)": enough to recognise it, not enough to use it.</summary>
    public static string Mask(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var shown = value.Length <= 6 ? 1 : 3;
        return $"{value[..Math.Min(shown, value.Length)]}{new string('•', 6)} ({value.Length})";
    }

    /// <summary>Placeholders a pipeline or a developer fills in later: not a secret left behind.</summary>
    public static bool IsPlaceholder(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var v = value.Trim();
        if (v.Length == 0 || v.Length < 4)
        {
            return true;
        }

        return PlaceholderPattern().IsMatch(v)
               || v.All(c => c is '*' or 'x' or 'X' or '•' or '.' or '-' or '_')
               || v.Equals("changeme", StringComparison.OrdinalIgnoreCase)
               || v.Equals("password", StringComparison.OrdinalIgnoreCase)
               || v.Equals("secret", StringComparison.OrdinalIgnoreCase)
               || v.Equals("null", StringComparison.OrdinalIgnoreCase)
               || v.Equals("true", StringComparison.OrdinalIgnoreCase)
               || v.Equals("false", StringComparison.OrdinalIgnoreCase)
               || v.StartsWith("your", StringComparison.OrdinalIgnoreCase)
               || v.StartsWith('<') && v.EndsWith('>');
    }

    public static bool IsSecretName(string name)
    {
        var compact = name.Replace(":", string.Empty, StringComparison.Ordinal).Replace(".", string.Empty, StringComparison.Ordinal)
            .Replace("__", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        var last = name.Split(':', '.').Last().Replace("__", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        if (s_notSecretNames.Any(n => last.EndsWith(n, StringComparison.Ordinal)))
        {
            return false;
        }

        return s_secretWords.Any(w => w == "pat" || w == "sas" ? last == w || last.EndsWith("_" + w, StringComparison.Ordinal) : last.Contains(w, StringComparison.Ordinal))
               || compact.EndsWith("connectionstringpassword", StringComparison.Ordinal);
    }

    // URLs, paths, numbers and switches: a name says "token" but the value is plainly something else.
    private static bool LooksLikeNoSecret(string value)
    {
        var v = value.Trim();
        return v.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || v.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
               || v.All(char.IsDigit)
               || v.Contains(' ', StringComparison.Ordinal) && !v.Contains('=', StringComparison.Ordinal)
               || v.StartsWith('/') || v.StartsWith("~/", StringComparison.Ordinal) || (v.Length > 2 && v[1] == ':' && v[2] is '\\' or '/');
    }

    /// <summary>The password of a connection string, when it has a real one.</summary>
    public static string? ConnectionPassword(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!value.Contains(';', StringComparison.Ordinal) && !value.Contains('=', StringComparison.Ordinal))
        {
            return null;
        }

        var match = ConnectionPasswordPattern().Match(value);
        if (!match.Success)
        {
            return null;
        }

        var password = match.Groups["value"].Value.Trim().Trim('\'', '"');
        return IsPlaceholder(password) ? null : password;
    }

    /// <summary>The name/value pairs on a line: JSON "name": "value", XML name="value" and add key/value, KEY=value.</summary>
    private static IEnumerable<(string Name, string Value)> Pairs(string line)
    {
        foreach (Match m in JsonPair().Matches(line))
        {
            yield return (m.Groups["name"].Value, Unescape(m.Groups["value"].Value));
        }

        var addKey = XmlAddKey().Match(line);
        if (addKey.Success)
        {
            yield return (addKey.Groups["name"].Value, Decode(addKey.Groups["value"].Value));
        }

        foreach (Match m in XmlAttribute().Matches(line))
        {
            var name = m.Groups["name"].Value;
            if (name is "key" or "name" or "value" && addKey.Success)
            {
                continue;
            }

            yield return (name, Decode(m.Groups["value"].Value));
        }

        foreach (Match m in XmlElement().Matches(line))
        {
            yield return (m.Groups["name"].Value, Decode(m.Groups["value"].Value));
        }

        var env = EnvPair().Match(line);
        if (env.Success && !line.TrimStart().StartsWith('#'))
        {
            yield return (env.Groups["name"].Value, env.Groups["value"].Value.Trim().Trim('"', '\''));
        }
    }

    private static IEnumerable<(string What, string Value)> KnownKeys(string line)
    {
        foreach (Match m in AccountKey().Matches(line))
        {
            yield return ("An Azure storage or Service Bus key", m.Groups["value"].Value);
        }

        if (PrivateKey().Match(line) is { Success: true } key)
        {
            yield return ("A private key", key.Value);
        }

        foreach (Match m in GitHubToken().Matches(line))
        {
            yield return ("A GitHub token", m.Value);
        }

        foreach (Match m in AwsKey().Matches(line))
        {
            yield return ("An AWS access key", m.Value);
        }

        foreach (Match m in GoogleKey().Matches(line))
        {
            yield return ("A Google API key", m.Value);
        }

        foreach (Match m in SlackToken().Matches(line))
        {
            yield return ("A Slack token", m.Value);
        }

        foreach (Match m in SendGridKey().Matches(line))
        {
            yield return ("A SendGrid key", m.Value);
        }
    }

    private static string Unescape(string value) =>
        value.Replace("\\\\", "\\", StringComparison.Ordinal).Replace("\\\"", "\"", StringComparison.Ordinal);

    private static string Decode(string value) => System.Net.WebUtility.HtmlDecode(value);

    [GeneratedRegex("""^(__\w+__|#\{[^}]+\}#?|\$\([^)]+\)|\$\{[^}]+\}|\{\{[^}]+\}\}|%[^%]+%|\[[^\]]+\]|@@\w+@@)$""")]
    private static partial Regex PlaceholderPattern();

    [GeneratedRegex("""(?:^|;)\s*(?:Password|Pwd|PassWord)\s*=\s*(?<value>'[^']*'|"[^"]*"|[^;]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex ConnectionPasswordPattern();

    [GeneratedRegex(""""(?<name>[^"\\]{1,120})"\s*:\s*"(?<value>(?:[^"\\]|\\.){0,2000})"""")]
    private static partial Regex JsonPair();

    [GeneratedRegex(""""<add\s[^>]*?\b(?:key|name)\s*=\s*"(?<name>[^"]+)"[^>]*?\b(?:value|connectionString)\s*=\s*"(?<value>[^"]*)"""", RegexOptions.IgnoreCase)]
    private static partial Regex XmlAddKey();

    [GeneratedRegex(""""\b(?<name>[A-Za-z_][\w.\-:]{1,80})\s*=\s*"(?<value>[^"]*)"""")]
    private static partial Regex XmlAttribute();

    [GeneratedRegex("""<(?<name>[A-Za-z_][\w.\-]{1,80})>(?<value>[^<]{1,2000})</\k<name>>""")]
    private static partial Regex XmlElement();

    [GeneratedRegex("""^\s*(?:export\s+)?(?<name>[A-Za-z_][A-Za-z0-9_.:]{1,120})\s*=\s*(?<value>.*)$""")]
    private static partial Regex EnvPair();

    [GeneratedRegex("""(?:AccountKey|SharedAccessKey)\s*=\s*(?<value>[A-Za-z0-9+/]{30,}={0,2})""", RegexOptions.IgnoreCase)]
    private static partial Regex AccountKey();

    [GeneratedRegex("""-----BEGIN (?:RSA |EC |OPENSSH |ENCRYPTED )?PRIVATE KEY-----""")]
    private static partial Regex PrivateKey();

    [GeneratedRegex("""\b(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{36}\b|\bgithub_pat_[A-Za-z0-9_]{40,}\b""")]
    private static partial Regex GitHubToken();

    [GeneratedRegex("""\b(?:AKIA|ASIA)[0-9A-Z]{16}\b""")]
    private static partial Regex AwsKey();

    [GeneratedRegex("""\bAIza[0-9A-Za-z\-_]{35}\b""")]
    private static partial Regex GoogleKey();

    [GeneratedRegex("""\bxox[abprs]-[0-9A-Za-z\-]{10,}\b""")]
    private static partial Regex SlackToken();

    [GeneratedRegex("""\bSG\.[A-Za-z0-9_\-]{16,}\.[A-Za-z0-9_\-]{16,}\b""")]
    private static partial Regex SendGridKey();
}

/// <summary>Which files git keeps, per repository: a secret in a tracked file is in the history too.</summary>
public sealed class TrackedFiles(IGitRunner git)
{
    /// <summary>Marks each finding tracked or not (null when git couldn't tell).</summary>
    public async Task<IReadOnlyList<SecretFinding>> MarkAsync(IReadOnlyList<SecretFinding> findings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(findings);
        var tracked = new Dictionary<string, HashSet<string>?>(StringComparer.OrdinalIgnoreCase);
        foreach (var repository in findings.Select(f => f.Repository).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var result = await git.RunAsync(repository, ["ls-files", "-z"], TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
            tracked[repository] = result is { Success: true }
                ? new HashSet<string>(result.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase)
                : null;
        }

        return [.. findings.Select(f =>
        {
            if (f.Repository is null || tracked.GetValueOrDefault(f.Repository) is not { } files)
            {
                return f;
            }

            var relative = Path.GetRelativePath(f.Repository, f.File).Replace('\\', '/');
            return f with { TrackedByGit = files.Contains(relative) };
        })];
    }
}
