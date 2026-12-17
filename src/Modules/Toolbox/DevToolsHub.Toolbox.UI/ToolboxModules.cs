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
    ];
}

public sealed class Base64FileTool : IToolModule
{
    public string Id => "base64-file";

    public string Title => "File ↔ Base64";

    public string Description => "Turn a file into Base64 or a data URI, and Base64 back into a file";

    public ToolGroup Group => ToolGroup.EncodeAndConvert;

    public string Badge => "64";

    public IReadOnlyList<string> Keywords { get; } = ["base64", "data uri", "encode", "decode", "file", "image", "binary"];

    public object CreateViewModel(IToolHost host) => new Base64FileViewModel(host);
}

public sealed class PasswordGeneratorTool : IToolModule
{
    public string Id => "password-generator";

    public string Title => "Password generator";

    public string Description => "Random passwords of the length and characters you choose";

    public ToolGroup Group => ToolGroup.Generate;

    public string Badge => "**";

    public IReadOnlyList<string> Keywords { get; } = ["password", "random", "secret", "generate", "symbols", "passphrase"];

    public object CreateViewModel(IToolHost host) => new PasswordGeneratorViewModel(host);
}

public sealed class TextEncoderTool : IToolModule
{
    public string Id => "text-encoder";

    public string Title => "Text encoder";

    public string Description => "Encode and decode text as Base64, Base64URL, URL, HTML, hex or Unicode escapes";

    public ToolGroup Group => ToolGroup.EncodeAndConvert;

    public string Badge => "Aa";

    public IReadOnlyList<string> Keywords { get; } = ["base64", "url", "html", "hex", "unicode", "escape", "encode", "decode", "percent"];

    public object CreateViewModel(IToolHost host) => new TextEncoderViewModel(host);
}

public sealed class JwtTool : IToolModule
{
    public string Id => "jwt";

    public string Title => "JWT decoder";

    public string Description => "Read the header and claims of a JSON Web Token, with readable dates and expiry";

    public ToolGroup Group => ToolGroup.EncodeAndConvert;

    public string Badge => "JWT";

    public IReadOnlyList<string> Keywords { get; } = ["jwt", "token", "bearer", "claims", "oauth", "oidc", "decode"];

    public object CreateViewModel(IToolHost host) => new JwtViewModel(host);
}

public sealed class TimestampTool : IToolModule
{
    public string Id => "timestamps";

    public string Title => "Timestamps";

    public string Description => "Unix time, ISO 8601, RFC 1123 and .NET ticks, both ways";

    public ToolGroup Group => ToolGroup.EncodeAndConvert;

    public string Badge => "TS";

    public IReadOnlyList<string> Keywords { get; } = ["unix", "epoch", "timestamp", "date", "time", "iso", "ticks"];

    public object CreateViewModel(IToolHost host) => new TimestampViewModel(host);
}

public sealed class GuidGeneratorTool : IToolModule
{
    public string Id => "guids";

    public string Title => "GUIDs";

    public string Description => "New GUIDs (random or time-ordered) in any format, and what a GUID says about itself";

    public ToolGroup Group => ToolGroup.Generate;

    public string Badge => "ID";

    public IReadOnlyList<string> Keywords { get; } = ["guid", "uuid", "v4", "v7", "identifier", "random"];

    public object CreateViewModel(IToolHost host) => new GuidViewModel(host);
}

public sealed class HashTool : IToolModule
{
    public string Id => "hashes";

    public string Title => "Hashes and checksums";

    public string Description => "MD5, SHA-1 and SHA-2 of text or files, HMACs, and comparing with an expected checksum";

    public ToolGroup Group => ToolGroup.Generate;

    public string Badge => "#";

    public IReadOnlyList<string> Keywords { get; } = ["hash", "checksum", "md5", "sha", "sha256", "hmac", "verify", "file"];

    public object CreateViewModel(IToolHost host) => new HashViewModel(host);
}

public sealed class JsonFormatterTool : IToolModule
{
    public string Id => "json-formatter";

    public string Title => "JSON formatter";

    public string Description => "Format, minify, sort and check JSON";

    public ToolGroup Group => ToolGroup.Text;

    public string Badge => "{ }";

    public IReadOnlyList<string> Keywords { get; } = ["json", "format", "pretty", "minify", "validate", "beautify"];

    public object CreateViewModel(IToolHost host) => new JsonFormatterViewModel(host);
}
