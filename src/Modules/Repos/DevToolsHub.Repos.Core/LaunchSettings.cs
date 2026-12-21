using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DevToolsHub.Repos.Core;

/// <summary>One profile of launchSettings.json, as the editor changes it.</summary>
public sealed class LaunchProfile
{
    public string Name { get; set; } = string.Empty;

    public string CommandName { get; set; } = "Project";

    public string? ApplicationUrl { get; set; }

    public bool? LaunchBrowser { get; set; }

    public string? LaunchUrl { get; set; }

    public string? CommandLineArgs { get; set; }

    public string? WorkingDirectory { get; set; }

    public string? ExecutablePath { get; set; }

    public bool? DotnetRunMessages { get; set; }

    public List<KeyValuePair<string, string>> EnvironmentVariables { get; init; } = [];

    /// <summary>The profile as it was read: properties the editor doesn't know about are written back from it.</summary>
    public JsonObject Source { get; init; } = [];
}

/// <summary>The "iisSettings" section: what IIS Express (and IIS) use for the project.</summary>
public sealed class IisSettings
{
    public bool? WindowsAuthentication { get; set; }

    public bool? AnonymousAuthentication { get; set; }

    public string? ApplicationUrl { get; set; }

    public int? SslPort { get; set; }
}

/// <summary>A launchSettings.json read for editing; <see cref="LaunchSettings.Write"/> keeps what it doesn't edit.</summary>
public sealed class LaunchSettingsFile
{
    public List<LaunchProfile> Profiles { get; init; } = [];

    public IisSettings? Iis { get; set; }

    internal JsonObject Root { get; init; } = [];

    internal bool HadBom { get; init; }

    internal string NewLine { get; init; } = Environment.NewLine;
}

/// <summary>A project and its Properties/launchSettings.json (which may not exist yet).</summary>
public sealed record LaunchProject(string ProjectPath, string LaunchSettingsPath, bool IsWeb)
{
    public bool Exists => File.Exists(LaunchSettingsPath);

    public string Name => Path.GetFileNameWithoutExtension(ProjectPath);
}

public enum ShellKind
{
    PowerShell,
    Bash,
    Cmd,
    DotEnv,
    Json,
}

/// <summary>
/// Reads and writes launchSettings.json (the file dotnet run, Visual Studio and Rider read): profiles,
/// their environment variables and the IIS Express settings. Unknown properties stay as they were.
/// </summary>
public static partial class LaunchSettings
{
    public const string FileName = "launchSettings.json";

    public static IReadOnlyList<string> CommandNames { get; } = ["Project", "IISExpress", "IIS", "Executable", "Docker", "DockerCompose", "SdkContainer"];

