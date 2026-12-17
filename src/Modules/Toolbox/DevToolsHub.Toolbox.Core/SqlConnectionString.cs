using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using System.Text.Encodings.Web;

namespace DevToolsHub.Toolbox.Core;

/// <summary>One keyword of a connection string, under its usual SqlClient name.</summary>
public sealed record ConnectionPart(string Name, string Value, string? Note, bool IsSecret, bool IsKnown);

public sealed record ConnectionStringInfo(
    IReadOnlyList<ConnectionPart> Parts,
    IReadOnlyList<string> Warnings,
    string Normalized,
    string? Error)
{
    public bool Success => Error is null;
}

/// <summary>
/// Reads a SQL Server connection string (Microsoft.Data.SqlClient / System.Data.SqlClient keywords and their
/// synonyms), explains it and points out the usual mistakes. Nothing connects to a server.
/// </summary>
public static class SqlConnectionString
{
    private static readonly (string Canonical, string[] Synonyms, string Note)[] s_known =
    [
        ("Data Source", ["data source", "server", "address", "addr", "network address"], "The server: host, host\\instance or host,port"),
        ("Initial Catalog", ["initial catalog", "database"], "The database"),
        ("Integrated Security", ["integrated security", "trusted_connection"], "Windows login of the process (the app pool identity under IIS)"),
        ("User ID", ["user id", "uid", "user", "user name", "username"], "SQL login"),
        ("Password", ["password", "pwd"], "SQL password"),
        ("Authentication", ["authentication"], "Entra ID modes: Active Directory Default, Managed Identity..."),
        ("Encrypt", ["encrypt"], "Microsoft.Data.SqlClient 4+ defaults to True (Mandatory)"),
        ("TrustServerCertificate", ["trustservercertificate", "trust server certificate"], "Accept any server certificate: dev only"),
        ("MultipleActiveResultSets", ["multipleactiveresultsets", "multiple active result sets"], "MARS"),
        ("Connect Timeout", ["connect timeout", "connection timeout", "timeout"], "Seconds to wait for the connection"),
        ("Command Timeout", ["command timeout"], "Default seconds for each command"),
        ("Application Name", ["application name", "app"], "Shown in sys.dm_exec_sessions and Profiler"),
        ("ApplicationIntent", ["applicationintent", "application intent"], "ReadOnly sends reads to an Always On secondary"),
        ("MultiSubnetFailover", ["multisubnetfailover", "multi subnet failover"], "Faster failover for Always On listeners"),
        ("Persist Security Info", ["persist security info", "persistsecurityinfo"], "Keeps the password readable on the connection"),
        ("Pooling", ["pooling"], "Connection pooling (on by default)"),
        ("Min Pool Size", ["min pool size", "minpoolsize"], null!),
        ("Max Pool Size", ["max pool size", "maxpoolsize"], "Default 100"),
        ("Workstation ID", ["workstation id", "wsid"], null!),
        ("Failover Partner", ["failover partner"], "Database mirroring partner"),
        ("AttachDbFilename", ["attachdbfilename", "extended properties", "initial file name"], "A .mdf file attached at connect time"),
        ("Column Encryption Setting", ["column encryption setting"], "Always Encrypted"),
        ("Packet Size", ["packet size"], null!),
        ("Load Balance Timeout", ["load balance timeout", "connection lifetime"], null!),
        ("Current Language", ["current language", "language"], null!),
        ("ConnectRetryCount", ["connectretrycount", "connect retry count"], null!),
        ("ConnectRetryInterval", ["connectretryinterval", "connect retry interval"], null!),
        ("Host Name In Certificate", ["host name in certificate", "hostnameincertificate"], "Name the server's certificate must have"),
        ("Server SPN", ["server spn", "serverspn"], null!),
        ("Enlist", ["enlist"], null!),
        ("Replication", ["replication"], null!),
        ("Transaction Binding", ["transaction binding"], null!),
        ("Type System Version", ["type system version"], null!),
        ("User Instance", ["user instance"], null!),
        ("IPAddressPreference", ["ipaddresspreference", "ip address preference"], null!),
        ("Pool Blocking Period", ["pool blocking period", "poolblockingperiod"], null!),
        ("Context Connection", ["context connection"], null!),
    ];

