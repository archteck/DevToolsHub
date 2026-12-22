using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Repos.Core;

/// <summary>A place where the code reads a setting.</summary>
/// <param name="Key">The full key, "Books:Store:Url". Empty for the whole configuration.</param>
/// <param name="Below">Everything under the key is read too: a list, or a section the code hands to something else.</param>
/// <param name="Reason">What the code does with it, and what happens without a value.</param>
public sealed record SettingRead(string Key, bool Below, SettingNeed Need, string Reason, string File, int Line);

/// <summary>What the code says about a key of the files.</summary>
public enum SettingUse
{
    Read,

    /// <summary>ASP.NET Core, the host or a package reads it by itself.</summary>
    DotNet,

    /// <summary>Something in the code may read it: never shown as unused.</summary>
    Unknown,

    /// <summary>Nothing in the project, or in the ones it references, reads it.</summary>
    NotFound,
}

/// <param name="Reads">The places that read it, when there are any.</param>
public sealed record SettingUseInfo(SettingUse Use, string Reason, IReadOnlyList<SettingRead> Reads);

/// <summary>
/// The settings a project reads: <c>IConfiguration</c>, connection strings and the classes its sections are bound to.
/// It only reads the source, and what the source doesn't settle is never called missing or unused.
/// </summary>
public sealed partial class CodeSettings
{
    private readonly List<SettingRead> _dynamic;
    private readonly HashSet<string> _literals;
    private readonly HashSet<string> _followed;
    private readonly HashSet<string> _packages;
    private readonly string? _notAnApp;

    internal CodeSettings(IReadOnlyList<SettingRead> reads, List<SettingRead> dynamic, HashSet<string> literals, HashSet<string> followed,
        HashSet<string> packages, IReadOnlyList<string> notices, string? notAnApp)
    {
        Reads = reads;
        _dynamic = dynamic;
        _literals = literals;
        _followed = followed;
        _packages = packages;
        Notices = notices;
        _notAnApp = notAnApp;
    }

    /// <summary>What an app that only has these reads would show.</summary>
    public static CodeSettings FromReads(IReadOnlyList<SettingRead> reads) => new(reads, [], [], [], [], [], null);

    public IReadOnlyList<SettingRead> Reads { get; }

    /// <summary>What couldn't be followed, and where else values may come from.</summary>
    public IReadOnlyList<string> Notices { get; }

    /// <summary>The keys the matrix gives a row: the ones known in full.</summary>
    public IReadOnlyList<CodeSetting> Settings =>
        [.. Reads.Where(r => r.Key.Length > 0).GroupBy(r => r.Key, StringComparer.OrdinalIgnoreCase).Select(g => new CodeSetting(g.First().Key, g.Max(r => r.Need)))];

