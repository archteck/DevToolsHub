using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Repos.Core;

/// <summary>A pipeline file in words, and what is worth a look in it.</summary>
public sealed record PipelineReading(IReadOnlyList<string> Facts, IReadOnlyList<string> Warnings, string? Error);

/// <summary>
/// Reads an azure-pipelines.yml and says when it runs, what it uses and what is old or risky in it.
/// It only looks at the file: templates and the settings kept on the server aren't followed.
/// </summary>
public static partial class AzurePipelineReader
{
    /// <summary>Hosted images Microsoft has removed: a run that asks for one fails.</summary>
    private static readonly HashSet<string> s_removedImages = new(StringComparer.OrdinalIgnoreCase)
    {
        "ubuntu-16.04", "ubuntu-18.04", "ubuntu-20.04", "windows-2019", "vs2017-win2016", "win1803", "macOS-10.14", "macOS-10.15", "macOS-11", "macOS-12", "macOS-13",
    };

    /// <summary>Tasks with a newer version, or another task in their place.</summary>
    private static readonly (string Task, string Advice)[] s_oldTasks =
    [
        ("DotNetCoreInstaller@", "DotNetCoreInstaller is replaced by UseDotNet@2."),
        ("NuGetAuthenticate@0", "NuGetAuthenticate@0 is old: use NuGetAuthenticate@1."),
        ("PublishCodeCoverageResults@1", "PublishCodeCoverageResults@1 is old: use version 2, which needs no codeCoverageTool."),
        ("DownloadBuildArtifacts@", "Build artifacts are the older kind: pipeline artifacts (publish and download steps) are faster."),
        ("PublishBuildArtifacts@", "Build artifacts are the older kind: pipeline artifacts (publish and download steps) are faster."),
    ];

    public static PipelineReading Read(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new([], [], null);
        }

        JsonNode? node;
        try
        {
            node = Yaml.Parse(text);
        }
        catch (Yaml.YamlException ex)
        {
            return new([], [], ex.Message);
        }

        if (node is not JsonObject root)
        {
            return new([], [], "This isn't a pipeline: it has no trigger, stages, jobs or steps.");
        }

        var facts = new List<string> { Trigger(root["trigger"], root.ContainsKey("trigger")) };
        if (PullRequests(root) is { } pr)
        {
            facts.Add(pr);
        }

        foreach (var schedule in Items(root["schedules"]))
        {
            if (Text(schedule?["cron"]) is { } cron)
            {
                facts.Add($"Runs on a schedule, in UTC: {CronExpression.Parse(cron).Cron?.Describe() ?? cron}");
            }
        }

        var objects = Objects(root).ToList();
        var stages = Items(root["stages"]).OfType<JsonObject>().Select(s => Text(s["displayName"]) ?? Text(s["stage"])).OfType<string>().ToList();
        if (stages.Count > 0)
        {
            facts.Add("Stages, in order: " + string.Join(", ", stages) + ".");
        }

        AddList(facts, "Runs on: ", objects.Select(o => o["pool"]).Select(p => p is JsonObject pool ? Text(pool["vmImage"]) ?? Text(pool["name"]) : Text(p)));
        AddList(facts, "Library variable groups: ", objects.Select(o => Text(o["group"])));
        AddList(facts, "Environments: ", objects.Where(o => o.ContainsKey("deployment")).Select(o => o["environment"] is JsonObject e ? Text(e["name"]) : Text(o["environment"])));
        AddList(facts, "Uses the templates: ", objects.Select(o => Text(o["template"])));

