using System.Globalization;
using System.Text;

namespace DevToolsHub.HttpFile.Core.Services.OpenApi;

/// <summary>What a change does to a client written for the old version. The worst comes first.</summary>
public enum OpenApiImpact
{
    /// <summary>A call that works today fails, or loses something.</summary>
    Breaks,

    /// <summary>Calls go through, but the client may trip on what comes back, or stop compiling once it is generated again.</summary>
    MayBreak,

    /// <summary>Only an addition, or the API became less strict.</summary>
    Safe,
}

/// <summary>One difference between two versions of an API. The same change in a shared schema is one change with many operations.</summary>
/// <param name="Location">Where: "Book.title", "query parameter page"; empty for a whole operation.</param>
/// <param name="What">The change in a few words.</param>
/// <param name="Before">What the old version says, when there is something to show.</param>
/// <param name="After">What the new version says.</param>
/// <param name="Why">What it does to a client.</param>
public sealed record OpenApiChange(OpenApiImpact Impact, string Location, string What, string? Before, string? After, string Why)
{
    /// <summary>The operations it reaches: "GET /books/{id}".</summary>
    public IReadOnlyList<string> Operations { get; init; } = [];

    /// <summary>One line per operation when each one changed in its own way (a renamed operationId).</summary>
    public IReadOnlyList<string> Details { get; init; } = [];

    /// <summary>The operation when there is only one, or how many.</summary>
    public string OperationsText => Operations.Count switch
    {
        0 => "The whole API",
        1 => Operations[0],
        _ => string.Create(CultureInfo.InvariantCulture, $"{Operations.Count} operations"),
    };
}

/// <summary>The differences between two OpenAPI descriptions, the ones that break clients first.</summary>
/// <param name="Notices">What couldn't be read or isn't compared: with any of these, "nothing breaks" isn't the whole story.</param>
public sealed record OpenApiComparison(string OldName, string NewName, int OldOperations, int NewOperations,
    IReadOnlyList<OpenApiChange> Changes, IReadOnlyList<string> Notices)
{
    public int Count(OpenApiImpact impact) => Changes.Count(c => c.Impact == impact);

    public static string ImpactText(OpenApiImpact impact) => impact switch
    {
        OpenApiImpact.Breaks => "Breaks clients",
        OpenApiImpact.MayBreak => "May break",
        _ => "Safe",
    };

    /// <summary>The answer in one sentence.</summary>
    public string Verdict
    {
        get
        {
            if (Changes.Count == 0)
            {
                return "No differences that a client can notice.";
            }

            var (breaks, may, safe) = (Count(OpenApiImpact.Breaks), Count(OpenApiImpact.MayBreak), Count(OpenApiImpact.Safe));
            var first = breaks == 0 ? "Nothing here breaks clients" : breaks == 1 ? "1 change breaks clients" : $"{breaks} changes break clients";
            return $"{first} · {may} may break them · {safe} {(safe == 1 ? "is" : "are")} safe";
        }
    }

    /// <summary>The changes as Markdown, for a pull request or a message to who uses the API.</summary>
    public string ToMarkdown(IEnumerable<OpenApiChange>? changes = null)
    {
        var text = new StringBuilder();
        text.Append("# ").Append(OldName).Append(" → ").Append(NewName).Append("\n\n").Append(Verdict).Append(".\n");
        foreach (var group in (changes ?? Changes).GroupBy(c => c.Impact).OrderBy(g => g.Key))
        {
            text.Append("\n## ").Append(ImpactText(group.Key)).Append("\n\n");
            foreach (var change in group)
            {
                text.Append("- ");
                if (change.Location.Length > 0)
                {
                    text.Append(Code(change.Location)).Append(": ");
                }

                text.Append(change.What);
                if (change.Before is not null || change.After is not null)
                {
                    text.Append(" (").Append(Code(change.Before ?? "nothing")).Append(" → ").Append(Code(change.After ?? "nothing")).Append(')');
                }

                text.Append(". ").Append(change.Why).Append('\n');
                foreach (var line in change.Details.Count > 0 ? change.Details : change.Operations)
                {
                    text.Append("  - ").Append(Code(line)).Append('\n');
                }
            }
        }

        if (Notices.Count > 0)
        {
            text.Append("\n## Not compared\n\n");
            foreach (var notice in Notices)
            {
                text.Append("- ").Append(notice).Append('\n');
            }
        }

        return text.ToString();
    }

    private static string Code(string text) => "`" + text.ReplaceLineEndings(" ").Replace('`', '\'') + "`";
}
