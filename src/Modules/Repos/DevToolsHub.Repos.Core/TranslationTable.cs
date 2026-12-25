using System.Globalization;
using System.Text.Json;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Repos.Core;

/// <param name="Texts">The translations by key; the ones left empty aren't here.</param>
/// <param name="Unknown">Keys that no file of the set has.</param>
public sealed record PastedTranslations(IReadOnlyList<KeyValuePair<string, string>> Texts, IReadOnlyList<string> Unknown, string? Error = null);

/// <summary>The translations as cells for Excel, or for whoever translates, and back.</summary>
public static class TranslationTable
{
    public const string DefaultColumn = "Default";

    public static string NameOf(string? language) => language ?? DefaultColumn;

    /// <summary>The rows as they show; a text that isn't in a file is an empty cell.</summary>
    public static string Copy(ResxSet set, IEnumerable<TranslationRow> rows, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(rows);
        return JsonTable.ToExcel(new TableData(["Key", .. set.Files.Select(f => NameOf(f.Language))],
            [.. rows.Select(r => (IReadOnlyList<TableCell>)[Text(r.Key), .. r.Cells.Select(c => Text(c.Line > 0 ? c.Value : null))])]), culture);
    }

    /// <summary>What a language still needs: the key, the text to translate and an empty cell for the translation.</summary>
    public static (string Text, int Count) CopyMissing(ResxSet set, IEnumerable<TranslationRow> rows, string? language, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(rows);
        var index = IndexOf(set, language);
        var missing = rows.Where(r => r.Cells[index].State is TranslationState.Missing or TranslationState.Empty).ToList();
        var from = Enumerable.Range(0, set.Files.Count).FirstOrDefault(i => i != index && missing.Exists(r => !string.IsNullOrEmpty(r.Cells[i].Value)), index == 0 ? set.Files.Count - 1 : 0);
        return (JsonTable.ToExcel(new TableData(["Key", NameOf(set.Files[from].Language), NameOf(language)],
            [.. missing.Select(r => (IReadOnlyList<TableCell>)
                [Text(r.Key), Text(string.IsNullOrEmpty(r.Cells[from].Value) ? r.Cells.FirstOrDefault(c => !string.IsNullOrEmpty(c.Value))?.Value : r.Cells[from].Value), Text(null)])]), culture), missing.Count);
    }

    /// <summary>
    /// Reads the translations of a language: cells copied from Excel or a CSV, with the key first and the translation in the
    /// column of the language or in the last one, or a JSON object of keys and texts.
    /// </summary>
    public static PastedTranslations Read(ResxSet set, string? language, string text)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(text);
        List<KeyValuePair<string, string>> pairs;
        if (JsonTable.LooksLikeJson(text))
        {
            try
            {
                using var json = JsonDocument.Parse(text);
                if (json.RootElement.ValueKind != JsonValueKind.Object || json.RootElement.EnumerateObject().Any(p => p.Value.ValueKind != JsonValueKind.String))
                {
                    return Failed("The JSON has to be one object, with each key and its text.");
                }

                pairs = [.. json.RootElement.EnumerateObject().Select(p => KeyValuePair.Create(p.Name, p.Value.GetString()!))];
            }
            catch (JsonException ex)
            {
                return Failed("The JSON can't be read: " + ex.Message);
            }
        }
        else
        {
            var tabs = text.Contains('\t', StringComparison.Ordinal);
            var rows = (tabs ? '\t' : JsonTable.FindDelimiter(text)) is { } delimiter ? JsonTable.ReadCells(text, delimiter) : null;
            if (rows is null || rows.Count == 0)
            {
                return Failed("Copy at least two columns: the key and its translation.");
            }

            var width = rows.Max(r => r.Count);
            var column = width - 1;
            if (rows[0][0].Trim().Equals("Key", StringComparison.OrdinalIgnoreCase))
            {
                var header = rows[0].Select(c => c.Trim()).ToList();
                var own = header.FindLastIndex(c => c.Equals(NameOf(language), StringComparison.OrdinalIgnoreCase));

                // With three columns the one in the middle is the text to translate, not the translation.
                if (own > 0 && (own == header.Count - 1 || header.Count > 3))
                {
                    column = own;
                }
                else if (header.Count > 1 && set.Files.Any(f => NameOf(f.Language).Equals(header[^1], StringComparison.OrdinalIgnoreCase)))
                {
                    return Failed($"These cells are for {header[^1]}, and {NameOf(language)} is picked.");
                }

                rows = [.. rows.Skip(1)];
            }

            pairs = [.. rows.Where(r => r.Count > column).Select(r => KeyValuePair.Create(r[0], r[column]))];
        }

        var known = set.Files.SelectMany(f => f.Texts).Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        var unknown = new List<string>();
        foreach (var (name, value) in pairs)
        {
            // The ' keeps Excel from running a text that starts with = or -.
            var key = known.Contains(name) ? name : known.Contains(name.Trim()) ? name.Trim() : name.StartsWith('\'') && known.Contains(name[1..]) ? name[1..] : null;
            if (key is null)
            {
                unknown.Add(name);
            }
            else if (!string.IsNullOrWhiteSpace(value))
            {
                texts[key] = value.Length > 1 && value[0] == '\'' && value[1] is '=' or '+' or '-' or '@' ? value[1..] : value;
            }
        }

        return new PastedTranslations([.. texts], unknown, texts.Count > 0 ? null
            : unknown.Count > 0 ? "None of the keys are in these files. The key goes in the first column." : "There is no translation in the last column.");

        static PastedTranslations Failed(string error) => new([], [], error);
    }

    internal static int IndexOf(ResxSet set, string? language) => Math.Max(0, set.Files.ToList().FindIndex(f => f.Language == language));

    private static TableCell Text(string? text) => new(TableCellKind.Text, text ?? string.Empty);
}
