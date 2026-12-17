using System.Text.Json;
using System.Text.RegularExpressions;
using DevToolsHub.EfMigrations.Core.Models;

namespace DevToolsHub.EfMigrations.Core.Services;

/// <summary>Reads what <c>dotnet ef --prefix-output</c> writes.</summary>
public static partial class EfOutput
{
    // dotnet ef pads every prefix to 9 characters: "info:    ", "data:    ", "error:   ", "verbose: ".
    private static readonly (string Prefix, OutputLevel Level)[] Prefixes =
    [
        ("data:", OutputLevel.Data), ("info:", OutputLevel.Info), ("warn:", OutputLevel.Warning),
        ("error:", OutputLevel.Error), ("verbose:", OutputLevel.Verbose),
    ];

    /// <summary>Classifies one line. Lines without a prefix keep the level of their stream.</summary>
    public static OutputLine ParseLine(string line, bool fromStandardError)
    {
        ArgumentNullException.ThrowIfNull(line);
        foreach (var (prefix, level) in Prefixes)
        {
            if (line.StartsWith(prefix, StringComparison.Ordinal))
            {
                var rest = line[prefix.Length..];
                var pad = 0;
                while (pad < rest.Length && rest[pad] == ' ' && prefix.Length + pad < 9)
                {
                    pad++;
                }

                return new OutputLine(level, rest[pad..]);
            }
        }

        return new OutputLine(fromStandardError ? OutputLevel.Error : OutputLevel.Info, line);
    }

    /// <summary>The JSON written on the data lines, or null when there were none.</summary>
    public static string? DataText(IEnumerable<OutputLine> lines)
    {
        var data = lines.Where(l => l.Level == OutputLevel.Data).Select(l => l.Text).ToList();
        return data.Count == 0 ? null : string.Join('\n', data);
    }

    /// <summary>Parses <c>migrations list --json</c>; null when the output holds no list.</summary>
    public static IReadOnlyList<MigrationStatus>? ParseMigrationList(IEnumerable<OutputLine> lines)
    {
        if (DataText(lines) is not { } json)
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var result = new List<MigrationStatus>();
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var name = item.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()! : id.GetString()!;
                bool? applied = item.TryGetProperty("applied", out var a) ? a.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => null,
                } : null;
                result.Add(new MigrationStatus(id.GetString()!, name, applied));
            }

            return result;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The version from <c>dotnet ef --version</c> (its last line), or null.</summary>
    /// <remarks>
    /// dotnet ef writes its banner and version to standard error when its output is redirected, so those lines come
    /// in as errors: a line that is only a version number counts wherever it was written.
    /// </remarks>
    public static string? ParseToolVersion(IEnumerable<OutputLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return lines.Where(l => l.Level is not OutputLevel.Command)
            .Select(l => VersionRegex().Match(l.Text))
            .LastOrDefault(m => m.Success)?.Value;
    }

    /// <summary>The version of <paramref name="package"/> in the table <c>dotnet tool list --global</c> prints, or null.</summary>
    public static string? ParseGlobalToolVersion(IEnumerable<OutputLine> lines, string package)
    {
        ArgumentNullException.ThrowIfNull(lines);
        foreach (var line in lines)
        {
            var cells = line.Text.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (cells.Length >= 2 && cells[0].Equals(package, StringComparison.OrdinalIgnoreCase)
                && VersionRegex().IsMatch(cells[1]))
            {
                return cells[1];
            }
        }

        return null;
    }

    /// <summary>The first error the tool reported, to show in the status bar.</summary>
    public static string? FirstError(IEnumerable<OutputLine> lines) =>
        lines.FirstOrDefault(l => l.Level == OutputLevel.Error && !string.IsNullOrWhiteSpace(l.Text))?.Text.Trim();

    [GeneratedRegex(@"^\s*(\d+\.\d+\.\d+(?:[-+][\w.\-+]*)?)\s*$")]
    private static partial Regex VersionRegex();
}
