namespace DevToolsHub.Repos.Core;

/// <summary>
/// How far an .editorconfig goes on one scale (security, reliability, code style...): 0 to 100, with what counts and
/// what is still off.
/// </summary>
public sealed record EditorConfigScore(string Scale, int Percent, string Detail, IReadOnlyList<string> Missing)
{
    /// <summary>A to E, like an energy label: A from 90, B from 75, C from 55, D from 35.</summary>
    public string Grade => GradeOf(Percent);

    public static string GradeOf(int percent) => percent switch
    {
        >= 90 => "A",
        >= 75 => "B",
        >= 55 => "C",
        >= 35 => "D",
        _ => "E",
    };
}

/// <summary>
/// Scores an .editorconfig on a few scales, so its owner sees where it is strong and where it can go further.
/// Analyzer scales count the CA rules of their categories: a rule that the build reports (warning or error) counts
/// whole, one only the editor shows (suggestion) counts half. The severity is the file's own (by rule, by category or
/// for every analyzer) or, when the file says nothing, the rule's default. Only the sections that cover every C# file
/// count ([*], [*.cs], [*.{cs,vb}]...), not the ones for a folder (tests/**.cs).
/// </summary>
public static class EditorConfigScoring
{
    private static readonly string[] s_editorKeys = ["indent_style", "indent_size", "charset", "insert_final_newline", "trim_trailing_whitespace"];

    /// <summary>The analyzer scales and the CA categories each one counts.</summary>
    private static readonly (string Scale, string[] Groups)[] s_analyzerScales =
    [
        ("Security", ["Security"]),
        ("Reliability", ["Reliability"]),
        ("Performance", ["Performance"]),
        ("Usage", ["Usage"]),
        ("Design and maintainability", ["Design", "Maintainability", "Naming"]),
    ];

    public static IReadOnlyList<string> Scales { get; } =
        ["Editor basics", "Code style", .. s_analyzerScales.Select(s => s.Scale)];

    public static IReadOnlyList<EditorConfigScore> Score(string? text) => Score(EditorConfigDocument.Parse(text));

    public static IReadOnlyList<EditorConfigScore> Score(EditorConfigDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var all = Effective(doc, s => s.Glob is "*" or "**");
        var code = Effective(doc, s => s.CoversCSharp && !s.Glob.Contains('/', StringComparison.Ordinal));
        var scores = new List<EditorConfigScore> { EditorBasics(doc, all), CodeStyle(doc, code) };
        foreach (var (scale, groups) in s_analyzerScales)
        {
            scores.Add(Analyzers(scale, groups, code));
        }

        return scores;
    }

    /// <summary>The average of the scales.</summary>
    public static int Overall(IReadOnlyList<EditorConfigScore> scores)
    {
        ArgumentNullException.ThrowIfNull(scores);
        return scores.Count == 0 ? 0 : (int)Math.Round(scores.Average(s => s.Percent));
    }

