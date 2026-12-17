using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.UI.ViewModels;

namespace DevToolsHub.Toolbox.UI;

/// <summary>The small tools, in the order the shell lists them inside each group.</summary>
public static class ToolboxModules
{
    public static IReadOnlyList<IToolModule> All { get; } =
    [
        new Base64FileTool(),
        new PasswordGeneratorTool(),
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
