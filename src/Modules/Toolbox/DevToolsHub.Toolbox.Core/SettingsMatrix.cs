using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DevToolsHub.Toolbox.Core;

/// <summary>What a cell of the matrix says about a key in one place.</summary>
public enum SettingCellState
{
    /// <summary>This file (or the Library) sets it.</summary>
    Set,

    /// <summary>Set here to what the base file already says: the line does nothing.</summary>
    Repeated,

    /// <summary>Not in the environment's file: the base file's value is used.</summary>
    FromBase,

    /// <summary>A token (#{Name}#, $(Name), __Name__) nothing here fills in, or empty with a Library that doesn't fill it.</summary>
    NeedsValue,

    /// <summary>There with an empty value, and no Library to compare with: the deployment may fill it in.</summary>
    Empty,

    /// <summary>Other environments set it, and neither this one nor the base file does.</summary>
    Missing,

    /// <summary>Nothing to say: the Library doesn't have it and doesn't need to.</summary>
    None,

    /// <summary>In the Library, but no file has the key or a token with that name: nothing reads it.</summary>
    Unused,

    /// <summary>The code reads it, and no file or Library here sets it.</summary>
    NotInFiles,

    /// <summary>Only this machine sets it: user secrets or launchSettings.json.</summary>
    ThisMachine,

    /// <summary>In the user secrets of this machine, and nothing is wrong with that.</summary>
    UserSecret,

    /// <summary>In the user secrets of this machine and in no file, though the code reads it: forgotten.</summary>
    OnlyUserSecret,
}

/// <summary>What happens to the code when a setting has no value. In the order of what matters most.</summary>
public enum SettingNeed
{
    /// <summary>The code has its own default, or says the value may be absent.</summary>
    Optional,

    /// <summary>The code looks at the value before it uses it, or can't be followed that far.</summary>
    Unknown,

    /// <summary>The code gets null, zero or empty, and doesn't look prepared for it.</summary>
    Expected,

    /// <summary>The code throws without it.</summary>
    Required,
}

/// <summary>A setting the code reads, by its full key.</summary>
public sealed record CodeSetting(string Key, SettingNeed Need)
{
    public bool IsNeeded => Need is SettingNeed.Expected or SettingNeed.Required;
}

public sealed record SettingCell(SettingCellState State, string? Value)
{
    public bool IsProblem => State is SettingCellState.Missing or SettingCellState.NeedsValue or SettingCellState.Unused or SettingCellState.NotInFiles or SettingCellState.OnlyUserSecret;
}

/// <summary>One key with a cell per column.</summary>
public sealed record SettingRow(string Key, IReadOnlyList<SettingCell> Cells)
{
    public bool HasProblem => Cells.Any(c => c.IsProblem);

    /// <summary>True when the environments end up with more than one value.</summary>
    public bool Differs => Cells.Where(c => c.Value is not null && c.State is not (SettingCellState.UserSecret or SettingCellState.OnlyUserSecret)).Select(c => c.Value).Distinct(StringComparer.Ordinal).Skip(1).Any();
}

/// <summary>A file of settings: the base (<see cref="Environment"/> null) or an environment's.</summary>
public sealed record SettingsFile(string? Environment, IReadOnlyList<SettingEntry> Entries);

/// <summary>The variables of an Azure DevOps Library group, and the environment they are for.</summary>
public sealed record SettingsLibrary(string Environment, IReadOnlyList<SettingEntry> Variables);

public sealed record SettingsMatrixResult(IReadOnlyList<string> Columns, IReadOnlyList<SettingRow> Rows);

/// <summary>
/// Every appsettings file of a project side by side, with the Azure DevOps Library next to them: which keys an
/// environment lacks, which tokens have no variable and which variables nothing reads.
/// </summary>
public static partial class SettingsMatrix
{
    public const string Secret = "(secret)";

    public const string UserSecretsColumn = "User secrets";

