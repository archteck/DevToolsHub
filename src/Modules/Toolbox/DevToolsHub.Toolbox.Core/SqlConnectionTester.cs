using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Microsoft.Data.SqlClient;

namespace DevToolsHub.Toolbox.Core;

/// <summary>One thing a connection test found out: "Server", "sql01".</summary>
public sealed record SqlFact(string Key, string Value);

/// <summary>What a connection test found: facts about the server on success, the error and a hint otherwise.</summary>
public sealed record SqlTestResult(
    bool Success,
    TimeSpan Elapsed,
    IReadOnlyList<SqlFact> Facts,
    string? Error,
    int? ErrorNumber,
    string? Hint);

/// <summary>Opens a SQL Server connection with Microsoft.Data.SqlClient and reads who and where it landed.</summary>
public static class SqlConnectionTester
{
    public const int DefaultTimeoutSeconds = 15;

    private const string AboutQuery = """
        SELECT CAST(SERVERPROPERTY('ServerName') AS nvarchar(256)),
               CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(128)),
               CAST(SERVERPROPERTY('ProductLevel') AS nvarchar(128)),
               CAST(SERVERPROPERTY('Edition') AS nvarchar(256)),
               DB_NAME(),
               SUSER_SNAME(),
               USER_NAME(),
               @@VERSION
        """;

    private const string ConnectionQuery = """
        SELECT net_transport, auth_scheme, encrypt_option, CAST(local_tcp_port AS nvarchar(10))
        FROM sys.dm_exec_connections WHERE session_id = @@SPID
        """;

    /// <summary>
    /// The connection string the test uses: the given one with its own timeout, no pooling (each test is a fresh
    /// login) and an application name, so the session is easy to spot on the server.
    /// </summary>
    public static string Prepare(string connectionString, int timeoutSeconds)
    {
        var builder = new SqlConnectionStringBuilder(connectionString)
        {
            ConnectTimeout = Math.Clamp(timeoutSeconds, 1, 300),
            Pooling = false,
        };
        if (string.IsNullOrEmpty(builder.ApplicationName) || builder.ApplicationName == "Framework Microsoft SqlClient Data Provider"
            || builder.ApplicationName == "Core Microsoft SqlClient Data Provider")
        {
            builder.ApplicationName = "DevToolsHub connection test";
        }

        return builder.ConnectionString;
    }

    public static async Task<SqlTestResult> TestAsync(string connectionString, int timeoutSeconds = DefaultTimeoutSeconds, CancellationToken cancellationToken = default)
    {
        string prepared;
        try
        {
            prepared = Prepare(connectionString, timeoutSeconds);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or KeyNotFoundException or InvalidOperationException)
        {
            return new SqlTestResult(false, TimeSpan.Zero, [], ex.Message, null, "SqlClient can't read this connection string. Check the keywords and the ; between them.");
        }

        var watch = Stopwatch.StartNew();
        try
        {
            await using var connection = new SqlConnection(prepared);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var opened = watch.Elapsed;
            var facts = new List<SqlFact>
            {
                new("Connected in", string.Create(CultureInfo.InvariantCulture, $"{opened.TotalMilliseconds:0} ms")),
            };

            await using (var command = new SqlCommand(AboutQuery, connection) { CommandTimeout = Math.Clamp(timeoutSeconds, 1, 300) })
            await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    Add(facts, "Server", reader, 0);
                    var version = reader.IsDBNull(1) ? null : reader.GetString(1);
                    var level = reader.IsDBNull(2) ? null : reader.GetString(2);
                    if (version is not null)
                    {
                        facts.Add(new("Version", $"{ProductName(version)} · {version}{(level is null ? string.Empty : " " + level)}"));
                    }

                    Add(facts, "Edition", reader, 3);
                    Add(facts, "Database", reader, 4);
                    Add(facts, "Login", reader, 5);
                    Add(facts, "Database user", reader, 6);
                }
            }