    private static readonly JsonSerializerOptions s_json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static ConnectionStringInfo Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new ConnectionStringInfo([], [], string.Empty, null);
        }

        var builder = new DbConnectionStringBuilder();
        try
        {
            builder.ConnectionString = Unwrap(text.Trim());
        }
        catch (ArgumentException ex)
        {
            return new ConnectionStringInfo([], [], string.Empty, "Not a connection string: " + ex.Message);
        }

        var parts = new List<ConnectionPart>();
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        foreach (string key in builder.Keys)
        {
            var value = Convert.ToString(builder[key], CultureInfo.InvariantCulture) ?? string.Empty;
            var known = s_known.FirstOrDefault(k => k.Synonyms.Contains(key.Trim(), StringComparer.OrdinalIgnoreCase));
            var name = known.Canonical ?? key.Trim();
            if (!seen.TryAdd(name, value))
            {
                warnings.Add($"{name} is set twice (as two different keywords); the last one wins.");
                parts.RemoveAll(p => p.Name == name);
            }

            seen[name] = value;
            parts.Add(new ConnectionPart(name, value, known.Note, name == "Password", known.Canonical is not null));
        }

        foreach (var unknown in parts.Where(p => !p.IsKnown))
        {
            warnings.Add($"'{unknown.Name}' isn't a SQL Server keyword: SqlClient will refuse the connection string.");
        }

        AddWarnings(seen, warnings);
        var normalized = string.Join(';', parts.Select(p => p.Name + "=" + Quote(p.Value)));
        return new ConnectionStringInfo(parts, warnings, normalized, null);
    }

    /// <summary>The same connection string as an appsettings.json fragment: "ConnectionStrings": { "name": "..." }.</summary>
    public static string ToAppSettingsJson(string name, string connectionString) =>
        "\"ConnectionStrings\": {\n  " + JsonSerializer.Serialize(name, s_json) + ": " + JsonSerializer.Serialize(connectionString, s_json) + "\n}";

    /// <summary>A &lt;connectionStrings&gt; entry for web.config (classic ASP.NET or IIS).</summary>
    public static string ToWebConfig(string name, string connectionString) =>
        $"<add name=\"{Xml(name)}\" connectionString=\"{Xml(connectionString)}\" providerName=\"Microsoft.Data.SqlClient\" />";

    /// <summary>Shows the string with the password replaced by ****.</summary>
    public static string Masked(ConnectionStringInfo info) =>
        string.Join(';', info.Parts.Select(p => p.Name + "=" + (p.IsSecret && p.Value.Length > 0 ? "****" : Quote(p.Value))));

    private static void AddWarnings(Dictionary<string, string> s, List<string> warnings)
    {
        var integrated = s.TryGetValue("Integrated Security", out var i) && IsTrue(i);
        var hasUser = s.ContainsKey("User ID");
        if (!s.TryGetValue("Data Source", out var server) || server.Length == 0)
        {
            warnings.Add("No server (Data Source / Server).");
        }
        else if (server.Contains(':', StringComparison.Ordinal) && !server.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase)
                 && !server.StartsWith("np:", StringComparison.OrdinalIgnoreCase) && !server.StartsWith("lpc:", StringComparison.OrdinalIgnoreCase)
                 && !server.StartsWith("admin:", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add($"'{server}': SQL Server takes the port after a comma (host,1433), not a colon.");
        }

        if (integrated && hasUser)
        {
            warnings.Add("Integrated Security and User ID together: the Windows login is used and User ID / Password are ignored.");
        }

        if (!integrated && !hasUser && !s.ContainsKey("Authentication"))
        {
            warnings.Add("No login: add Integrated Security=True (Windows), User ID and Password, or Authentication.");
        }

        if (integrated)
        {
            warnings.Add("Under IIS, Integrated Security logs in as the app pool identity (IIS APPPOOL\\<pool>), not as you.");
        }

        var encrypt = s.TryGetValue("Encrypt", out var e) ? e : null;
        var trust = s.TryGetValue("TrustServerCertificate", out var t) && IsTrue(t);
        if (encrypt is null && !trust)
        {
            warnings.Add("No Encrypt: Microsoft.Data.SqlClient 4+ encrypts by default, so a server with a self-signed certificate fails with " +
                         "\"The certificate chain was issued by an authority that is not trusted\". Use a trusted certificate, or TrustServerCertificate=True on dev.");
        }

        if (trust)
        {
            warnings.Add("TrustServerCertificate=True accepts any certificate, so a man in the middle isn't detected: keep it for dev servers.");
        }

        if (s.TryGetValue("Password", out var p) && p.Length > 0)
        {
            warnings.Add("Has a password: keep it out of appsettings.json in the repository (user secrets, a pipeline secret variable or Key Vault).");
        }

        if (s.TryGetValue("Persist Security Info", out var psi) && IsTrue(psi))
        {
            warnings.Add("Persist Security Info=True lets code read the password back from the open connection.");
        }

        if (s.TryGetValue("Data Source", out var ds) && ds.Contains(".database.windows.net", StringComparison.OrdinalIgnoreCase)
            && s.TryGetValue("Encrypt", out var enc) && !IsTrue(enc) && !enc.Equals("Mandatory", StringComparison.OrdinalIgnoreCase)
            && !enc.Equals("Strict", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add("Azure SQL needs Encrypt=True.");
        }
    }

    /// <summary>Takes the string out of a pasted JSON value or C# literal ("...") if it is one.</summary>
    private static string Unwrap(string text)
    {
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"')
        {
            try
            {
                return JsonSerializer.Deserialize<string>(text, s_json) ?? text;
            }
            catch (JsonException)
            {
                return text[1..^1];
            }
        }

        if (text.StartsWith("@\"", StringComparison.Ordinal) && text.EndsWith('"'))
        {
            return text[2..^1].Replace("\"\"", "\"", StringComparison.Ordinal);
        }

        return text;
    }

    private static bool IsTrue(string value) =>
        value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("yes", StringComparison.OrdinalIgnoreCase)
        || value.Equals("sspi", StringComparison.OrdinalIgnoreCase);

    private static string Quote(string value) =>
        value.IndexOfAny([';', '=', '\'', '"']) >= 0 || value != value.Trim()
            ? value.Contains('\'', StringComparison.Ordinal) ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : "'" + value + "'"
            : value;

    private static string Xml(string value) =>
        value.Replace("&", "&amp;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);
}
