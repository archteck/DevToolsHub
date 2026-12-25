using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace DevToolsHub.Packages.Core.Services;

/// <summary>Username and password (usually a personal access token) for a feed. Never written anywhere by the app.</summary>
public sealed class FeedCredentials(string username, string password)
{
    public string Username { get; } = username;

    public string Password { get; } = password;

    /// <summary>The Basic authentication value. Kept out of ToString so it can't end up in a message.</summary>
    internal string BasicValue => Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Username}:{Password}"));

    public override string ToString() => $"{Username}:***";
}

/// <summary>A package source from NuGet.Config.</summary>
public sealed record FeedSource(string Name, string Url, FeedCredentials? Credentials, string? CredentialProblem = null)
{
    /// <summary>The user's own NuGet.Config names it.</summary>
    internal bool IsOwn { get; init; }

    public bool IsNuGetOrg => Uri.TryCreate(Url, UriKind.Absolute, out var u)
                              && string.Equals(u.Host, "api.nuget.org", StringComparison.OrdinalIgnoreCase);

    public bool IsLocal => !Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                           && !Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>Identifies the feed and its login, so two configs that use one feed share the cache.</summary>
    public string Key => Credentials is null ? Url : $"{Url}|{Credentials.Username}|{Credentials.BasicValue.GetHashCode(StringComparison.Ordinal)}";

    public override string ToString() => Name;
}

/// <summary>The sources a folder's projects restore from, and the package source mapping if there is one.</summary>
public sealed class FeedSet
{
    public required IReadOnlyList<FeedSource> Sources { get; init; }

    /// <summary>Source name → package patterns (exact ids or prefixes ending in *). Empty when there's no mapping.</summary>
    public required IReadOnlyDictionary<string, IReadOnlyList<string>> Mapping { get; init; }

    /// <summary>The NuGet.Config files read, closest last.</summary>
    public required IReadOnlyList<string> ConfigFiles { get; init; }

    /// <summary>The sources a package may come from, following package source mapping like NuGet.</summary>
    public IReadOnlyList<FeedSource> For(string packageId)
    {
        if (Mapping.Count == 0)
        {
            return Sources;
        }

        // The most specific pattern wins: an exact id, then the longest prefix.
        var best = -1;
        var matches = new List<FeedSource>();
        foreach (var source in Sources)
        {
            if (!Mapping.TryGetValue(source.Name, out var patterns))
            {
                continue;
            }

            var score = patterns.Select(p => Score(p, packageId)).DefaultIfEmpty(-1).Max();
            if (score < 0 || score < best)
            {
                continue;
            }

            if (score > best)
            {
                best = score;
                matches.Clear();
            }

            matches.Add(source);
        }

        return matches;
    }

    private static int Score(string pattern, string id)
    {
        if (pattern.EndsWith('*'))
        {
            var prefix = pattern[..^1];
            return id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? prefix.Length : -1;
        }

        return string.Equals(pattern, id, StringComparison.OrdinalIgnoreCase) ? int.MaxValue : -1;
    }
}

/// <summary>
/// Reads NuGet.Config the way NuGet does: the user's config, then every NuGet.Config from the drive root
/// down to the project's folder (closer ones win; &lt;clear /&gt; drops what came before), with
/// disabledPackageSources, packageSourceCredentials (ClearTextPassword, %ENV% values, and on Windows the
/// encrypted Password) and packageSourceMapping. Credentials stay in memory only.
/// Stricter than NuGet in one thing: a login or an environment variable of this machine never goes to a server that
/// only the repository's NuGet.Config names.
/// </summary>
public sealed class NuGetConfigReader(string? userConfigPath = null, Func<string, string?>? environment = null)
{
    private static readonly string[] FileNames = ["nuget.config", "NuGet.config", "NuGet.Config"];

    private readonly string _userConfigPath = userConfigPath ?? DefaultUserConfigPath();
    private readonly Func<string, string?> _environment = environment ?? Environment.GetEnvironmentVariable;
    private readonly Dictionary<string, FeedSet> _cache = new(StringComparer.Ordinal);

    public static string DefaultUserConfigPath() => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NuGet", "NuGet.Config")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "NuGet", "NuGet.Config");

    /// <summary>The feeds for projects in this folder.</summary>
    public FeedSet ForDirectory(string directory)
    {
        var files = new List<string>();
        var chain = new List<string>();
        for (var dir = new DirectoryInfo(directory); dir is not null; dir = dir.Parent)
        {
            if (FindConfig(dir.FullName) is { } file)
            {
                chain.Add(file);
            }
        }

        if (File.Exists(_userConfigPath))
        {
            files.Add(_userConfigPath);
        }

        chain.Reverse();
        files.AddRange(chain.Where(f => !string.Equals(f, _userConfigPath, StringComparison.OrdinalIgnoreCase)));

        var key = string.Join("|", files);
        lock (_cache)
        {
            if (!_cache.TryGetValue(key, out var set))
            {
                set = Read(files);
                _cache[key] = set;
            }

            return set;
        }
    }