            try
            {
                await using var command = new SqlCommand(ConnectionQuery, connection) { CommandTimeout = Math.Clamp(timeoutSeconds, 1, 300) };
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    Add(facts, "Transport", reader, 0);
                    Add(facts, "Authentication", reader, 1);
                    if (!reader.IsDBNull(2))
                    {
                        facts.Add(new("Encrypted", reader.GetString(2) == "TRUE" ? "Yes" : "No"));
                    }

                    Add(facts, "Server port", reader, 3);
                }
            }
            catch (SqlException)
            {
                // sys.dm_exec_connections needs VIEW SERVER STATE; without it the rest is still worth showing.
            }

            var client = typeof(SqlConnection).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];
            facts.Add(new("Client", "Microsoft.Data.SqlClient " + client));
            return new SqlTestResult(true, watch.Elapsed, facts, null, null, null);
        }
        catch (SqlException ex)
        {
            return new SqlTestResult(false, watch.Elapsed, [], ex.Message, ex.Number, HintFor(ex.Number, ex.Message));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new SqlTestResult(false, watch.Elapsed, [], "Stopped.", null, null);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException or PlatformNotSupportedException)
        {
            return new SqlTestResult(false, watch.Elapsed, [], ex.Message, null, HintFor(0, ex.Message));
        }
    }

    private static void Add(List<SqlFact> facts, string name, SqlDataReader reader, int column)
    {
        if (!reader.IsDBNull(column))
        {
            var value = reader.GetValue(column).ToString();
            if (!string.IsNullOrEmpty(value))
            {
                facts.Add(new(name, value));
            }
        }
    }

    /// <summary>The marketing name of a SQL Server version: "16.0.4135.4" is SQL Server 2022.</summary>
    public static string ProductName(string version)
    {
        ArgumentNullException.ThrowIfNull(version);
        var dot = version.IndexOf('.', StringComparison.Ordinal);
        var major = int.TryParse(dot < 0 ? version : version[..dot], NumberStyles.None, CultureInfo.InvariantCulture, out var m) ? m : 0;
        return major switch
        {
            17 => "SQL Server 2025",
            16 => "SQL Server 2022",
            15 => "SQL Server 2019",
            14 => "SQL Server 2017",
            13 => "SQL Server 2016",
            12 => "SQL Server 2014 (out of support)",
            11 => "SQL Server 2012 (out of support)",
            10 => "SQL Server 2008 (out of support)",
            _ => "SQL Server",
        };
    }

    /// <summary>What usually causes an error, in words a developer can act on.</summary>
    public static string? HintFor(int number, string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.Contains("certificate chain", StringComparison.OrdinalIgnoreCase) || message.Contains("not trusted", StringComparison.OrdinalIgnoreCase)
            || (message.Contains("certificate", StringComparison.OrdinalIgnoreCase) && message.Contains("SSL", StringComparison.OrdinalIgnoreCase)))
        {
            return "The server's certificate isn't trusted by this computer. SqlClient encrypts by default: install a certificate the client trusts on the server, "
                   + "or, for a dev or internal server only, add TrustServerCertificate=True (or Encrypt=False).";
        }

        if (message.Contains("authentication provider", StringComparison.OrdinalIgnoreCase) || message.Contains("Active Directory", StringComparison.OrdinalIgnoreCase))
        {
            return "Entra ID (Active Directory) sign-in needs the Microsoft.Data.SqlClient.Extensions.Azure package, which DevToolsHub doesn't ship. Test with a SQL login or Windows authentication.";
        }

        return number switch
        {
            18456 => "Login failed: wrong login or password, the login is disabled, SQL logins are off on the server (Windows-only mode), or the login has no access to the database named. "
                     + "With Integrated Security under IIS the login is the app pool identity (IIS APPPOOL\\<pool>, or DOMAIN\\MACHINE$ on another server), not you.",
            18452 => "Windows authentication from a computer or account the server's domain doesn't trust. Use a SQL login, or run from a domain-joined machine.",
            18470 => "The login is disabled on the server.",
            18486 => "The login is locked out after too many failed attempts.",
            18487 or 18488 => "The login's password has expired or must be changed before it can be used.",
            4060 => "The server was reached and the login works, but the database can't be opened: check its name, that it is online, and that the login has a user in it.",
            4064 => "The login's default database can't be opened. Name a database (Initial Catalog) or fix the default database of the login.",
            53 or 40 or 2 => "The server wasn't reached: check the server name, that SQL Server runs and allows remote TCP connections, and the firewall (port 1433, or the instance's port).",
            26 => "The named instance wasn't found: the SQL Server Browser service (UDP 1434) answers for instances. Start it, or give the port: server,port.",
            -2 or 258 => "Timed out: the server is slow to answer, the port is blocked by a firewall, or the name resolves to the wrong address. A larger timeout tells the two apart.",
            11001 => "The server name doesn't resolve: check the spelling and DNS.",
            10060 or 10061 => "Nothing listens on that address and port: SQL Server isn't running there, TCP/IP is off in SQL Server Configuration Manager, or a firewall blocks it.",
            233 or 10054 => "The server closed the connection during login: often an encryption mismatch (Encrypt / TLS version) or a server that allows a limited number of connections.",
            _ => null,
        };
    }
}