    /// <param name="code">What the code reads: the settings no file has get a row of their own.</param>
    /// <param name="mayRead">Whether the code may read a key, for the Library's variables no file has.</param>
    /// <param name="thisMachine">The keys this machine sets for Development, outside the files.</param>
    /// <param name="userSecrets">The user secrets of this machine: they get the last column, when there are any.</param>
    /// <param name="isRead">Whether the code surely reads a key: one that is only in the user secrets is then forgotten.</param>
    public static SettingsMatrixResult Build(IReadOnlyList<SettingEntry> baseFile, IReadOnlyList<SettingsFile> environments, IReadOnlyList<SettingsLibrary> libraries,
        IReadOnlyList<CodeSetting>? code = null, IReadOnlyCollection<string>? thisMachine = null, Func<string, bool>? mayRead = null,
        IReadOnlyList<SettingEntry>? userSecrets = null, Func<string, bool>? isRead = null)
    {
        ArgumentNullException.ThrowIfNull(baseFile);
        ArgumentNullException.ThrowIfNull(environments);
        ArgumentNullException.ThrowIfNull(libraries);
        var baseValues = Index(baseFile);
        var files = environments.Select(e => (Name: e.Environment ?? string.Empty, Values: Index(e.Entries))).ToList();
        var groups = libraries.Select(l => (Name: l.Environment, Values: IndexLoose(l.Variables), Used: new HashSet<string>(StringComparer.OrdinalIgnoreCase))).ToList();
        var columns = new List<string> { "Base" };
        columns.AddRange(files.Select(f => f.Name));
        columns.AddRange(groups.Select(g => g.Name + " Library"));
        var secrets = Index(userSecrets ?? []);
        if (secrets.Count > 0)
        {
            columns.Add(UserSecretsColumn);
        }

        var keys = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in baseFile.Concat(environments.SelectMany(e => e.Entries)))
        {
            if (seen.Add(entry.Key))
            {
                keys.Add(entry.Key);
            }
        }