    /// <summary>The project whose settings a file has: the one in its folder, or the nearest above it.</summary>
    public static string? ProjectOf(string settingsFile)
    {
        for (var folder = Path.GetDirectoryName(Path.GetFullPath(settingsFile)); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            try
            {
                if (Directory.GetFiles(folder, "*.csproj") is [var project, ..])
                {
                    return project;
                }

                if (Path.Exists(Path.Combine(folder, ".git")))
                {
                    return null;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>Reads the code of a project and of the ones it references. Null when it is a .NET Framework project.</summary>
    public static CodeSettings? Scan(string project, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        var projects = EndpointProject.Load(project, cancellationToken);
        return projects[0].IsSdkStyle ? new SettingReader(projects, cancellationToken).Run() : null;
    }

    /// <summary>Who reads a key that is in a file.</summary>
    public SettingUseInfo Of(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var reads = Reads.Where(r => IsSameOrBelow(r.Key, key) || (r.Below && r.Key.Length > 0 && IsSameOrBelow(key, r.Key))).ToList();
        if (reads.Count > 0)
        {
            return new(SettingUse.Read, string.Empty, reads);
        }

        if (HostReader(key) is { } reader)
        {
            return new(SettingUse.DotNet, reader, []);
        }

        var may = _dynamic.Where(d => d.Key.Length == 0 || IsSameOrBelow(key, d.Key)).ToList();
        if (may.Count > 0)
        {
            return new(SettingUse.Unknown, may[0].Reason, may);
        }

        // Its name in a string: code left out of the build (#if), a package that gets the name, an attribute.
        var parts = key.Split(':');
        var name = parts.Last(p => !p.All(char.IsAsciiDigit) || p == parts[0]);
        var named = _literals.Contains(name) ? name : Enumerable.Range(1, parts.Length).Select(n => string.Join(':', parts[..n]))
            .FirstOrDefault(s => _literals.Contains(s) && !_followed.Contains(s));
        if (named is not null)
        {
            return new(SettingUse.Unknown, $"The code has the text \"{named}\", but not in a place where it surely reads this setting.", []);
        }

        return _notAnApp is not null
            ? new(SettingUse.Unknown, _notAnApp, [])
            : new(SettingUse.NotFound, "No code reads it, in this project or the ones it references. A package could still read it by itself.", []);
    }

    /// <summary>True when <paramref name="key"/> is the section <paramref name="section"/> or something in it.</summary>
    private static bool IsSameOrBelow(string key, string section) =>
        key.StartsWith(section, StringComparison.OrdinalIgnoreCase) && (key.Length == section.Length || section.Length == 0 || key[section.Length] == ':');

    private static readonly HashSet<string> s_host = new(StringComparer.OrdinalIgnoreCase)
    {
        "$schema", "Logging", "AllowedHosts", "Kestrel", "Metrics", "urls", "http_ports", "https_ports", "https_port", "DetailedErrors", "environment", "contentRoot",
        "webroot", "applicationName", "captureStartupErrors", "suppressStatusMessages", "preventHostingStartup", "hostingStartupAssemblies",
        "hostingStartupExcludeAssemblies", "shutdownTimeoutSeconds", "hostBuilder", "staticWebAssets", "ForwardedHeaders_Enabled", "iisSettings",
    };

    // Sections a package reads with nothing in the code that names them.
    private static readonly (string Section, string Package)[] s_packageSections =
    [
        ("ApplicationInsights", "Microsoft.ApplicationInsights"), ("NLog", "NLog"), ("FeatureManagement", "Microsoft.FeatureManagement"),
        ("feature_management", "Microsoft.FeatureManagement"), ("HealthChecksUI", "AspNetCore.HealthChecks.UI"), ("Azure:SignalR", "Microsoft.Azure.SignalR"),
        ("OTEL", "OpenTelemetry"), ("Aspire", "Aspire."),
    ];

    private string? HostReader(string key)
    {
        var first = key.Split(':')[0];
        if (s_host.Contains(first) || IsSameOrBelow(key, "Authentication:Schemes") || key.Equals("Authentication:DefaultScheme", StringComparison.OrdinalIgnoreCase))
        {
            return first == "$schema" ? "Only for the editor: it says which schema the file follows." : "ASP.NET Core or the .NET host reads it by itself.";
        }

        foreach (var (section, package) in s_packageSections)
        {
            if ((IsSameOrBelow(key, section) || (section == "OTEL" && first.StartsWith("OTEL_", StringComparison.OrdinalIgnoreCase)))
                && _packages.Any(p => p.StartsWith(package, StringComparison.OrdinalIgnoreCase)))
            {
                return $"The package {_packages.First(p => p.StartsWith(package, StringComparison.OrdinalIgnoreCase))} reads it by itself.";
            }
        }

        return null;
    }

    /// <summary>
    /// The keys this machine sets for Development outside the files: user secrets and the environment variables of
    /// launchSettings.json. Only the names are kept.
    /// </summary>
    /// <param name="secretsRoot">The folder of the user secrets of the current user.</param>
    public static IReadOnlySet<string> ThisMachine(string project, string? secretsRoot)
    {
        ArgumentNullException.ThrowIfNull(project);
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var id = XDocument.Load(project).Descendants().FirstOrDefault(e => e.Name.LocalName == "UserSecretsId")?.Value.Trim();
            if (secretsRoot is not null && id is { Length: > 0 } && id is not "." and not ".." && id.IndexOfAny(['/', '\\', ':', '$']) < 0
                && Path.Combine(secretsRoot, id, "secrets.json") is var secrets && File.Exists(secrets))
            {
                keys.UnionWith(SettingsFlattener.Flatten(File.ReadAllText(secrets)).Entries.Select(e => e.Key));
            }

            var launch = Path.Combine(Path.GetDirectoryName(project)!, "Properties", "launchSettings.json");
            if (File.Exists(launch))
            {
                keys.UnionWith(LaunchSettings.Parse(File.ReadAllText(launch)).Profiles.SelectMany(p => p.EnvironmentVariables)
                    .Select(v => v.Key.Replace("__", ":", StringComparison.Ordinal)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or JsonException or FormatException or InvalidOperationException)
        {
            // It only softens what the matrix says: without it, a key shows as not in the files.
        }

        return keys;
    }

    [GeneratedRegex("""(?<!\\)"([^"\\\r\n]{1,200})"(?!")""")]
    internal static partial Regex LiteralPattern { get; }
}
