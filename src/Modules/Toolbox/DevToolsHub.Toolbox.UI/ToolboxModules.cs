using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.UI.ViewModels;

namespace DevToolsHub.Toolbox.UI;

/// <summary>The small tools, in the order the shell lists them inside each group.</summary>
public static class ToolboxModules
{
    public static IReadOnlyList<IToolModule> All { get; } =
    [
        new Base64FileTool(),
        new TextEncoderTool(),
        new JwtTool(),
        new TimestampTool(),
        new PasswordGeneratorTool(),
        new GuidGeneratorTool(),
        new HashTool(),
        new JsonFormatterTool(),
        new AppSettingsTool(),
        new JsonToCSharpTool(),
        new RegexTool(),
        new TextDiffTool(),
        new CronTool(),
        new CertificateTool(),
        new ConnectionStringTool(),
        new WebConfigTransformTool(),
        new AssemblyInfoTool(),
        new MachineKeyTool(),
        new SqlFormatterTool(),
        new XmlTool(),
        new TextToolsTool(),
        new NumberBaseTool(),
        new ColorTool(),
        new CompressionTool(),
        new JsonYamlTool(),
        new JsonTableTool(),
        new StringEscaperTool(),
        new UrlParserTool(),
        new FakeDataTool(),
        new SqlToCSharpTool(),
        new JsonLogsTool(),
    ];
}

public sealed class Base64FileTool : IToolModule
{
    public string Id => "base64-file";

    public string Title => "File ↔ Base64";

    public string Description => "Turn a file into Base64 or a data URI, and Base64 back into a file";

    public ToolGroup Group => ToolGroup.EncodeAndConvert;

    public string Icon => "Base64File";

    public IReadOnlyList<string> Keywords { get; } = ["base64", "data uri", "encode", "decode", "file", "image", "binary"];

    public object CreateViewModel(IToolHost host) => new Base64FileViewModel(host);
}

public sealed class PasswordGeneratorTool : IToolModule
{
    public string Id => "password-generator";

    public string Title => "Password generator";

    public string Description => "Random passwords of the length and characters you choose";

    public ToolGroup Group => ToolGroup.Generate;

    public string Icon => "Password";

    public IReadOnlyList<string> Keywords { get; } = ["password", "random", "secret", "generate", "symbols", "passphrase"];

    public object CreateViewModel(IToolHost host) => new PasswordGeneratorViewModel(host);
}

public sealed class TextEncoderTool : IToolModule
{
    public string Id => "text-encoder";

    public string Title => "Text encoder";

    public string Description => "Encode and decode text as Base64, Base64URL, URL, HTML, hex or Unicode escapes";

    public ToolGroup Group => ToolGroup.EncodeAndConvert;

    public string Icon => "TextEncoder";

    public IReadOnlyList<string> Keywords { get; } = ["base64", "url", "html", "hex", "unicode", "escape", "encode", "decode", "percent"];

    public object CreateViewModel(IToolHost host) => new TextEncoderViewModel(host);
}

public sealed class JwtTool : IToolModule
{
    public string Id => "jwt";

    public string Title => "JWT";

    public string Description => "Read a JSON Web Token, check its signature with the key, and sign tokens to test your APIs";

    public ToolGroup Group => ToolGroup.EncodeAndConvert;

    public string Icon => "Jwt";

    public IReadOnlyList<string> Keywords { get; } = ["jwt", "token", "bearer", "claims", "oauth", "oidc", "decode", "signature", "verify", "sign", "jwk", "jwks", "create"];

    public object CreateViewModel(IToolHost host) => new JwtViewModel(host);
}

public sealed class TimestampTool : IToolModule
{
    public string Id => "timestamps";

    public string Title => "Timestamps";

    public string Description => "Unix time, ISO 8601, RFC 1123 and .NET ticks, both ways";

    public ToolGroup Group => ToolGroup.EncodeAndConvert;

    public string Icon => "Timestamps";

    public IReadOnlyList<string> Keywords { get; } = ["unix", "epoch", "timestamp", "date", "time", "iso", "ticks"];

    public object CreateViewModel(IToolHost host) => new TimestampViewModel(host);
}

public sealed class GuidGeneratorTool : IToolModule
{
    public string Id => "guids";

    public string Title => "GUIDs";

    public string Description => "New GUIDs (random or time-ordered) in any format, and what a GUID says about itself";

    public ToolGroup Group => ToolGroup.Generate;

    public string Icon => "Guids";

    public IReadOnlyList<string> Keywords { get; } = ["guid", "uuid", "v4", "v7", "identifier", "random"];

    public object CreateViewModel(IToolHost host) => new GuidViewModel(host);
}

public sealed class HashTool : IToolModule
{
    public string Id => "hashes";

    public string Title => "Hashes and checksums";