    /// <summary>Forgets the files read, so edits to NuGet.Config are seen by the next scan.</summary>
    public void ClearCache()
    {
        lock (_cache)
        {
            _cache.Clear();
        }
    }

    /// <summary>
    /// The feeds of a repository that isn't on this machine, from the text of its NuGet.Config files, the closest one last.
    /// A folder that only it names isn't opened.
    /// </summary>
    public FeedSet ForRepository(IReadOnlyList<(string Path, string Text)> configs)
    {
        ArgumentNullException.ThrowIfNull(configs);
        var texts = configs.ToDictionary(c => c.Path, c => c.Text, StringComparer.Ordinal);
        var set = Read([.. File.Exists(_userConfigPath) ? (string[])[_userConfigPath] : [], .. configs.Select(c => c.Path)], texts);
        return new FeedSet
        {
            Sources = [.. set.Sources.Select(s => s.IsLocal && !s.IsOwn ? s with { CredentialProblem = "it is a folder, and the repository isn't on this machine." } : s)],
            Mapping = set.Mapping,
            ConfigFiles = set.ConfigFiles,
        };
    }

    private static string? FindConfig(string dir)
    {
        foreach (var name in FileNames)
        {
            var path = Path.Combine(dir, name);
            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    private FeedSet Read(List<string> files, Dictionary<string, string>? texts = null)
    {
        // Every source declared, in order; a <clear/> in a later (closer) file forgets the earlier ones.
        var sources = new List<(string Name, string Url, string File)>();
        var disabled = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var credentials = new Dictionary<string, (Dictionary<string, string> Values, string File)>(StringComparer.OrdinalIgnoreCase);
        var ownHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mapping = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        // NuGet creates the user config with nuget.org in it when there is none: start from the same place.
        if (!File.Exists(_userConfigPath))
        {
            sources.Add(("nuget.org", "https://api.nuget.org/v3/index.json", string.Empty));
        }

        foreach (var file in files)
        {
            XDocument doc;
            try
            {
                doc = texts?.GetValueOrDefault(file) is { } text ? XDocument.Parse(text) : XDocument.Load(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
            {
                continue;
            }

            var root = doc.Root;
            if (root is null)
            {
                continue;
            }

            foreach (var element in root.Elements("packageSources").Elements())
            {
                if (element.Name.LocalName == "clear")
                {
                    sources.Clear();
                    continue;
                }

                if (element.Name.LocalName == "add" && Attr(element, "key") is { } name && Attr(element, "value") is { } url)
                {
                    sources.RemoveAll(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
                    sources.Add((name, url, file));
                    if (file == _userConfigPath && HostOf(Expand(url)) is { } host)
                    {
                        ownHosts.Add(host);
                    }
                }
            }

            foreach (var element in root.Elements("disabledPackageSources").Elements())
            {
                if (element.Name.LocalName == "clear")
                {
                    disabled.Clear();
                }
                else if (Attr(element, "key") is { } name)
                {
                    disabled[name] = string.Equals(Attr(element, "value"), "true", StringComparison.OrdinalIgnoreCase);
                }
            }

            foreach (var element in root.Elements("packageSourceCredentials").Elements())
            {
                var name = XmlConvert.DecodeName(element.Name.LocalName);
                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var add in element.Elements("add"))
                {
                    if (Attr(add, "key") is { } k && add.Attribute("value")?.Value is { } v)
                    {
                        values[k] = v;
                    }
                }

                credentials[name] = (values, file);
            }

            foreach (var element in root.Elements("packageSourceMapping").Elements())
            {
                if (element.Name.LocalName == "clear")
                {
                    mapping.Clear();
                }
                else if (element.Name.LocalName == "packageSource" && Attr(element, "key") is { } name)
                {
                    mapping[name] = element.Elements("package").Select(p => Attr(p, "pattern")).OfType<string>().ToList();
                }
            }
        }

        var feeds = new List<FeedSource>();
        foreach (var (name, url, file) in sources)
        {
            if (disabled.TryGetValue(name, out var off) && off)
            {
                continue;
            }

            var location = Expand(url);
            if (!location.Contains("://", StringComparison.Ordinal) && file.Length > 0 && !Path.IsPathRooted(location))
            {
                location = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, location));
            }

            var isWeb = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                        || HostOf(location) is not null;
            var trusted = !isWeb || file == _userConfigPath || IsTrusted(location, ownHosts);
            if (!trusted && location != url)
            {
                // Shown as written, so the value of the variable isn't on screen either.
                feeds.Add(new FeedSource(name, url, null, $"its address in {file} uses an environment variable of this machine, and the server isn't one of yours. {HowToTrust}"));
                continue;
            }

            var declared = credentials.TryGetValue(name, out var found) ? found : default;
            var (creds, problem, fromMachine) = CredentialsFor(name, declared.Values);
            if (creds is not null && !trusted && (fromMachine || declared.File != file))
            {
                feeds.Add(new FeedSource(name, location, null,
                    $"your login for {name} wasn't sent: {file} points it at {HostOf(location)}, which isn't one of your servers. {HowToTrust}"));
                continue;
            }

            feeds.Add(new FeedSource(name, location, creds, problem) { IsOwn = file == _userConfigPath });
        }

        return new FeedSet
        {
            Sources = feeds,
            Mapping = mapping.ToDictionary(m => m.Key, m => (IReadOnlyList<string>)m.Value, StringComparer.OrdinalIgnoreCase),
            ConfigFiles = files,
        };
    }

    private const string HowToTrust = "If you trust it, add it to your own NuGet.Config: dotnet nuget add source <address> --name <name>";

    private static string? HostOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) ? uri.Host : null;

    /// <summary>A server in the user's own NuGet.Config, or one whose owner can't be the repository's author.</summary>
    private static bool IsTrusted(string url, HashSet<string> ownHosts) =>
        HostOf(url) is { } host
        && (ownHosts.Contains(host)
            || host.Equals("api.nuget.org", StringComparison.OrdinalIgnoreCase)
            || host.Equals("nuget.pkg.github.com", StringComparison.OrdinalIgnoreCase)
            || AzureArtifactsCredentialProvider.IsAzureArtifacts(new Uri(url)));

    /// <summary>FromMachine: the login needs something the config file itself doesn't have (an environment variable).</summary>
    private (FeedCredentials? Credentials, string? Problem, bool FromMachine) CredentialsFor(string source, Dictionary<string, string>? values)
    {
        // Like NuGet: NuGetPackageSourceCredentials_<name>="Username=...;Password=..." wins over the config.
        var fromEnv = _environment($"NuGetPackageSourceCredentials_{source}");
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            var parts = fromEnv.Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Split('=', 2))
                .Where(p => p.Length == 2)
                .ToDictionary(p => p[0].Trim(), p => p[1], StringComparer.OrdinalIgnoreCase);
            if (parts.TryGetValue("Password", out var envPassword))
            {
                return (new FeedCredentials(parts.GetValueOrDefault("Username") ?? "user", envPassword), null, true);
            }
        }

