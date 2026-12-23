using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DevToolsHub.Repos.Core;

/// <summary>An error or warning of MSBuild, a compiler, NuGet or dotnet format.</summary>
public sealed record BuildMessage(string? File, int? Line, bool IsError, string Code, string Text);

/// <summary>A test that failed, and the line of the workspace's code where it did.</summary>
public sealed record FailedTest(string Name, string Message, string? File, int? Line);

/// <summary>The totals of a test run, and its failures.</summary>
public sealed record TestRunSummary(int Passed, int Failed, int Skipped, IReadOnlyList<FailedTest> Failures)
{
    public int Total => Passed + Failed + Skipped;
}

/// <summary>A package version with a known vulnerability, and the projects that have it.</summary>
public sealed record VulnerablePackage(string Id, string Version, string Severity, bool IsTransitive, IReadOnlyList<string> Projects, IReadOnlyList<string> Advisories);

public sealed record VulnerabilityReport(IReadOnlyList<VulnerablePackage> Packages, IReadOnlyList<string> Sources, IReadOnlyList<string> Problems);

/// <summary>Reads what the dotnet commands of the pull request check write (in English, see DotnetCli).</summary>
public static partial class PrCheckOutput
{
    private const string RequestedSdk = "Requested SDK version:";

    /// <summary>
    /// Why a command failed, in one line: the SDK global.json asks for, when it isn't installed (dotnet then ends with a
    /// list of the ones that are), else the last line it wrote.
    /// </summary>
    public static string Reason(IReadOnlyList<string> lines, int exitCode)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return lines.FirstOrDefault(l => l.TrimStart().StartsWith(RequestedSdk, StringComparison.Ordinal)) is { } requested
            ? $"The .NET SDK {requested.Trim()[RequestedSdk.Length..].Trim()} that global.json asks for isn't installed."
            : lines.LastOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim() ?? $"dotnet ended with code {exitCode}.";
    }

    private const int MaxMessageLines = 8;

    /// <summary>The errors and warnings of a build, restore or format, each once (MSBuild repeats them in its summary).</summary>
    public static IReadOnlyList<BuildMessage> Messages(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var found = new List<BuildMessage>();
        foreach (var line in lines)
        {
            if (Diagnostic().Match(line) is not { Success: true } match)
            {
                continue;
            }

            // "MSBUILD : error MSB1009" and "CSC : error CS5001" name a program, not a file.
            var origin = match.Groups["file"].Value.Trim();
            var hasFile = origin.Contains('/', StringComparison.Ordinal) || origin.Contains('\\', StringComparison.Ordinal) || Path.HasExtension(origin);
            found.Add(new BuildMessage(
                hasFile ? origin : null,
                hasFile && match.Groups["line"].Success ? Number(match.Groups["line"]) : null,
                match.Groups["severity"].Value == "error",
                match.Groups["code"].Value,
                match.Groups["text"].Value.Trim()));
        }

        return [.. found.Distinct()];
    }

    /// <summary>The totals and failures of <c>dotnet test</c>, written by VSTest or by Microsoft.Testing.Platform.</summary>
    public static TestRunSummary Tests(IReadOnlyList<string> lines, bool testingPlatform)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var failures = new List<FailedTest>();
        int passed = 0, failed = 0, skipped = 0;
        var inSummary = false;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if ((testingPlatform ? PlatformFailure() : VsTestFailure()).Match(line) is { Success: true } failure)
            {
                failures.Add(ReadFailure(failure.Groups["name"].Value, lines, i + 1, testingPlatform));
            }
            else if (!testingPlatform && VsTestTotals().Match(line) is { Success: true } totals)
            {
                // One line for each test project.
                failed += Number(totals.Groups["failed"]);
                passed += Number(totals.Groups["passed"]);
                skipped += Number(totals.Groups["skipped"]);
            }
            else if (testingPlatform && line.StartsWith("Test run summary:", StringComparison.Ordinal))
            {
                inSummary = true;
            }
            else if (inSummary && PlatformTotal().Match(line) is { Success: true } total)
            {
                var count = Number(total.Groups["count"]);
                switch (total.Groups["name"].Value)
                {
                    case "failed":
                        failed = count;
                        break;
                    case "succeeded":
                        passed = count;
                        break;
                    default:
                        skipped = count;
                        break;
                }
            }
        }

        return new TestRunSummary(passed, failed, skipped, failures);
    }

    private static FailedTest ReadFailure(string name, IReadOnlyList<string> lines, int start, bool testingPlatform)
    {
        var message = new List<string>();
        string? file = null;
        int? number = null;
        var inStack = false;
        for (var i = start; i < lines.Count; i++)
        {
            var line = lines[i];
            if (testingPlatform ? PlatformNext().IsMatch(line) : VsTestNext().IsMatch(line))
            {
                break;
            }

            var text = line.Trim();
            if (text.StartsWith("at ", StringComparison.Ordinal) || text == "Stack Trace:")
            {
                inStack = true;
                if (StackPlace().Match(text) is { Success: true } place)
                {
                    file = place.Groups["file"].Value;
                    number = Number(place.Groups["line"]);
                    break;
                }
            }
            else if (!inStack && text.Length > 0 && text != "Error Message:" && !PlatformAssembly().IsMatch(text)
                     && message.Count < MaxMessageLines && !message.Contains(text))
            {
                message.Add(text);
            }
        }

        return new FailedTest(name, string.Join('\n', message), file, number);
    }

    /// <summary>
    /// Reads <c>dotnet list package --vulnerable --format json</c>. Null when there is no report in the output (an old
    /// SDK, or an error before it).
    /// </summary>
    public static VulnerabilityReport? Vulnerabilities(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var start = output.IndexOf('{', StringComparison.Ordinal);
        var end = output.LastIndexOf('}');
        if (start < 0 || end < start)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(output.AsMemory(start, end - start + 1));
            var root = document.RootElement;
            if (!root.TryGetProperty("projects", out _))
            {
                return null;
            }

            var found = new List<(string Id, string Version, string Severity, bool Transitive, string Project, string Advisory)>();
            foreach (var project in Items(root, "projects"))
            {
                var name = Path.GetFileName(Text(project, "path").Replace('\\', '/'));
                foreach (var framework in Items(project, "frameworks"))
                {
                    foreach (var (list, transitive) in (ReadOnlySpan<(string, bool)>)[("topLevelPackages", false), ("transitivePackages", true)])
                    {
                        foreach (var package in Items(framework, list))
                        {
                            foreach (var vulnerability in Items(package, "vulnerabilities"))
                            {
                                found.Add((Text(package, "id"), Text(package, "resolvedVersion"), Text(vulnerability, "severity"), transitive, name, Text(vulnerability, "advisoryurl")));
                            }
                        }
                    }
                }
            }

            return new VulnerabilityReport(
                [.. found.GroupBy(f => (Id: f.Id.ToUpperInvariant(), f.Version)).Select(g => new VulnerablePackage(
                        g.First().Id, g.Key.Version, g.MaxBy(f => Rank(f.Severity)).Severity, g.All(f => f.Transitive),
                        [.. g.Select(f => f.Project).Distinct(StringComparer.OrdinalIgnoreCase)],
                        [.. g.Select(f => f.Advisory).Where(a => a.Length > 0).Distinct(StringComparer.Ordinal)]))
                    .OrderByDescending(p => Rank(p.Severity)).ThenBy(p => p.Id, StringComparer.OrdinalIgnoreCase)],
                [.. Items(root, "sources").Where(s => s.ValueKind == JsonValueKind.String).Select(s => s.GetString()!)],
                [.. Items(root, "problems").Where(p => Text(p, "level").Equals("error", StringComparison.OrdinalIgnoreCase)).Select(p => Text(p, "text")).Distinct(StringComparer.Ordinal)]);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static int Number(Group digits) =>
        int.TryParse(digits.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;

    private static int Rank(string severity) => severity.ToUpperInvariant() switch
    {
        "CRITICAL" => 4,
        "HIGH" => 3,
        "MODERATE" => 2,
        "LOW" => 1,
        _ => 0,
    };

    private static JsonElement[] Items(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? [.. list.EnumerateArray()] : [];

    private static string Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;

    // C:\src\Shop\Price.cs(6,11): warning CS0219: The variable... [C:\src\Shop\Shop.csproj::TargetFramework=net10.0]
    [GeneratedRegex(@"^\s*(?<file>[^\s:][^:]*?(?::[\\/][^:]*?)?)(?:\((?<line>\d+)(?:[,-]\d+)*\))?\s*:\s+(?:[a-z]+ )?(?<severity>error|warning)\s+(?<code>[A-Za-z]+[A-Za-z0-9]*)?\s*:\s*(?<text>.*?)(?:\s+\[[^\[\]]+\])?$", RegexOptions.CultureInvariant)]
    private static partial Regex Diagnostic();

    // "  Failed Shop.PriceTests.Adds(a: 1) [27 ms]"
    [GeneratedRegex(@"^  Failed (?<name>\S.*?) \[(?:< )?[\d.,]+ ?[a-z]+(?: [\d.,]+ ?[a-z]+)*\]$", RegexOptions.CultureInvariant)]
    private static partial Regex VsTestFailure();

    [GeneratedRegex(@"^  (?:Passed|Failed|Skipped) \S.* \[(?:< )?[\d.,]+ ?[a-z]+(?: [\d.,]+ ?[a-z]+)*\]$|^(?:Passed|Failed|Skipped)!\s+- |^\s*\[xUnit\.net ", RegexOptions.CultureInvariant)]
    private static partial Regex VsTestNext();

    // "Failed!  - Failed:     1, Passed:     1, Skipped:     1, Total:     3, Duration: 72 ms - Shop.Tests.dll (net10.0)"
    [GeneratedRegex(@"^(?:Passed|Failed|Skipped)!\s+- Failed:\s*(?<failed>\d+), Passed:\s*(?<passed>\d+), Skipped:\s*(?<skipped>\d+), Total:", RegexOptions.CultureInvariant)]
    private static partial Regex VsTestTotals();

    // "failed Shop.PriceTests.Adds(a: 1) (1s 019ms)"
    [GeneratedRegex(@"^failed (?<name>\S.*?) \(\d+[a-z]+(?: \d+[a-z]+)*\)$", RegexOptions.CultureInvariant)]
    private static partial Regex PlatformFailure();

    [GeneratedRegex(@"^(?:passed|failed|skipped|canceled) \S.* \(\d+[a-z]+(?: \d+[a-z]+)*\)$|^\S.* (?:failed with \d+ error|passed \()|^Test run summary:", RegexOptions.CultureInvariant)]
    private static partial Regex PlatformNext();

    [GeneratedRegex(@"^from \S.*\.(?:dll|exe) \(", RegexOptions.CultureInvariant)]
    private static partial Regex PlatformAssembly();

    [GeneratedRegex(@"^  (?<name>failed|succeeded|skipped): (?<count>\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex PlatformTotal();

    // "at Shop.PriceTests.Adds() in /src/PriceTests.cs:line 10" (VSTest), "...PriceTests.cs:10" (the platform)
    [GeneratedRegex(@" in (?<file>\S.*?):(?:line )?(?<line>\d{1,7})$", RegexOptions.CultureInvariant)]
    private static partial Regex StackPlace();
}