    public string Description => "MD5, SHA-1 and SHA-2 of text or files, HMACs, and comparing with an expected checksum";

    public ToolGroup Group => ToolGroup.Generate;

    public string Icon => "Hashes";

    public IReadOnlyList<string> Keywords { get; } = ["hash", "checksum", "md5", "sha", "sha256", "hmac", "verify", "file"];

    public object CreateViewModel(IToolHost host) => new HashViewModel(host);
}

public sealed class JsonFormatterTool : IToolModule
{
    public string Id => "json-formatter";

    public string Title => "JSON formatter";

    public string Description => "Format, minify, sort and check JSON";

    public ToolGroup Group => ToolGroup.Text;

    public string Icon => "Json";

    public IReadOnlyList<string> Keywords { get; } = ["json", "format", "pretty", "minify", "validate", "beautify"];

    public object CreateViewModel(IToolHost host) => new JsonFormatterViewModel(host);
}

public sealed class AppSettingsTool : IToolModule
{
    public string Id => "appsettings";

    public string Title => "appsettings ↔ flat keys";

    public string Description => "Flatten appsettings.json to Section:Key or Section__Key for Azure and environment variables, and back";

    public ToolGroup Group => ToolGroup.Configuration;

    public string Icon => "AppSettings";

    public IReadOnlyList<string> Keywords { get; } = ["appsettings", "azure", "app service", "environment", "variables", "flatten", "configuration", "__", "env", "settings"];

    public object CreateViewModel(IToolHost host) => new AppSettingsViewModel(host);
}

public sealed class JsonToCSharpTool : IToolModule
{
    public string Id => "json-to-csharp";

    public string Title => "JSON to C# classes";

    public string Description => "Classes or records for System.Text.Json from a JSON sample";

    public ToolGroup Group => ToolGroup.EncodeAndConvert;

    public string Icon => "JsonToCSharp";

    public IReadOnlyList<string> Keywords { get; } = ["json", "csharp", "class", "record", "poco", "dto", "model", "generate"];

    public object CreateViewModel(IToolHost host) => new JsonToCSharpViewModel(host);
}

public sealed class RegexTool : IToolModule
{
    public string Id => "regex";

    public string Title => "Regex tester";

    public string Description => "Try .NET regular expressions: matches, groups and replace";

    public ToolGroup Group => ToolGroup.Text;

    public string Icon => "Regex";

    public IReadOnlyList<string> Keywords { get; } = ["regex", "regular expression", "match", "replace", "pattern", "groups"];

    public object CreateViewModel(IToolHost host) => new RegexViewModel(host);
}

public sealed class TextDiffTool : IToolModule
{
    public string Id => "text-diff";

    public string Title => "Compare texts";

    public string Description => "Line by line differences between two texts";

    public ToolGroup Group => ToolGroup.Text;

    public string Icon => "TextDiff";

    public IReadOnlyList<string> Keywords { get; } = ["diff", "compare", "difference", "text", "changes"];

    public object CreateViewModel(IToolHost host) => new TextDiffViewModel(host);
}

public sealed class CronTool : IToolModule
{
    public string Id => "cron";

    public string Title => "Cron expressions";

    public string Description => "What a cron expression means and when it runs next";

    public ToolGroup Group => ToolGroup.Text;

    public string Icon => "Cron";

    public IReadOnlyList<string> Keywords { get; } = ["cron", "schedule", "quartz", "hangfire", "crontab", "timer"];

    public object CreateViewModel(IToolHost host) => new CronViewModel(host);
}

public sealed class CertificateTool : IToolModule
{
    public string Id => "certificates";

    public string Title => "Certificates";

    public string Description => "Read PEM, CRT and PFX certificates: names, expiry, thumbprints, chain";

    public ToolGroup Group => ToolGroup.EncodeAndConvert;

    public string Icon => "Certificates";

    public IReadOnlyList<string> Keywords { get; } = ["certificate", "x509", "pem", "pfx", "ssl", "tls", "thumbprint", "expiry"];

    public object CreateViewModel(IToolHost host) => new CertificateViewModel(host);
}

public sealed class ConnectionStringTool : IToolModule
{
    public string Id => "sql-connection-string";

    public string Title => "SQL connection strings";

    public string Description => "Read a SQL Server connection string, spot the usual mistakes, copy it for appsettings, Azure or web.config";

    public ToolGroup Group => ToolGroup.DataAndSql;

    public string Icon => "ConnectionString";

    public IReadOnlyList<string> Keywords { get; } = ["sql server", "connection string", "sqlclient", "database", "encrypt", "trustservercertificate", "ef core"];

    public object CreateViewModel(IToolHost host) => new ConnectionStringViewModel(host);
}

public sealed class WebConfigTransformTool : IToolModule
{
    public string Id => "web-config-transform";

