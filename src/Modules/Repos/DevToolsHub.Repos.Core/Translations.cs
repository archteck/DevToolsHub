using System.Text.RegularExpressions;

namespace DevToolsHub.Repos.Core;

public enum TranslationState
{
    Translated,

    /// <summary>The same text as the default: a word both languages share, or one still to translate.</summary>
    Same,

    /// <summary>Not in this file, and the reader still gets the right language: pt for pt-PT.</summary>
    FromParent,

    /// <summary>Not in this file, and not this file's to have: the default has no text for it, or the parent language is the one that lacks it.</summary>
    None,

    Missing,

    /// <summary>There without a text: the app shows nothing, not even the default.</summary>
    Empty,

    /// <summary>The placeholders, {0}, aren't the ones of the default.</summary>
    Placeholders,

    /// <summary>The file couldn't be read.</summary>
    Unknown,
}

/// <param name="Value">What the app shows from here or from the parent language; null when neither has it.</param>
/// <param name="Detail">The parent language it comes from or belongs in, or what is wrong with the placeholders.</param>
/// <param name="Line">Where it is in the file; 0 when it isn't.</param>
public sealed record TranslationCell(TranslationState State, string? Value = null, string? Detail = null, int Line = 0)
{
    public bool IsProblem => State is TranslationState.Missing or TranslationState.Empty or TranslationState.Placeholders;
}

/// <param name="Cells">One for each file of the set, in the same order.</param>
public sealed record TranslationRow(string Key, string? Comment, IReadOnlyList<TranslationCell> Cells)
{
    public bool HasProblem => Cells.Any(c => c.IsProblem);

    public bool HasSame => Cells.Any(c => c.State == TranslationState.Same);
}

/// <summary>The texts of a <see cref="ResxSet"/> key by key, with what each language lacks.</summary>
public static partial class Translations
{
    public static IReadOnlyList<TranslationRow> Compare(ResxSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        var byKey = set.Files.Select(f => f.Texts.ToDictionary(t => t.Key, StringComparer.Ordinal)).ToList();
        var rows = new List<TranslationRow>();
        foreach (var key in set.Files.SelectMany(f => f.Texts).Select(t => t.Key).Distinct(StringComparer.Ordinal))
        {
            var texts = byKey.Select(k => k.GetValueOrDefault(key)).ToList();
            rows.Add(new TranslationRow(key, texts.FirstOrDefault(t => t?.Comment is not null)?.Comment, [.. set.Files.Select((_, i) => CellOf(set, key, texts, i))]));
        }

        return rows;
    }

    private static TranslationCell CellOf(ResxSet set, string key, List<ResxText?> texts, int index)
    {
        var file = set.Files[index];
        if (file.Error is not null)
        {
            return new TranslationCell(TranslationState.Unknown);
        }

        var own = texts[index];
        var original = set.HasDefault ? texts[0] : null;
        if (own is null)
        {
            return Absent(set, texts, file.Language, original);
        }

        if (file.Language is null)
        {
            return new TranslationCell(TranslationState.Translated, own.Value, Line: own.Line);
        }

        // Without a default file the key is usually the text itself; otherwise the first language that has it.
        var reference = original?.Value ?? (set.HasDefault ? null : Placeholders(key).Count > 0 ? key : texts.First(t => t is not null)!.Value);
        if (own.Value.Length == 0)
        {
            var isMeant = set.HasDefault ? string.IsNullOrWhiteSpace(original?.Value) : texts.TrueForAll(t => string.IsNullOrWhiteSpace(t?.Value));
            return new TranslationCell(isMeant ? TranslationState.Translated : TranslationState.Empty, own.Value, Line: own.Line);
        }

        if (!string.IsNullOrEmpty(reference) && DifferentPlaceholders(reference, own.Value) is { } difference)
        {
            return new TranslationCell(TranslationState.Placeholders, own.Value, difference, own.Line);
        }

        var isSame = original is not null && original.Value == own.Value && own.Value.Any(char.IsLetter) && !SpeaksDefault(set, file.Language);
        return new TranslationCell(isSame ? TranslationState.Same : TranslationState.Translated, own.Value, Line: own.Line);
    }

    private static TranslationCell Absent(ResxSet set, List<ResxText?> texts, string? language, ResxText? original)
    {
        if (language is null)
        {
            // Only some languages have it; when the default file can't be read, nobody can tell.
            return new TranslationCell(TranslationState.Missing);
        }

        string? nearest = null;
        foreach (var parent in ResxFiles.Parents(language))
        {
            nearest ??= set.Files.FirstOrDefault(f => f.Language == parent)?.Language;
            for (var i = 0; i < texts.Count; i++)
            {
                if (texts[i] is { } text && set.Files[i].Language == parent)
                {
                    return new TranslationCell(TranslationState.FromParent, text.Value, parent);
                }
            }
        }

        if (nearest is not null)
        {
            // The parent language says it is missing: once is enough.
            return new TranslationCell(TranslationState.None, Detail: nearest);
        }

        if (!set.HasDefault)
        {
            return new TranslationCell(texts.TrueForAll(t => string.IsNullOrWhiteSpace(t?.Value)) ? TranslationState.None : TranslationState.Missing);
        }

        return original is null || string.IsNullOrWhiteSpace(original.Value) ? new TranslationCell(TranslationState.None)
            : SpeaksDefault(set, language) ? new TranslationCell(TranslationState.FromParent, original.Value, "the default")
            : new TranslationCell(TranslationState.Missing);
    }

    private static bool SpeaksDefault(ResxSet set, string language) =>
        set.DefaultLanguage is { } own && ResxFiles.BaseLanguage(own) == ResxFiles.BaseLanguage(language);

    /// <summary>What the placeholders of a translation lack or have more, or null when they are the same, in any order.</summary>
    public static string? DifferentPlaceholders(string original, string translation)
    {
        var wanted = Placeholders(original);
        var has = Placeholders(translation);
        var parts = new List<string>();
        if (wanted.Except(has).ToList() is { Count: > 0 } lacks)
        {
            parts.Add("lacks " + string.Join(", ", lacks.Select(p => $"{{{p}}}")));
        }

        if (has.Except(wanted).ToList() is { Count: > 0 } more)
        {
            parts.Add("has " + string.Join(", ", more.Select(p => $"{{{p}}}")) + " more");
        }

        return parts.Count == 0 ? null : string.Join(" and ", parts);
    }

    private static SortedSet<string> Placeholders(string text) =>
        new(Placeholder().Matches(text.Replace("{{", string.Empty, StringComparison.Ordinal).Replace("}}", string.Empty, StringComparison.Ordinal)).Select(m => m.Groups[1].Value), StringComparer.Ordinal);

    [GeneratedRegex(@"\{(\d+|[A-Za-z_]\w*)(?:,\s*-?\d+)?(?::[^{}]*)?\}")]
    private static partial Regex Placeholder();
}