        return new(facts, Check(objects), null);
    }

    private static void AddList(List<string> facts, string title, IEnumerable<string?> values)
    {
        var found = values.OfType<string>().Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (found.Count > 0)
        {
            facts.Add(title + string.Join(", ", found) + ".");
        }
    }

    private static string Trigger(JsonNode? trigger, bool written)
    {
        const string everyPush = "Runs on every push, to any branch.";
        if (!written)
        {
            return everyPush + " (The file has no trigger.)";
        }

        switch (trigger)
        {
            case JsonArray list:
                return $"Runs on a push to {Join(list)}.";
            case JsonObject o:
                var branches = o["branches"] as JsonObject;
                var text = branches?["include"] is JsonArray include ? $"Runs on a push to {Join(include)}"
                    : o["branches"] is JsonArray direct ? $"Runs on a push to {Join(direct)}"
                    : o["tags"] is not null && branches is null ? "Runs on a new tag" : "Runs on a push to any branch";
                if (branches?["exclude"] is JsonArray exclude)
                {
                    text += $", but not to {Join(exclude)}";
                }

                if (o["paths"]?["include"] is JsonArray paths)
                {
                    text += $", when something under {Join(paths)} changes";
                }

                if (o["paths"]?["exclude"] is JsonArray ignored)
                {
                    text += $"; changes only in {Join(ignored)} don't count";
                }

                return text + ".";
            default:
                return Text(trigger) is { } value && value.Equals("none", StringComparison.OrdinalIgnoreCase)
                    ? "Doesn't run on a push." : Text(trigger) is { } branch ? $"Runs on a push to {branch}." : everyPush;
        }
    }

    private static string? PullRequests(JsonObject root)
    {
        if (!root.ContainsKey("pr"))
        {
            return null;
        }

        var pr = root["pr"];
        if (Text(pr) is { } value && value.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return "Doesn't run by itself on pull requests; a branch policy of Azure Repos can still start it.";
        }

        var branches = pr as JsonArray ?? pr?["branches"]?["include"] as JsonArray;
        return (branches is null ? "Runs on pull requests" : $"Runs on pull requests to {Join(branches)}") + " (GitHub and Bitbucket only: Azure Repos uses a branch policy).";
    }

    private static List<string> Check(List<JsonObject> objects)
    {
        var warnings = new List<string>();
        void Warn(string text)
        {
            if (!warnings.Contains(text))
            {
                warnings.Add(text);
            }
        }

        foreach (var o in objects)
        {
            if (Text(o["vmImage"]) is { } image && s_removedImages.Contains(image))
            {
                Warn($"{image} no longer exists as a hosted image: the run fails. Use ubuntu-latest or windows-latest.");
            }

            if (Text(o["task"]) is { } task)
            {
                foreach (var (old, advice) in s_oldTasks.Where(t => task.StartsWith(t.Task, StringComparison.OrdinalIgnoreCase)))
                {
                    Warn(advice);
                }
            }

            if (Text(o["name"]) is { } name && Text(o["value"]) is { } value && LooksSecret(name, value))
            {
                Warn($"The variable {name} has its value written in the file, for anyone who can read the repository. Keep it in a Library variable group, as a secret.");
            }

            if (o["variables"] is JsonObject map)
            {
                foreach (var (key, item) in map)
                {
                    if (Text(item) is { } text && LooksSecret(key, text))
                    {
                        Warn($"The variable {key} has its value written in the file, for anyone who can read the repository. Keep it in a Library variable group, as a secret.");
                    }
                }
            }
        }

        return warnings;
    }

    private static bool LooksSecret(string name, string value) =>
        SecretName().IsMatch(name) && value.Length > 0 && !value.Contains("$(", StringComparison.Ordinal) && !value.Contains("${{", StringComparison.Ordinal) && !value.Contains("$[", StringComparison.Ordinal)
        && !bool.TryParse(value, out _);

    private static JsonArray Items(JsonNode? node) => node is JsonArray list ? list : [];

    private static IEnumerable<JsonObject> Objects(JsonNode? node)
    {
        if (node is JsonObject o)
        {
            yield return o;
        }

        var children = node switch
        {
            JsonObject map => map.Select(p => p.Value),
            JsonArray list => list,
            _ => [],
        };
        foreach (var found in children.SelectMany(Objects))
        {
            yield return found;
        }
    }

    private static string Join(JsonArray list)
    {
        var values = list.Select(Text).OfType<string>().ToList();
        return values.Count == 0 ? "nothing" : values.Count == 1 ? values[0] : string.Join(", ", values[..^1]) + " or " + values[^1];
    }

    private static string? Text(JsonNode? node) => node is JsonValue value ? value.ToString() : null;

    [GeneratedRegex("password|passwd|pwd|secret|token|api_?key|connection_?string", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretName();
}