        if (values is null)
        {
            return (null, null, false);
        }

        var username = values.TryGetValue("Username", out var u) ? Expand(u) : "user";
        var fromMachine = u is not null && username != u;
        if (values.TryGetValue("ClearTextPassword", out var clear))
        {
            return (new FeedCredentials(username, Expand(clear)), null, fromMachine || Expand(clear) != clear);
        }

        if (values.TryGetValue("Password", out var encrypted))
        {
            if (!OperatingSystem.IsWindows())
            {
                return (null, "The password in NuGet.Config is encrypted, which only works on Windows. Use ClearTextPassword (e.g. %MY_FEED_PAT%) instead.", false);
            }

            try
            {
                return (new FeedCredentials(username, WindowsDataProtection.UnprotectNuGetPassword(encrypted)), null, fromMachine);
            }
            catch (Exception ex) when (ex is FormatException or InvalidOperationException)
            {
                return (null, "The encrypted password in NuGet.Config couldn't be read (it only works for the Windows user that saved it).", false);
            }
        }

        return (null, null, false);
    }

    /// <summary>Replaces %NAME% with environment variables, as NuGet does for config values.</summary>
    private string Expand(string value)
    {
        if (!value.Contains('%', StringComparison.Ordinal))
        {
            return value;
        }

        var result = new StringBuilder();
        var i = 0;
        while (i < value.Length)
        {
            var start = value.IndexOf('%', i);
            var end = start < 0 ? -1 : value.IndexOf('%', start + 1);
            if (start < 0 || end < 0)
            {
                result.Append(value, i, value.Length - i);
                break;
            }

            result.Append(value, i, start - i);
            var name = value[(start + 1)..end];
            if (name.Length > 0 && _environment(name) is { } env)
            {
                result.Append(env);
            }
            else
            {
                result.Append(value, start, end - start + 1);
            }

            i = end + 1;
        }

        return result.ToString();
    }

    private static string? Attr(XElement element, string name) =>
        element.Attribute(name)?.Value is { } v && v.Trim().Length > 0 ? v.Trim() : null;
}