        // A section counts as set when a file has anything in it.
        var needs = new Dictionary<string, SettingNeed>(StringComparer.OrdinalIgnoreCase);
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var setting in code ?? [])
        {
            needs[setting.Key] = needs.TryGetValue(setting.Key, out var need) && need > setting.Need ? need : setting.Need;
            if (!seen.Contains(setting.Key) && !keys.Exists(k => k.StartsWith(setting.Key + ":", StringComparison.OrdinalIgnoreCase)) && added.Add(setting.Key))
            {
                InsertInSection(keys, setting.Key);
            }
        }

        var forgotten = NotInFiles(secrets.Keys, seen).Where(k => isRead?.Invoke(k) == true).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var onlySecret = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in (userSecrets ?? []).Select(s => s.Key).Where(k => !seen.Contains(k) && !added.Contains(k)))
        {
            if (onlySecret.Add(key))
            {
                InsertInSection(keys, key);
            }
        }

        var local = new HashSet<string>(thisMachine ?? [], StringComparer.OrdinalIgnoreCase);
        var rows = new List<SettingRow>(keys.Count);
        foreach (var key in keys)
        {
            var inBase = baseValues.TryGetValue(key, out var baseValue);
            var libraryCells = new SettingCell[groups.Count];
            var filled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < groups.Count; i++)
            {
                var file = files.FirstOrDefault(f => f.Name.Equals(groups[i].Name, StringComparison.OrdinalIgnoreCase)).Values;
                var effective = file is not null && file.TryGetValue(key, out var own) ? own : baseValue;
                libraryCells[i] = LibraryCell(key, effective, groups[i].Values, groups[i].Used);
                if (libraryCells[i].State == SettingCellState.Set)
                {
                    filled.Add(groups[i].Name);
                }
            }

            if (onlySecret.Contains(key))
            {
                // What the files lack is said once, in its own column.
                rows.Add(new SettingRow(key, [.. Enumerable.Repeat(new SettingCell(SettingCellState.None, null), 1 + files.Count), .. libraryCells, .. SecretCell(key)]));
                continue;
            }

            if (added.Contains(key))
            {
                var needed = needs[key] is SettingNeed.Expected or SettingNeed.Required;
                var empty = new SettingCell(needed ? SettingCellState.NotInFiles : SettingCellState.None, null);
                // Without environment files the base file is the one that lacks it.
                rows.Add(new SettingRow(key,
                [
                    files.Count == 0 && filled.Count == 0 ? empty : new(SettingCellState.None, null),
                    .. files.Select(f => filled.Contains(f.Name) ? new(SettingCellState.FromBase, null) : IsLocal(f.Name, key) ? new(SettingCellState.ThisMachine, null) : empty),
                    .. libraryCells,
                    .. SecretCell(key),
                ]));
                continue;
            }

            var required = needs.GetValueOrDefault(key) == SettingNeed.Required;
            var cells = new List<SettingCell>(columns.Count)
            {
                // The base file may leave a value to the environments: that is only a gap where nobody fills it.
                inBase ? new(SettingCellState.Set, baseValue) : new(SettingCellState.None, null),
            };
            foreach (var (name, values) in files)
            {
                var hasLibrary = groups.Any(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                var cell = FileCell(key, values, inBase, baseValue, filled.Contains(name), hasLibrary, required);
                cells.Add((cell.IsProblem || cell.State == SettingCellState.Empty) && IsLocal(name, key) ? new(SettingCellState.ThisMachine, null) : cell);
            }

            cells.AddRange(libraryCells);
            cells.AddRange(SecretCell(key));
            rows.Add(new SettingRow(key, cells));
        }

        // What the Library has and nothing reads: a key renamed in the code, or a typo.
        var unused = new List<string>();
        foreach (var group in groups)
        {
            unused.AddRange(group.Values.Values.Select(v => v.Key).Where(k => !group.Used.Contains(Loose(k)) && !unused.Contains(k, StringComparer.OrdinalIgnoreCase)));
        }

        foreach (var key in unused)
        {
            var cells = Enumerable.Repeat(new SettingCell(SettingCellState.None, null), 1 + files.Count).ToList();
            cells.AddRange(groups.Select(g => g.Values.TryGetValue(Loose(key), out var v) && !g.Used.Contains(Loose(key))
                ? new SettingCell(mayRead?.Invoke(AsKey(key)) == true ? SettingCellState.Set : SettingCellState.Unused, v.Value)
                : new SettingCell(SettingCellState.None, null)));
            cells.AddRange(SecretCell(key));
            rows.Add(new SettingRow(key, cells));
        }

        return new SettingsMatrixResult(columns, rows);

        IEnumerable<SettingCell> SecretCell(string key) => secrets.Count == 0 ? []
            : [secrets.TryGetValue(key, out var value) ? new(forgotten.Contains(key) ? SettingCellState.OnlyUserSecret : SettingCellState.UserSecret, value) : new(SettingCellState.None, null)];

        bool IsLocal(string environment, string key) =>
            environment.Equals("Development", StringComparison.OrdinalIgnoreCase)
            && (local.Contains(key) || (added.Contains(key) && local.Any(l => l.StartsWith(key + ":", StringComparison.OrdinalIgnoreCase))));
    }

    /// <summary>Next to the rest of its section, when there is one.</summary>
    private static void InsertInSection(List<string> keys, string key)
    {
        var section = key.Split(':')[0] + ":";
        var last = keys.FindLastIndex(k => k.StartsWith(section, StringComparison.OrdinalIgnoreCase));
        keys.Insert(last < 0 ? keys.Count : last + 1, key);
    }

    /// <summary>
    /// The keys the files don't have. A section they have, or one more item of a list they have, isn't new to them.
    /// </summary>
    /// <param name="fileKeys">Every key of the files, of all environments.</param>
    public static IReadOnlyList<string> NotInFiles(IEnumerable<string> keys, IEnumerable<string> fileKeys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var known = new HashSet<string>(fileKeys, StringComparer.OrdinalIgnoreCase);
        return [.. keys.Where(k => !IsKnown(k))];

        bool IsKnown(string key)
        {
            var parts = key.Split(':');
            for (var i = 1; i <= parts.Length; i++)
            {
                var section = string.Join(':', parts[..i]);
                if ((i == parts.Length || parts[i].All(char.IsAsciiDigit))
                    && (known.Contains(section) || known.Any(k => k.StartsWith(section + ":", StringComparison.OrdinalIgnoreCase))))
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>The keys the code reads that only the user secrets of this machine have.</summary>
    public static IReadOnlyList<string> Forgotten(SettingsMatrixResult matrix)
    {
        ArgumentNullException.ThrowIfNull(matrix);
        return [.. matrix.Rows.Where(r => r.Cells.Any(c => c.State == SettingCellState.OnlyUserSecret)).Select(r => r.Key)];
    }

    /// <summary>
    /// The variables an environment still needs in its Library, by name only: the token where a file has one, the key
    /// (in <paramref name="style"/>) where nothing does.
    /// </summary>
    public static IReadOnlyList<string> VariablesToAdd(SettingsMatrixResult matrix, string environment, SettingsKeyStyle style)
    {
        ArgumentNullException.ThrowIfNull(matrix);
        return
        [
            .. Lacking(matrix, environment).SelectMany(m => m.Cell.Value is { } value && Tokens(value) is { Count: > 0 } tokens
                    ? tokens.Select(t => t.Name) : [SettingsFlattener.KeyFor(m.Key, style)])
                .Distinct(StringComparer.OrdinalIgnoreCase),
        ];
    }

    /// <summary>The keys no file has for an environment: a Library only fills the ones that are in a file.</summary>
    public static IReadOnlyList<string> KeysToAdd(SettingsMatrixResult matrix, string environment)
    {
        ArgumentNullException.ThrowIfNull(matrix);
        return [.. Lacking(matrix, environment).Where(m => m.Cell.State is SettingCellState.NotInFiles or SettingCellState.Missing).Select(m => m.Key)];
    }

    private static IEnumerable<(string Key, SettingCell Cell)> Lacking(SettingsMatrixResult matrix, string environment)
    {
        // Without a file of its own the environment runs on the base one.
        var file = Math.Max(0, IndexOf(matrix, environment));
        var library = IndexOf(matrix, environment + " Library");
        foreach (var row in matrix.Rows)
        {
            // The Library's cell only has the tokens it doesn't fill.
            var own = row.Cells[file];
            var cell = library >= 0 && (!own.IsProblem || row.Cells[library] is { State: SettingCellState.NeedsValue, Value: not null }) ? row.Cells[library] : own;
            if (cell.State is SettingCellState.NotInFiles or SettingCellState.Missing or SettingCellState.NeedsValue or SettingCellState.Empty)
            {
                yield return (row.Key, cell);
            }
        }
    }

    private static int IndexOf(SettingsMatrixResult matrix, string column)
    {
        for (var i = 0; i < matrix.Columns.Count; i++)
        {
            if (matrix.Columns[i].Equals(column, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static SettingCell FileCell(string key, Dictionary<string, string> values, bool inBase, string? baseValue, bool filled, bool hasLibrary, bool required)
    {
        // An empty value is only a gap next to a Library that doesn't fill it.
        var unfilled = hasLibrary ? SettingCellState.NeedsValue : SettingCellState.Empty;
        if (values.TryGetValue(key, out var value))
        {
            return NeedsValue(value) && !filled ? new(value.Length == 0 ? unfilled : SettingCellState.NeedsValue, value)
                : inBase && value == baseValue ? new(SettingCellState.Repeated, value)
                : new(SettingCellState.Set, value);
        }

        if (!inBase)
        {
            return new(filled ? SettingCellState.FromBase : SettingCellState.Missing, null);
        }

        // An empty value in the base file is often on purpose: only a token, or a Library without the key, makes it a gap.
        return Tokens(baseValue!).Count > 0 && !filled ? new(SettingCellState.NeedsValue, baseValue)
            : (hasLibrary || required) && baseValue!.Length == 0 && !filled ? new(unfilled, baseValue)
            : new(SettingCellState.FromBase, baseValue);
    }

    private static SettingCell LibraryCell(string key, string? effective, Dictionary<string, SettingEntry> variables, HashSet<string> used)
    {
        // By the setting's own name (File Transform, environment variables)...
        if (variables.TryGetValue(Loose(key), out var variable))
        {
            used.Add(Loose(key));
            return new(SettingCellState.Set, variable.Value);
        }

        // ...or by the tokens in its value.
        var tokens = effective is null ? [] : Tokens(effective);
        if (tokens.Count == 0)
        {
            return effective is { Length: 0 } ? new(SettingCellState.NeedsValue, null) : new(SettingCellState.None, null);
        }

        var result = effective!;
        var missing = false;
        foreach (var (text, name) in tokens)
        {
            if (variables.TryGetValue(Loose(name), out var token))
            {
                used.Add(Loose(name));
                result = result.Replace(text, token.Value, StringComparison.Ordinal);
            }
            else
            {
                missing = true;
            }
        }

        return new(missing ? SettingCellState.NeedsValue : SettingCellState.Set, result);
    }

    private static bool NeedsValue(string value) => value.Length == 0 || Tokens(value).Count > 0;

    /// <summary>The tokens in a value, as written and by name: #{Name}#, $(Name), ${Name}, __Name__.</summary>
    internal static IReadOnlyList<(string Text, string Name)> Tokens(string value) =>
        [.. TokenRegex().Matches(value).Select(m => (m.Value, m.Groups["name"].Value))];

    // "A:B", "A__B" and "A.B" are the same setting in a Library.
    private static string Loose(string key) =>
        AsKey(key).ToUpperInvariant();

    /// <summary>The key a variable's name stands for: "A__B" and "A.B" are "A:B".</summary>
    public static string AsKey(string variable)
    {
        ArgumentNullException.ThrowIfNull(variable);
        return variable.Replace("__", ":", StringComparison.Ordinal).Replace('.', ':');
    }

    private static Dictionary<string, string> Index(IReadOnlyList<SettingEntry> entries)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            values[entry.Key] = entry.Value;
        }

        return values;
    }

    private static Dictionary<string, SettingEntry> IndexLoose(IReadOnlyList<SettingEntry> entries)
    {
        var values = new Dictionary<string, SettingEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            values[Loose(entry.Key)] = entry;
        }

        return values;
    }

    /// <summary>
    /// Reads the variables of a Library group: the JSON of <c>az pipelines variable-group show</c>, rows copied from
    /// the web page (name, tab, value), key=value lines, or a flat JSON object. Secrets come without a value.
    /// </summary>
    public static FlattenResult ReadLibrary(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return new([], "Nothing to read.");
        }

        if (trimmed[0] == '{')
        {
            try
            {
                if (JsonNode.Parse(trimmed) is JsonObject root)
                {
                    var variables = root["variables"] as JsonObject ?? root;
                    if (variables.Count > 0 && variables.All(p => p.Value is JsonObject o && (o.ContainsKey("value") || o.ContainsKey("isSecret"))))
                    {
                        return new([.. variables.Select(p => new SettingEntry(p.Key, p.Value!["value"]?.ToString() ?? Secret))], null);
                    }
                }
            }
            catch (JsonException ex)
            {
                return new([], "Not valid JSON: " + ex.Message);
            }
        }

        var lines = trimmed.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0).ToList();
        if (trimmed[0] is not ('{' or '[') && lines.TrueForAll(l => l.Contains('\t', StringComparison.Ordinal)))
        {
            return new([.. lines.Select(l => l.Split('\t', 2)).Where(p => p[0].Trim().Length > 0)
                .Where((p, i) => i > 0 || !p[0].Trim().Equals("Name", StringComparison.OrdinalIgnoreCase))
                .Select(p => new SettingEntry(p[0].Trim(), Hidden(p[1].Trim())))], null);
        }

        var pairs = SettingsFlattener.ReadPairs(trimmed, out var error);
        return error is null ? new([.. pairs.Select(p => new SettingEntry(p.Key, Hidden(p.Value)))], null) : new([], error);
    }

    private static string Hidden(string value) => value.Length > 0 && value.All(c => c is '*' or '•') ? Secret : value;

    /// <summary>The matrix for a spreadsheet, as CSV. <paramref name="show"/> decides how a value is written (masked, say).</summary>
    public static string ToCsv(IReadOnlyList<string> columns, IEnumerable<SettingRow> rows, Func<string, SettingCell, string> show)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(show);
        var sb = new StringBuilder();
        sb.AppendJoin(',', columns.Prepend("Key").Select(Quote)).AppendLine();
        foreach (var row in rows)
        {
            sb.AppendJoin(',', row.Cells.Select(c => show(row.Key, c)).Prepend(row.Key).Select(Quote)).AppendLine();
        }

        return sb.ToString();
    }

    // A value that starts like a formula gets a ' so a spreadsheet shows it instead of running it.
    private static string Quote(string value) =>
        "\"" + (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' ? "'" + value : value).Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    [GeneratedRegex(@"#\{(?<name>[^{}#]+)\}#?|\$\((?<name>[^()]+)\)|\$\{(?<name>[^{}]+)\}|__(?<name>[A-Za-z][\w.\-]*?)__")]
    private static partial Regex TokenRegex();
}
