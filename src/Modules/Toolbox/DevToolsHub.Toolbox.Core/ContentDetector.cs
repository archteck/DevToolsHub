using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DevToolsHub.Toolbox.Core;

/// <summary>A tool that fits a piece of text or a file, and why ("a JWT", "an EF Core log").</summary>
public sealed record ContentMatch(string ToolId, string What);

/// <summary>
/// Guesses which tool a piece of text or a file is for, best first, so "paste anything" and
/// "drop anything" open the right tool. Only looks at the content: nothing leaves the machine.
/// </summary>
public static partial class ContentDetector
{
    private const int MaxTextFile = 8 * 1024 * 1024;
    private static readonly JsonDocumentOptions s_json = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private static readonly string[] s_appSettingsKeys =
        ["Logging", "ConnectionStrings", "AllowedHosts", "Kestrel", "Serilog", "AzureAd", "ApplicationInsights", "Authentication", "HealthChecks"];

    private static readonly string[] s_connectionKeys =
        ["server", "data source", "initial catalog", "database", "user id", "uid", "integrated security", "trusted_connection", "addr", "address"];

    public static IReadOnlyList<ContentMatch> Detect(string? text)
    {
        var t = text?.Trim() ?? string.Empty;
        if (t.Length == 0)
        {
            return [];
        }

        var found = new List<ContentMatch>();
        var oneLine = !t.Contains('\n', StringComparison.Ordinal);

        if (oneLine && Path.IsPathFullyQualified(t.Trim('"')) && File.Exists(t.Trim('"')))
        {
            return ForFile(t.Trim('"'));
        }

        if (oneLine && Jwt().IsMatch(t.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? t[7..].Trim() : t))
        {
            return [new("jwt", "a JWT")];
        }

        if (t.StartsWith("-----BEGIN ", StringComparison.Ordinal))
        {
            return [new("certificates", "a PEM certificate or key")];
        }

        if (oneLine && Guid.TryParse(t, out _))
        {
            return [new("guids", "a GUID")];
        }

        if (oneLine && (t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || t.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            found.Add(new("url-parser", "a URL"));
            found.Add(new("text-encoder", "a URL"));
            return found;
        }

        if (t[0] == '{' && !oneLine && JsonLogs.Looks(t))
        {
            return [new("json-logs", "JSON log lines"), new("text-tools", "text")];
        }

        var textLog = !oneLine && TextLogFormat.Looks(t);
        if (t[0] is '{' or '[' && !textLog)
        {
            DetectJson(t, found);
            return found;
        }

        if (t[0] == '<')
        {
            DetectXml(t, found);
            return found;
        }

        if (textLog)
        {
            found.Add(new("json-logs", "a text log"));
        }

        if (StackTraceParser.Looks(t))
        {
            found.Add(new("stack-trace", "a .NET stack trace"));
            found.Add(new("text-tools", "text"));
            return found;
        }

        if (EfLog().IsMatch(t) || t.Contains("sp_executesql", StringComparison.OrdinalIgnoreCase) || SqlStatement().IsMatch(t))
        {
            if (CreateTable().IsMatch(t))
            {
                found.Add(new("sql-to-csharp", "a CREATE TABLE script"));
            }

            found.Add(new("sql-formatter", EfLog().IsMatch(t) ? "an EF Core log" : "SQL"));
            found.Add(new("text-tools", "text"));
            return found;
        }

        if (textLog)
        {
            found.Add(new("text-tools", "text"));
            found.Add(new("text-diff", "text"));
            return found;
        }

        if (oneLine && LooksLikeConnectionString(t))
        {
            return [new("sql-connection-string", "a connection string")];
        }

        if (oneLine && DetectNumberOrDate(t, found))
        {
            return found;
        }

        if (oneLine && t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length is >= 5 and <= 7 && CronExpression.Parse(t).Cron is not null)
        {
            return [new("cron", "a cron expression")];
        }

        if (!t.Contains(' ', StringComparison.Ordinal) && DetectBase64(t, found))
        {
            return found;
        }

        if (oneLine && (PercentEscape().IsMatch(t) || HtmlEntity().IsMatch(t) || UnicodeEscape().IsMatch(t)))
        {
            found.Add(new("text-encoder", "escaped text"));
        }

        if (!oneLine && JsonTable.Looks(t))
        {
            found.Add(new("json-table", "a table"));
        }

        if (!oneLine && LooksLikeYaml(t))
        {
            found.Add(new("json-yaml", "YAML"));
        }

        if (!oneLine && KeyValueLines().Count(t) >= 2)
        {
            found.Add(new("appsettings", "flat settings (key=value)"));
        }

        found.Add(new("text-tools", "text"));
        if (!oneLine)
        {
            found.Add(new("text-diff", "text"));
        }

        found.Add(new("hashes", "text"));
        return found;
    }

    /// <summary>The tools for a file, by its name and, for text files, by what is in it.</summary>
    public static IReadOnlyList<ContentMatch> ForFile(string path)
    {
        var name = Path.GetFileName(path);
        var extension = Path.GetExtension(path).ToUpperInvariant();
        switch (extension)
        {
            case ".DLL" or ".EXE":
                return [new("assembly-info", "a .NET assembly"), new("hashes", "a file"), new("base64-file", "a file")];
            case ".PFX" or ".P12" or ".CER" or ".CRT" or ".PEM" or ".DER":
                return [new("certificates", "a certificate"), new("hashes", "a file")];
            case ".HTTP" or ".REST":
                return [new("http-file", "an .http file"), new("text-diff", "a text file")];
            case ".LOG" or ".TXT" when LogFile(path, JsonLogs.Looks) || LogFile(path, TextLogFormat.Looks):
                return [new("json-logs", "a log"), new("text-diff", "a text file")];
            case ".JSON" when LogFile(path, JsonLogs.Looks):
                return [new("json-logs", "JSON log lines"), new("text-diff", "a text file")];
            case ".JSON":
                return name.StartsWith("appsettings", StringComparison.OrdinalIgnoreCase)
                       || name.StartsWith("secrets", StringComparison.OrdinalIgnoreCase)
                       || name.Equals("local.settings.json", StringComparison.OrdinalIgnoreCase)
                    ? [new("appsettings", "a settings file"), new("json-formatter", "JSON"), new("text-diff", "a text file")]
                    : [new("json-formatter", "JSON"), new("json-to-csharp", "JSON"), new("appsettings", "JSON"), new("text-diff", "a text file")];
            case ".CONFIG":
                return [new("web-config-transform", IsTransformName(name) ? "a config transform" : "a .config file"), new("xml", "XML"), new("text-diff", "a text file")];
            case ".XML" or ".CSPROJ" or ".VBPROJ" or ".FSPROJ" or ".PROPS" or ".TARGETS" or ".RESX" or ".NUSPEC" or ".XSD" or ".PUBXML" or ".SLNX":
                return [new("xml", "XML"), new("text-diff", "a text file")];
            case ".SQL":
                return SqlFileHasTable(path)
                    ? [new("sql-to-csharp", "a CREATE TABLE script"), new("sql-formatter", "SQL"), new("text-diff", "a text file")]
                    : [new("sql-formatter", "SQL"), new("text-diff", "a text file")];
            case ".YML" or ".YAML":
                return [new("json-yaml", "YAML"), new("text-diff", "a text file")];
            case ".CLEF" or ".JSONL" or ".NDJSON":
                return [new("json-logs", "JSON log lines"), new("text-diff", "a text file")];
            case ".CSV" or ".TSV":
                return [new("json-table", "a table"), new("text-diff", "a text file")];
            case ".ENV":
                return [new("appsettings", "flat settings (key=value)"), new("text-diff", "a text file")];
        }

        if (!IsText(path))
        {
            return [new("hashes", "a file"), new("base64-file", "a file")];
        }

        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [new("hashes", "a file")];
        }

        var matches = Detect(text).Where(m => m.ToolId is not "hashes").ToList();
        if (!matches.Exists(m => m.ToolId == "text-diff"))
        {
            matches.Add(new("text-diff", "a text file"));
        }

        return matches;
    }