    public string Title => "web.config transforms";

    public string Description => "Preview Web.Release.config (XDT) on a web.config and see what changes";

    public ToolGroup Group => ToolGroup.Configuration;

    public string Icon => "WebConfigTransform";

    public IReadOnlyList<string> Keywords { get; } = ["web.config", "xdt", "transform", "iis", "release", "web deploy", "msdeploy"];

    public object CreateViewModel(IToolHost host) => new WebConfigTransformViewModel(host);
}

public sealed class AssemblyInfoTool : IToolModule
{
    public string Id => "assembly-info";

    public string Title => ".NET assembly info";

    public string Description => "Versions, target framework, Debug or Release and references of a DLL or EXE, or of a whole published folder";

    public ToolGroup Group => ToolGroup.BuildAndDiagnose;

    public string Icon => "AssemblyInfo";

    public IReadOnlyList<string> Keywords { get; } = ["dll", "assembly", "version", "framework", "debug", "release", "references", "iis", "deploy"];

    public object CreateViewModel(IToolHost host) => new AssemblyInfoViewModel(host);
}

public sealed class MachineKeyTool : IToolModule
{
    public string Id => "machine-key";

    public string Title => "IIS machine key";

    public string Description => "A <machineKey> for web.config, the same on every server of a web farm";

    public ToolGroup Group => ToolGroup.Configuration;

    public string Icon => "MachineKey";

    public IReadOnlyList<string> Keywords { get; } = ["machinekey", "machine key", "iis", "web farm", "viewstate", "forms authentication", "web.config"];

    public object CreateViewModel(IToolHost host) => new MachineKeyViewModel(host);
}

public sealed class SqlFormatterTool : IToolModule
{
    public string Id => "sql-formatter";

    public string Title => "SQL formatter";

    public string Description => "Format T-SQL, and put the parameter values of EF Core logs and sp_executesql into the query";

    public ToolGroup Group => ToolGroup.DataAndSql;

    public string Icon => "SqlFormatter";

    public IReadOnlyList<string> Keywords { get; } = ["sql", "format", "beautify", "ef core", "log", "parameters", "sp_executesql", "profiler", "t-sql"];

    public object CreateViewModel(IToolHost host) => new SqlFormatterViewModel(host);
}

public sealed class XmlTool : IToolModule
{
    public string Id => "xml";

    public string Title => "XML and XPath";

    public string Description => "Format or minify XML and query it with XPath";

    public ToolGroup Group => ToolGroup.Text;

    public string Icon => "Xml";

    public IReadOnlyList<string> Keywords { get; } = ["xml", "xpath", "format", "csproj", "config", "resx", "minify"];

    public object CreateViewModel(IToolHost host) => new XmlViewModel(host);
}

public sealed class TextToolsTool : IToolModule
{
    public string Id => "text-tools";

    public string Title => "Text and lists";

    public string Description => "Change case, sort and clean lines, count words, compare two lists";

    public ToolGroup Group => ToolGroup.Text;

    public string Icon => "TextTools";

    public IReadOnlyList<string> Keywords { get; } = ["case", "camel", "pascal", "snake", "kebab", "sort", "lines", "duplicates", "count", "words", "list", "compare"];

    public object CreateViewModel(IToolHost host) => new TextToolsViewModel(host);
}

public sealed class NumberBaseTool : IToolModule
{
    public string Id => "number-base";

    public string Title => "Number bases";

    public string Description => "Decimal, hex, binary and octal, and how a number looks as int or long";

    public ToolGroup Group => ToolGroup.EncodeAndConvert;

    public string Icon => "NumberBase";

    public IReadOnlyList<string> Keywords { get; } = ["hex", "binary", "octal", "decimal", "base", "two's complement", "int", "long"];

    public object CreateViewModel(IToolHost host) => new NumberBaseViewModel(host);
}

public sealed class ColorTool : IToolModule
{
    public string Id => "colors";

    public string Title => "Colour converter";

    public string Description => "HEX, RGB, HSL and HSV of a colour, with a preview, lighter and darker steps and the contrast";

    public ToolGroup Group => ToolGroup.EncodeAndConvert;

    public string Icon => "Colors";

    public IReadOnlyList<string> Keywords { get; } =
        ["color", "colour", "hex", "rgb", "rgba", "hsl", "hsv", "hsb", "css", "xaml", "argb", "contrast", "wcag", "palette", "shade"];

    public object CreateViewModel(IToolHost host) => new ColorViewModel(host);
}

public sealed class CompressionTool : IToolModule
{
    public string Id => "compression";

    public string Title => "GZip and Brotli";

    public string Description => "Text to compressed Base64 and back: GZip, Deflate, zlib, Brotli";

    public ToolGroup Group => ToolGroup.EncodeAndConvert;