    private static readonly JsonDocumentOptions s_read = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    private static readonly JsonSerializerOptions s_write = new()
    {
        WriteIndented = true,
        IndentSize = 2,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The projects under <paramref name="root"/>, each with where its launchSettings.json is or would be.</summary>
    public static IReadOnlyList<LaunchProject> FindProjects(string root, CancellationToken cancellationToken = default) =>
    [
        .. FolderWalker.Files(root, n => n.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase)
                                          || n.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase), cancellationToken: cancellationToken)
            .Select(p => new LaunchProject(p, Path.Combine(Path.GetDirectoryName(p)!, "Properties", FileName), IsWebProject(p))),
    ];

    private static bool IsWebProject(string projectPath)
    {
        try
        {
            using var reader = new StreamReader(projectPath);
            var buffer = new char[400];
            var read = reader.ReadBlock(buffer, 0, buffer.Length);
            return new string(buffer, 0, read).Contains("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static LaunchSettingsFile Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var hadBom = text.StartsWith('\uFEFF');
        var json = hadBom ? text[1..] : text;
        var root = string.IsNullOrWhiteSpace(json) ? [] : JsonNode.Parse(json, documentOptions: s_read) as JsonObject
            ?? throw new JsonException("launchSettings.json should be a JSON object.");
        var file = new LaunchSettingsFile { Root = root, HadBom = hadBom, NewLine = GitIgnore.NewLineOf(text) == "\r\n" ? "\r\n" : "\n" };
        if (root["profiles"] is JsonObject profiles)
        {
            foreach (var (name, node) in profiles)
            {
                if (node is JsonObject p)
                {
                    file.Profiles.Add(ReadProfile(name, p));
                }
            }
        }

        if (root["iisSettings"] is JsonObject iis)
        {
            var express = iis["iisExpress"] as JsonObject;
            file.Iis = new IisSettings
            {
                WindowsAuthentication = Bool(iis["windowsAuthentication"]),
                AnonymousAuthentication = Bool(iis["anonymousAuthentication"]),
                ApplicationUrl = Text(express?["applicationUrl"]),
                SslPort = express?["sslPort"] is JsonValue v && v.TryGetValue<int>(out var port) ? port : null,
            };
        }

        return file;
    }

    private static LaunchProfile ReadProfile(string name, JsonObject p)
    {
        var profile = new LaunchProfile
        {
            Name = name,
            CommandName = Text(p["commandName"]) ?? "Project",
            ApplicationUrl = Text(p["applicationUrl"]),
            LaunchBrowser = Bool(p["launchBrowser"]),
            LaunchUrl = Text(p["launchUrl"]),
            CommandLineArgs = Text(p["commandLineArgs"]),
            WorkingDirectory = Text(p["workingDirectory"]),
            ExecutablePath = Text(p["executablePath"]),
            DotnetRunMessages = Bool(p["dotnetRunMessages"]),
            Source = (JsonObject)p.DeepClone(),
        };
        if (p["environmentVariables"] is JsonObject env)
        {
            foreach (var (key, value) in env)
            {
                profile.EnvironmentVariables.Add(new(key, Text(value) ?? string.Empty));
            }
        }

        return profile;
    }

    private static string? Text(JsonNode? node) => node switch
    {
        null => null,
        JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
        _ => node.ToJsonString(),
    };

    private static bool? Bool(JsonNode? node) => node is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? v.GetValue<bool>() : null;

    /// <summary>The file's text: profiles in the editor's order, unknown properties kept, two-space indents like Visual Studio.</summary>
    public static string Write(LaunchSettingsFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var root = (JsonObject)file.Root.DeepClone();
        if (!root.ContainsKey("$schema"))
        {
            root.Insert(0, "$schema", "https://json.schemastore.org/launchsettings.json");
        }

        if (file.Iis is { } iis)
        {
            var section = root["iisSettings"] as JsonObject ?? [];
            Set(section, "windowsAuthentication", iis.WindowsAuthentication);
            Set(section, "anonymousAuthentication", iis.AnonymousAuthentication);
            var express = section["iisExpress"] as JsonObject ?? [];
            Set(express, "applicationUrl", iis.ApplicationUrl);
            if (iis.SslPort is { } port)
            {
                express["sslPort"] = port;
            }
            else
            {
                express.Remove("sslPort");
            }

            if (express.Count > 0)
            {
                section["iisExpress"] = express;
            }

            root["iisSettings"] = section;
        }

        var profiles = new JsonObject();
        foreach (var profile in file.Profiles)
        {
            var name = profile.Name.Trim();
            if (name.Length == 0 || profiles.ContainsKey(name))
            {
                throw new InvalidOperationException(name.Length == 0 ? "Every profile needs a name." : $"Two profiles are called {name}.");
            }

            profiles[name] = WriteProfile(profile);
        }

        root["profiles"] = profiles;
        var text = root.ToJsonString(s_write).Replace("\r\n", "\n", StringComparison.Ordinal);
        if (file.NewLine == "\r\n")
        {
            text = text.Replace("\n", "\r\n", StringComparison.Ordinal);
        }

        return (file.HadBom ? "\uFEFF" : string.Empty) + text + file.NewLine;
    }

    private static JsonObject WriteProfile(LaunchProfile profile)
    {
        var p = (JsonObject)profile.Source.DeepClone();
        Set(p, "commandName", string.IsNullOrWhiteSpace(profile.CommandName) ? "Project" : profile.CommandName.Trim());
        Set(p, "executablePath", profile.ExecutablePath);
        Set(p, "commandLineArgs", profile.CommandLineArgs);
        Set(p, "workingDirectory", profile.WorkingDirectory);
        Set(p, "dotnetRunMessages", profile.DotnetRunMessages);
        Set(p, "launchBrowser", profile.LaunchBrowser);
        Set(p, "launchUrl", profile.LaunchUrl);
        Set(p, "applicationUrl", profile.ApplicationUrl);
        var env = new JsonObject();
        foreach (var (key, value) in profile.EnvironmentVariables)
        {
            var k = key.Trim();
            if (k.Length > 0)
            {
                env[k] = value;
            }
        }

        if (env.Count > 0)
        {
            p["environmentVariables"] = env;
        }
        else
        {
            p.Remove("environmentVariables");
        }

        return p;
    }

    private static void Set(JsonObject obj, string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            obj.Remove(key);
        }
        else
        {
            obj[key] = value.Trim();
        }
    }

    private static void Set(JsonObject obj, string key, bool? value)
    {
        if (value is null)
        {
            obj.Remove(key);
        }
        else
        {
            obj[key] = value.Value;
        }
    }

    /// <summary>What <c>dotnet new web</c> writes: an http and an https profile on random free-looking ports.</summary>
    public static LaunchSettingsFile CreateDefault(bool isWeb, string projectName, Random? random = null)
    {
        random ??= Random.Shared;
        var file = new LaunchSettingsFile { NewLine = "\n" };
        if (!isWeb)
        {
            file.Profiles.Add(new LaunchProfile
            {
                Name = projectName,
                CommandName = "Project",
                EnvironmentVariables = { new("DOTNET_ENVIRONMENT", "Development") },
            });
            return file;
        }

        var http = random.Next(5000, 5300);
        var https = random.Next(7000, 7300);
        file.Profiles.Add(new LaunchProfile
        {
            Name = "http",
            CommandName = "Project",
            DotnetRunMessages = true,
            LaunchBrowser = true,
            ApplicationUrl = string.Create(CultureInfo.InvariantCulture, $"http://localhost:{http}"),
            EnvironmentVariables = { new("ASPNETCORE_ENVIRONMENT", "Development") },
        });
        file.Profiles.Add(new LaunchProfile
        {
            Name = "https",
            CommandName = "Project",
            DotnetRunMessages = true,
            LaunchBrowser = true,
            ApplicationUrl = string.Create(CultureInfo.InvariantCulture, $"https://localhost:{https};http://localhost:{http}"),
            EnvironmentVariables = { new("ASPNETCORE_ENVIRONMENT", "Development") },
        });
        return file;
    }

    /// <summary>
    /// Environment variables pasted in any usual shape: KEY=VALUE lines (.env), <c>export KEY="v"</c>,
    /// <c>$env:KEY = "v"</c>, <c>set KEY=v</c>, or a JSON object. Comments and blank lines are skipped.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> ParseVariables(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var t = text.Trim();
        if (t.StartsWith('{'))
        {
            try
            {
                if (JsonNode.Parse(t, documentOptions: s_read) is JsonObject obj)
                {
                    var source = obj["environmentVariables"] as JsonObject ?? obj;
                    return [.. source.Select(p => new KeyValuePair<string, string>(p.Key, Text(p.Value) ?? string.Empty))];
                }
            }
            catch (JsonException)
            {
                // Not JSON after all: read it as lines.
            }
        }

        var result = new List<KeyValuePair<string, string>>();
        foreach (var raw in t.Split('\n'))
        {
            var m = VariableLine().Match(raw.Trim());
            if (!m.Success)
            {
                continue;
            }

            var value = m.Groups["value"].Value.Trim();
            if (value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
            {
                value = value[1..^1];
            }

            result.Add(new(m.Groups["key"].Value, value));
        }

        return result;
    }

    [GeneratedRegex(@"^(?:export\s+|set\s+|\$env:)?(?<key>[A-Za-z_][A-Za-z0-9_.:\-]*)\s*=\s*(?<value>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex VariableLine();

    /// <summary>The variables as commands for a shell (or as a .env file, or JSON for launchSettings).</summary>
    public static string FormatVariables(IEnumerable<KeyValuePair<string, string>> variables, ShellKind shell)
    {
        ArgumentNullException.ThrowIfNull(variables);
        var list = variables.Where(v => v.Key.Trim().Length > 0).ToList();
        if (shell == ShellKind.Json)
        {
            var obj = new JsonObject();
            foreach (var (k, v) in list)
            {
                obj[k.Trim()] = v;
            }

            return obj.ToJsonString(s_write);
        }

        var sb = new StringBuilder();
        foreach (var (key, value) in list)
        {
            var k = key.Trim();
            sb.AppendLine(shell switch
            {
                ShellKind.PowerShell => $"$env:{k} = '{value.Replace("'", "''", StringComparison.Ordinal)}'",
                ShellKind.Bash => $"export {k}='{value.Replace("'", "'\\''", StringComparison.Ordinal)}'",
                ShellKind.Cmd => $"set \"{k}={value}\"",
                _ => NeedsQuotes(value) ? $"{k}=\"{value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"" : $"{k}={value}",
            });
        }

        return sb.ToString().TrimEnd();
    }

    private static bool NeedsQuotes(string value) => value.Length > 0 && (value.Any(char.IsWhiteSpace) || value.Contains('#', StringComparison.Ordinal) || value.Contains('"', StringComparison.Ordinal));
}