    /// <summary>A file that can be read as text: small enough and without NUL bytes in its start.</summary>
    public static bool IsText(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxTextFile)
            {
                return false;
            }

            using var stream = info.OpenRead();
            Span<byte> head = stackalloc byte[4096];
            var read = stream.Read(head);
            return !head[..read].Contains((byte)0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>True for a JSON or YAML file that says it is an OpenAPI (or Swagger) description near its start.</summary>
    public static bool IsOpenApi(string path) =>
        Path.GetExtension(path).ToUpperInvariant() is ".JSON" or ".YAML" or ".YML" && LogFile(path, text => OpenApiVersion().IsMatch(text));

    [GeneratedRegex(@"^[\s{]*[""']?(?:openapi|swagger)[""']?\s*:\s*[""']?[23]\.", RegexOptions.Multiline)]
    private static partial Regex OpenApiVersion();

    /// <summary>Looks at the start of a log, of any size and also while the app that writes it has it open.</summary>
    private static bool LogFile(string path, Func<string, bool> looks)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var head = new char[64 * 1024];
            var read = reader.ReadBlock(head);
            return looks(new string(head, 0, read));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool SqlFileHasTable(string path)
    {
        try
        {
            return IsText(path) && CreateTable().IsMatch(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Mostly "key: value" and "- item" lines that read as a YAML mapping or list.</summary>
    private static bool LooksLikeYaml(string t)
    {
        var lines = t.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith('#')).ToList();
        if (lines.Count < 2 || YamlLine().Count(t) * 2 < lines.Count)
        {
            return false;
        }

        try
        {
            return Yaml.Parse(t) is JsonObject or JsonArray;
        }
        catch (Yaml.YamlException)
        {
            return false;
        }
    }

    private static bool IsTransformName(string name) =>
        name.Count(c => c == '.') >= 2 && !name.EndsWith(".exe.config", StringComparison.OrdinalIgnoreCase);

    private static void DetectJson(string t, List<ContentMatch> found)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(t, documentOptions: s_json);
        }
        catch (JsonException)
        {
            found.Add(new("json-formatter", "JSON with an error"));
            return;
        }

        if (node is JsonObject obj && LooksLikeAppSettings(obj))
        {
            found.Add(new("appsettings", "appsettings JSON"));
        }

        found.Add(new("json-formatter", "JSON"));
        if (HasRows(node))
        {
            found.Add(new("json-table", "a list of rows"));
        }

        found.Add(new("json-to-csharp", "JSON"));
        found.Add(new("json-yaml", "JSON"));
        found.Add(new("fake-data", "a sample to make test data from"));
        if (node is JsonObject && !found.Exists(m => m.ToolId == "appsettings"))
        {
            found.Add(new("appsettings", "JSON"));
        }
    }

    /// <summary>A list of objects, or an object with one in it, as an API answers.</summary>
    private static bool HasRows(JsonNode? node) =>
        node is JsonArray { Count: > 0 } list ? list[0] is JsonObject : node is JsonObject obj && obj.Any(p => p.Value is JsonArray { Count: > 0 } a && a[0] is JsonObject);

    private static bool LooksLikeAppSettings(JsonObject obj)
    {
        if (obj.Any(p => s_appSettingsKeys.Contains(p.Key, StringComparer.OrdinalIgnoreCase)))
        {
            return true;
        }

        // A settings file is mostly sections of values; an API response is mostly data. Keys with ':' or
        // "__" are flat settings (local.settings.json Values, Azure App Service export).
        return obj.Count > 0 && obj.All(p => p.Value is JsonObject or JsonValue)
               && obj.Count(p => p.Value is JsonObject) * 2 >= obj.Count
               && obj.Any(p => p.Value is JsonObject o && o.Count > 0 && char.IsUpper(p.Key[0]));
    }

    private static void DetectXml(string t, List<ContentMatch> found)
    {
        XDocument? doc = null;
        try
        {
            doc = XDocument.Parse(t);
        }
        catch (System.Xml.XmlException)
        {
            // Still XML-ish: the XML tool shows the error.
        }

        if (doc?.Root is { } root)
        {
            if (root.Attributes().Any(a => a.IsNamespaceDeclaration && a.Value == XdtTransform.Xdt.NamespaceName))
            {
                found.Add(new("web-config-transform", "a config transform (XDT)"));
            }
            else if (root.Name.LocalName == "configuration")
            {
                found.Add(new("web-config-transform", "a .config file"));
            }
        }

        found.Add(new("xml", "XML"));
        found.Add(new("text-diff", "text"));
    }

    private static bool LooksLikeConnectionString(string t)
    {
        if (!t.Contains('=', StringComparison.Ordinal) || !t.Contains(';', StringComparison.Ordinal))
        {
            return false;
        }

        var keys = t.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2)[0].Trim().ToLowerInvariant());
        return keys.Any(k => s_connectionKeys.Contains(k));
    }

    private static bool DetectNumberOrDate(string t, List<ContentMatch> found)
    {
        if (NumberPrefix().IsMatch(t))
        {
            found.Add(new("number-base", "a hex or binary number"));
            return true;
        }

        if (long.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out _))
        {
            if (t.Length is >= 9 and <= 13 or 18)
            {
                found.Add(new("timestamps", "a Unix timestamp or ticks"));
                found.Add(new("number-base", "a number"));
            }
            else
            {
                found.Add(new("number-base", "a number"));
                found.Add(new("timestamps", "a number"));
            }

            return true;
        }

        if (IsoDate().IsMatch(t) && Timestamps.Parse(t).Value is not null)
        {
            found.Add(new("timestamps", "a date"));
            return true;
        }

        return false;
    }

    private static bool DetectBase64(string t, List<ContentMatch> found)
    {
        if (t.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && t.Contains(";base64,", StringComparison.OrdinalIgnoreCase))
        {
            found.Add(new("base64-file", "a data URI"));
            return true;
        }

        if (t.Length < 12 || !Base64Text().IsMatch(t))
        {
            return false;
        }

        var normal = t.Replace('-', '+').Replace('_', '/');
        normal = normal.PadRight(normal.Length + ((4 - (normal.Length % 4)) % 4), '=');
        var bytes = new byte[normal.Length];
        if (!Convert.TryFromBase64String(normal, bytes, out var written) || written < 4)
        {
            return false;
        }

        // Plain words of letters only also "decode"; ask for a digit, a +, a / or padding as well.
        if (!t.Any(c => char.IsDigit(c) || c is '+' or '/' or '=' or '-' or '_'))
        {
            return false;
        }

        var head = bytes.AsSpan(0, written);
        if ((head[0] == 0x1f && head[1] == 0x8b) || (head[0] == 0x78 && (head[1] is 0x01 or 0x5e or 0x9c or 0xda)))
        {
            found.Add(new("compression", "compressed Base64 (gzip / zlib)"));
            found.Add(new("base64-file", "Base64 data"));
            return true;
        }

        if (IsReadableUtf8(head))
        {
            found.Add(new("text-encoder", "Base64 text"));
            found.Add(new("base64-file", "Base64 data"));
            return true;
        }

        found.Add(new("base64-file", "Base64 data"));
        found.Add(new("compression", "Base64 data"));
        return true;
    }

    private static bool IsReadableUtf8(ReadOnlySpan<byte> bytes)
    {
        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        return text.All(c => !char.IsControl(c) || c is '\r' or '\n' or '\t');
    }

    [GeneratedRegex(@"^eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]*$")]
    private static partial Regex Jwt();

    [GeneratedRegex(@"Executed DbCommand|Executing DbCommand|Failed executing DbCommand", RegexOptions.IgnoreCase)]
    private static partial Regex EfLog();

    [GeneratedRegex(@"^\s*(SELECT|INSERT\s+INTO|UPDATE|DELETE\s+FROM|WITH\s+\w+\s+AS|MERGE|CREATE\s+(TABLE|VIEW|PROCEDURE|PROC|INDEX|FUNCTION)|ALTER\s+TABLE|DECLARE\s+@|EXEC(UTE)?\s)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SqlStatement();

    [GeneratedRegex(@"\bCREATE\s+TABLE\b", RegexOptions.IgnoreCase)]
    private static partial Regex CreateTable();

    [GeneratedRegex(@"^\s*(-\s+)?[\w""'./@$-]+:(\s|$)|^\s*-\s", RegexOptions.Multiline)]
    private static partial Regex YamlLine();

    [GeneratedRegex(@"^(0x[0-9A-Fa-f_]+|0b[01_]+|&H[0-9A-Fa-f]+)$")]
    private static partial Regex NumberPrefix();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}([T ]\d{2}:\d{2}(:\d{2}(\.\d+)?)?(Z|[+-]\d{2}:?\d{2})?)?$")]
    private static partial Regex IsoDate();

    [GeneratedRegex(@"^[A-Za-z0-9+/=_-]+$")]
    private static partial Regex Base64Text();

    [GeneratedRegex(@"%[0-9A-Fa-f]{2}")]
    private static partial Regex PercentEscape();

    [GeneratedRegex(@"&(#\d+|#x[0-9A-Fa-f]+|amp|lt|gt|quot|apos|nbsp);")]
    private static partial Regex HtmlEntity();

    [GeneratedRegex(@"\\u[0-9A-Fa-f]{4}")]
    private static partial Regex UnicodeEscape();

    [GeneratedRegex(@"^\s*[A-Za-z_][\w.]*(:|__)[\w.:]+\s*=", RegexOptions.Multiline)]
    private static partial Regex KeyValueLines();
}