    public string Icon => "Compression";

    public IReadOnlyList<string> Keywords { get; } = ["gzip", "deflate", "brotli", "zlib", "compress", "decompress", "base64"];

    public object CreateViewModel(IToolHost host) => new CompressionViewModel(host);
}

public sealed class JsonYamlTool : IToolModule
{
    public string Id => "json-yaml";

    public string Title => "JSON ⇄ YAML";

    public string Description => "Convert JSON to YAML and YAML to JSON: pipelines, docker-compose, OpenAPI";

    public ToolGroup Group => ToolGroup.Text;

    public string Icon => "JsonYaml";

    public IReadOnlyList<string> Keywords { get; } = ["yaml", "yml", "json", "convert", "pipeline", "azure devops", "openapi", "compose"];

    public object CreateViewModel(IToolHost host) => new JsonYamlViewModel(host);
}

public sealed class JsonTableTool : IToolModule
{
    public string Id => "json-table";

    public string Title => "JSON ⇄ table";

    public string Description => "See a JSON list as a table and copy it to Excel or CSV, and turn cells or a CSV into JSON";

    public ToolGroup Group => ToolGroup.Text;

    public string Icon => "JsonTable";

    public IReadOnlyList<string> Keywords { get; } = ["json", "table", "csv", "tsv", "excel", "grid", "rows", "columns", "convert", "spreadsheet"];

    public object CreateViewModel(IToolHost host) => new JsonTableViewModel(host);
}

public sealed class StringEscaperTool : IToolModule
{
    public string Id => "string-escaper";

    public string Title => "String escaper";

    public string Description => "Escape and unescape text for C#, JSON, SQL, XML, regex and CSV literals";

    public ToolGroup Group => ToolGroup.EncodeAndConvert;

    public string Icon => "StringEscaper";

    public IReadOnlyList<string> Keywords { get; } = ["escape", "unescape", "string", "literal", "csharp", "json", "sql", "xml", "quote", "regex", "csv"];

    public object CreateViewModel(IToolHost host) => new StringEscaperViewModel(host);
}

public sealed class UrlParserTool : IToolModule
{
    public string Id => "url-parser";

    public string Title => "URL parser";

    public string Description => "Take a URL or query string apart, edit its parameters and build it again";

    public ToolGroup Group => ToolGroup.HttpAndApis;

    public string Icon => "Url";

    public IReadOnlyList<string> Keywords { get; } = ["url", "uri", "query", "query string", "parameters", "decode", "host", "path", "redirect"];

    public object CreateViewModel(IToolHost host) => new UrlParserViewModel(host);
}

public sealed class FakeDataTool : IToolModule
{
    public string Id => "fake-data";

    public string Title => "Test data and lorem ipsum";

    public string Description => "Made-up people, addresses, IBANs and more as JSON, CSV, SQL INSERT or C#, or like your own JSON, and lorem ipsum";

    public ToolGroup Group => ToolGroup.Generate;

    public string Icon => "FakeData";

    public IReadOnlyList<string> Keywords { get; } = ["lorem", "ipsum", "fake", "test data", "dummy", "mock", "seed", "sample", "nif", "iban", "insert", "json", "nested"];

    public object CreateViewModel(IToolHost host) => new FakeDataViewModel(host);
}

public sealed class SqlToCSharpTool : IToolModule
{
    public string Id => "sql-to-csharp";

    public string Title => "SQL table to C#";

    public string Description => "EF Core entity classes from CREATE TABLE scripts, with attributes and a DbContext";

    public ToolGroup Group => ToolGroup.DataAndSql;

    public string Icon => "SqlToCSharp";

    public IReadOnlyList<string> Keywords { get; } = ["sql", "table", "create table", "entity", "ef core", "class", "poco", "scaffold", "dbcontext", "model"];

    public object CreateViewModel(IToolHost host) => new SqlToCSharpViewModel(host);
}

public sealed class JsonLogsTool : IToolModule
{
    public string Id => "json-logs";

    public string Title => "Log viewer";

    public string Description => "Serilog text files and JSON logs, one or a folder of them, by time, level, text and property";

    public ToolGroup Group => ToolGroup.BuildAndDiagnose;

    public string Icon => "Logs";

    public IReadOnlyList<string> Keywords { get; } = ["log", "logs", "json log viewer", "txt", "text log", "serilog", "clef", "json", "nlog", "seq", "structured", "exception", "filter", "folder", "rolling", "errors", "timeline", "request", "trace", "requestid", "traceid", "correlation", "slow", "deploy", "release", "regression", "compare", "endpoint", "duration", "500", "silence", "gap", "restart", "crash", "windows service", "mark", "bookmark", "notes"];

    public object CreateViewModel(IToolHost host) => new JsonLogsViewModel(host);
}