    /// <summary>The values that apply, section after section (the last one wins, as in the editors and the compiler).</summary>
    private static Dictionary<string, string> Effective(EditorConfigDocument doc, Func<EditorConfigSection, bool> applies)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var section in doc.Sections.Where(s => !s.IsPreamble && applies(s)))
        {
            foreach (var property in doc.Properties(section.Index))
            {
                values[property.Key] = property.Value;
            }
        }

        return values;
    }

    private static EditorConfigScore EditorBasics(EditorConfigDocument doc, Dictionary<string, string> all)
    {
        var missing = new List<string>();
        if (!doc.IsRoot)
        {
            missing.Add("root = true (at the top)");
        }

        missing.AddRange(s_editorKeys.Where(k => !all.ContainsKey(k)).Select(k => $"{k} in [*]"));
        var total = s_editorKeys.Length + 1;
        var have = total - missing.Count;
        return new EditorConfigScore("Editor basics", Percent(have, total), $"{have} of {total}: root, indentation, charset, final new line, trailing spaces", missing);
    }

    private static EditorConfigScore CodeStyle(EditorConfigDocument doc, Dictionary<string, string> code)
    {
        var options = EditorConfigRules.All.Where(r => r.Category is EditorConfigCategory.DotnetStyle or EditorConfigCategory.CSharpStyle
            && !r.Key.StartsWith("visual_basic_", StringComparison.Ordinal)).ToList();
        var formatting = EditorConfigRules.All.Where(r => r.Category is EditorConfigCategory.DotnetFormatting or EditorConfigCategory.CSharpFormatting
            && !r.Key.StartsWith("visual_basic_", StringComparison.Ordinal)).ToList();
        var styleRules = EditorConfigRules.All.Where(r => r.Category == EditorConfigCategory.Analyzers && r.DiagnosticId is { } id
            && id.StartsWith("IDE", StringComparison.Ordinal)).ToList();

        var optionsSet = options.Count(r => code.ContainsKey(r.Key));
        var formattingSet = formatting.Count(r => code.ContainsKey(r.Key));
        var naming = code.Keys.Any(k => k.StartsWith("dotnet_naming_rule.", StringComparison.Ordinal));
        var enforced = styleRules.Sum(r => Weight(Severity(r, "Style", code)));

        // Options pinned down 50%, formatting 20%, naming rules 15%, style rules the build or the editor reports 15%.
        var value = (0.5 * optionsSet / Math.Max(1, options.Count))
                    + (0.2 * formattingSet / Math.Max(1, formatting.Count))
                    + (naming ? 0.15 : 0)
                    + (0.15 * enforced / Math.Max(1, styleRules.Count));
        var missing = new List<string>();
        if (!naming)
        {
            missing.Add("naming rules (I for interfaces, _camelCase fields...)");
        }

        missing.AddRange(options.Where(r => !code.ContainsKey(r.Key)).Select(r => $"{r.Key} ({r.Title})"));
        var detail = $"{optionsSet} of {options.Count} style options and {formattingSet} of {formatting.Count} formatting options set"
                     + (naming ? ", naming rules" : ", no naming rules")
                     + $", {styleRules.Count(r => Weight(Severity(r, "Style", code)) >= 1)} IDE rules in the build";
        return new EditorConfigScore("Code style", (int)Math.Round(value * 100), detail, missing);
    }

    private static EditorConfigScore Analyzers(string scale, string[] groups, Dictionary<string, string> code)
    {
        var rules = EditorConfigRules.All.Where(r => r.Category == EditorConfigCategory.Analyzers && r.DiagnosticId is { } id
            && id.StartsWith("CA", StringComparison.Ordinal) && r.Group is { } g && groups.Contains(g)).ToList();
        var weights = rules.Select(r => (Rule: r, Weight: Weight(Severity(r, r.Group!, code)))).ToList();
        var build = weights.Count(w => w.Weight >= 1);
        var editor = weights.Count(w => w.Weight is > 0 and < 1);
        var value = weights.Sum(w => w.Weight) / Math.Max(1, rules.Count);
        var detail = $"{build} of {rules.Count} rules reported by the build" + (editor > 0 ? $", {editor} only in the editor" : string.Empty);
        var missing = weights.Where(w => w.Weight < 1)
            .OrderBy(w => w.Rule.Mode switch { "Minimum" => 0, "Recommended" => 1, "All" => 2, _ => 3 })
            .Select(w => w.Rule.Title.StartsWith(w.Rule.DiagnosticId!, StringComparison.OrdinalIgnoreCase) ? w.Rule.Title : $"{w.Rule.DiagnosticId} {w.Rule.Title}")
            .ToList();
        return new EditorConfigScore(scale, (int)Math.Round(value * 100), detail, missing);
    }

    /// <summary>The severity a rule ends up with: its own key, its category's, every analyzer's, or its default.</summary>
    private static string? Severity(EditorConfigRule rule, string group, Dictionary<string, string> code)
    {
        if (code.TryGetValue(rule.Key, out var own) && !string.Equals(own, "default", StringComparison.OrdinalIgnoreCase))
        {
            return own;
        }

        if (code.TryGetValue($"dotnet_analyzer_diagnostic.category-{group}.severity", out var category))
        {
            return category;
        }

        return code.TryGetValue("dotnet_analyzer_diagnostic.severity", out var every) ? every : rule.Default;
    }

    /// <summary>1 when the build reports it, half when only the editor shows it.</summary>
    private static double Weight(string? severity) => severity?.Trim().ToLowerInvariant() switch
    {
        "error" or "warning" => 1,
        "suggestion" => 0.5,
        _ => 0,
    };

    private static int Percent(int have, int total) => total == 0 ? 0 : (int)Math.Round(100.0 * have / total);
}
