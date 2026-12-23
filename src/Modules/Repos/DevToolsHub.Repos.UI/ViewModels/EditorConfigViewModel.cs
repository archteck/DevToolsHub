using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>A folder of the workspace that has, or can get, an .editorconfig.</summary>
public sealed partial class EditorConfigFolderViewModel(string path, string name) : ObservableObject
{
    public string Path { get; } = path;

    public string Name { get; } = name;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText), nameof(StateClass))]
    private int _keyCount = -1;

    public string StateText => KeyCount switch
    {
        < 0 => "No .editorconfig",
        1 => "1 setting",
        _ => $"{KeyCount} settings",
    };

    public string StateClass => KeyCount < 0 ? "warn" : "good";
}

/// <summary>A section of the file, as the combo box shows it.</summary>
public sealed record EditorConfigSectionOption(EditorConfigSection Section, string Display);

/// <summary>What the middle list shows: the keys of a category, every key set in the section, or the naming rules.</summary>
public sealed record EditorConfigCategoryOption(string Title, EditorConfigCategory? Category, bool IsNaming = false, bool IsSet = false, bool IsProfiles = false);

/// <summary>One scale of the score: the file's value, the picked profile's, and what is still off.</summary>
public sealed class EditorConfigScoreRowViewModel(EditorConfigScore mine, EditorConfigScore? profile, string? better)
{
    public string Scale => mine.Scale;

    public int Percent => mine.Percent;

    public string Value => $"{mine.Grade} {mine.Percent}";

    public string GradeClass => mine.Percent switch { >= 75 => "good", >= 35 => "warn", _ => "bad" };

    public string ProfileValue => profile is null ? string.Empty : $"{profile.Grade} {profile.Percent}";

    public bool ProfileIsHigher => profile is not null && profile.Percent > mine.Percent;

    public bool ProfileIsLower => profile is not null && profile.Percent < mine.Percent;

    public string Detail => mine.Detail;

    /// <summary>What would raise it: a profile that goes further, and the first things still off.</summary>
    public string Advice
    {
        get
        {
            var parts = new List<string>();
            if (better is not null)
            {
                parts.Add(better);
            }

            if (mine.Missing.Count > 0)
            {
                parts.Add("Still off: " + string.Join("; ", mine.Missing.Take(4)) + (mine.Missing.Count > 4 ? $"; and {mine.Missing.Count - 4} more." : "."));
            }

            return parts.Count == 0 ? "Nothing left to turn on." : string.Join(" ", parts);
        }
    }

    public string Tip => Detail + Environment.NewLine + Advice;
}

/// <summary>A profile in the list: one of the app's, or the SDK's own template (read when first picked).</summary>
public sealed partial class EditorConfigProfileViewModel(string id, string title, string description, string? text) : ObservableObject
{
    public string Id { get; } = id;

    public string Title { get; } = title;

    public string Description { get; } = description;

    /// <summary>The profile's file; null for the SDK template until dotnet new has run.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SizeText))]
    private string? _text = text;

    private IReadOnlyList<EditorConfigScore>? _scores;

    /// <summary>The profile's own score on each scale.</summary>
    public IReadOnlyList<EditorConfigScore> Scores => _scores ??= Text is null ? [] : EditorConfigScoring.Score(Text);

    partial void OnTextChanged(string? value) => _scores = null;

    public string SizeText
    {
        get
        {
            if (Text is null)
            {
                return "Made by dotnet new editorconfig when picked";
            }

            var doc = EditorConfigDocument.Parse(Text);
            var keys = doc.Sections.Sum(s => doc.Properties(s.Index).Count);
            var sections = doc.Sections.Count(s => !s.IsPreamble);
            var overall = EditorConfigScoring.Overall(Scores);
            return $"{keys} settings in {sections} sections · score {EditorConfigScore.GradeOf(overall)} ({overall})";
        }
    }
}

/// <summary>A key that goes with the selected one, as a button that opens it.</summary>
public sealed record EditorConfigRelated(string Text, string Key);

/// <summary>A value and the code that shows it, for the details panel.</summary>
public sealed record EditorConfigExample(string Value, string Code, bool IsCurrent);

/// <summary>One key of the section: the rule behind it (null for keys this app doesn't know) and its value.</summary>
public sealed partial class EditorConfigRowViewModel : ObservableObject
{
    public const string NotSet = "(not set)";

    private readonly EditorConfigViewModel _owner;
    private bool _loading;

    public EditorConfigRowViewModel(EditorConfigViewModel owner, string key, EditorConfigRule? rule)
    {
        _owner = owner;
        Key = key;
        Rule = rule;
    }

    public string Key { get; }

    public EditorConfigRule? Rule { get; }

    public string Title => Rule?.Title ?? Key;

    /// <summary>The Microsoft page of the rule behind this key (CA, IDE, CS, IL), or null.</summary>
    public string? DocsUrl => EditorConfigRules.DocsUrl(Rule?.DiagnosticId ?? EditorConfigRules.DiagnosticIdOf(Key) ?? CodeQualityId(Key));

    public bool HasDocs => DocsUrl is not null;

    private static string? CodeQualityId(string key)
    {
        var parts = key.Split('.');
        return parts.Length == 3 && parts[0].Equals("dotnet_code_quality", StringComparison.OrdinalIgnoreCase) ? parts[1].ToUpperInvariant() : null;
    }

    public string Description => Rule?.Description ?? "A key this app doesn't know (another tool's, or a newer rule). Its value is kept as it is; change it here or in the text.";

    public bool IsAnalyzer => Rule?.Category == EditorConfigCategory.Analyzers || EditorConfigRules.DiagnosticIdOf(Key) is not null;

    /// <summary>The IDE rule whose severity goes with this option ("IDE0011"), for options, not for analyzer rows.</summary>
    public string? DiagnosticId => IsAnalyzer ? null : Rule?.DiagnosticId;

    public bool HasSeverity => DiagnosticId is not null;

    public bool IsFreeText => Rule is null || Rule.FreeText;

    public string DefaultText => Rule?.Default is { } d ? $"Default: {d}" : string.Empty;

    /// <summary>The rule's group, and when the SDK makes it a warning: "Performance · warning in Recommended".</summary>
    public string MetaText
    {
        get
        {
            if (Rule is null)
            {
                return IsAnalyzer ? "Not in this app's catalog" : string.Empty;
            }

            var parts = new List<string>();
            if (Rule.Group is { } group)
            {
                parts.Add(group);
            }

            if (Rule.Category == EditorConfigCategory.Analyzers && Rule.DiagnosticId is not null)
            {
                parts.Add(Rule.Default switch
                {
                    "none" => "off by default",
                    null => "default set by the rule",
                    { } d => $"{d} by default",
                });
                if (Rule.Mode is { } mode)
                {
                    parts.Add($"a warning from AnalysisMode {mode}");
                }
            }

            return string.Join(" · ", parts);
        }
    }

    public bool HasMeta => MetaText.Length > 0;

    /// <summary>For a row in the middle list: "Design · Recommended".</summary>
    public string ListMeta => Rule is { Group: { } group } ? (Rule.Mode is { } mode && Rule.Category == EditorConfigCategory.Analyzers ? $"{group} · {mode}" : group) : string.Empty;

    /// <summary>The keys that go with this one: an IDE rule's options, the rules an option configures, the options of a CA rule.</summary>
    public IReadOnlyList<EditorConfigRelated> Related
    {
        get
        {
            if (Rule is null)
            {
                return [];
            }

            var list = new List<EditorConfigRelated>();
            foreach (var related in Rule.Related)
            {
                list.Add(related.StartsWith("CA", StringComparison.Ordinal) && related.All(char.IsLetterOrDigit)
                    ? new EditorConfigRelated(related, EditorConfigRules.DiagnosticKey(related))
                    : new EditorConfigRelated(related, related));
            }

            if (Rule.Category == EditorConfigCategory.Analyzers && Rule.DiagnosticId is { } id)
            {
                list.AddRange(EditorConfigRules.All
                    .Where(r => r.Category == EditorConfigCategory.AnalyzerOptions && r.Related.Contains(id, StringComparer.Ordinal))
                    .Select(r => new EditorConfigRelated(r.Key["dotnet_code_quality.".Length..], r.Key)));
                list.AddRange(EditorConfigRules.All
                    .Where(r => r.Category != EditorConfigCategory.Analyzers && r.DiagnosticId == id && list.All(x => x.Key != r.Key))
                    .Select(r => new EditorConfigRelated(r.Key, r.Key)));
            }

            return list;
        }
    }

    public bool HasRelated => Related.Count > 0;

    public string RelatedTitle => Rule?.Category == EditorConfigCategory.AnalyzerOptions ? "Rules that read it" : "Options of this rule";

    public string ValuesText => Rule is null ? string.Empty : (IsFreeText ? "For example: " : "Values: ") + string.Join(" · ", Rule.Values);

    [ObservableProperty]
    private IReadOnlyList<string> _options = [NotSet];

    /// <summary>The value without a <c>:severity</c> suffix; <see cref="NotSet"/> when the section doesn't set it.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsSet), nameof(Examples), nameof(TextValue))]
    private string _value = NotSet;

    [ObservableProperty]
    private string _severity = NotSet;

    /// <summary>Where the severity comes from: "dotnet_diagnostic.IDE0011.severity" or "the :warning suffix".</summary>
    [ObservableProperty]
    private string _severitySource = string.Empty;

    public bool IsSet => Value != NotSet;

    /// <summary>The other sections that set this key: "[*.cs] line 91: false:silent".</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasElsewhere))]
    private string _elsewhere = string.Empty;

    public bool HasElsewhere => Elsewhere.Length > 0;

    /// <summary>The value for the free-text box: empty when not set.</summary>
    public string TextValue
    {
        get => IsSet ? Value : string.Empty;
        set => Value = string.IsNullOrWhiteSpace(value) ? NotSet : value.Trim();
    }

    public IReadOnlyList<EditorConfigExample> Examples
    {
        get
        {
            if (Rule is null || Rule.Examples.Count == 0)
            {
                return [];
            }

            var current = IsSet ? Value : Rule.Default;
            return [.. Rule.Examples.Select(e => new EditorConfigExample(e.Key == "*" ? "Example" : e.Key, e.Value, e.Key == current))];
        }
    }

    public IReadOnlyList<string> SeverityOptions { get; } = [NotSet, .. EditorConfigValue.Severities];

    internal void Load(string? value, string? severity, string severitySource, string elsewhere)
    {
        _loading = true;
        try
        {
            Elsewhere = elsewhere;
            var v = string.IsNullOrEmpty(value) ? NotSet : value;
            var options = new List<string> { NotSet };
            if (Rule is not null)
            {
                options.AddRange(Rule.Values);
            }
            else if (IsAnalyzer)
            {
                options.AddRange(EditorConfigRules.DiagnosticSeverities);
            }

            if (v != NotSet && !options.Contains(v))
            {
                options.Add(v);
            }

            if (!options.SequenceEqual(Options))
            {
                Options = options;
            }

            Value = v;
            Severity = severity ?? NotSet;
            SeveritySource = severitySource;
        }
        finally
        {
            _loading = false;
        }
    }

    partial void OnValueChanged(string value)
    {
        if (!_loading && value is not null)
        {
            _owner.SetValue(this, value == NotSet ? null : value);
        }
    }

    partial void OnSeverityChanged(string value)
    {
        if (!_loading && value is not null)
        {
            _owner.SetSeverity(this, value == NotSet ? null : value);
        }
    }
}

/// <summary>A naming rule of the section and the symbols and style it points to, edited as one.</summary>
public sealed partial class EditorConfigNamingViewModel : ObservableObject
{
    private readonly EditorConfigViewModel _owner;
    private bool _loading;

    public EditorConfigNamingViewModel(EditorConfigViewModel owner, string name)
    {
        _owner = owner;
        Name = name;
    }

    public string Name { get; }

    public IReadOnlyList<string> Capitalizations { get; } = EditorConfigNaming.Capitalizations;

    public IReadOnlyList<string> Severities { get; } = ["suggestion", "warning", "error", "silent", "none"];

    [ObservableProperty]
    private string _symbols = string.Empty;

    [ObservableProperty]
    private string _style = string.Empty;

    [ObservableProperty]
    private string _severity = "suggestion";

    [ObservableProperty]
    private string _kinds = string.Empty;

    [ObservableProperty]
    private string _accessibilities = string.Empty;

    [ObservableProperty]
    private string _modifiers = string.Empty;

    [ObservableProperty]
    private string? _capitalization;

    [ObservableProperty]
    private string _prefix = string.Empty;

    [ObservableProperty]
    private string _suffix = string.Empty;

    [ObservableProperty]
    private string _wordSeparator = string.Empty;

    /// <summary>A made-up name that follows the style: _bookCount, IBookStore, LoadAsync.</summary>
    public string Sample
    {
        get
        {
            var words = new[] { "book", "count" };
            var body = Capitalization switch
            {
                "camel_case" => "book" + WordSeparator + "Count",
                "first_word_upper" => "Book" + WordSeparator + "count",
                "all_upper" => "BOOK" + WordSeparator + "COUNT",
                "all_lower" => "book" + WordSeparator + "count",
                _ => string.Join(WordSeparator, words.Select(w => char.ToUpperInvariant(w[0]) + w[1..])),
            };
            return Prefix + body + Suffix;
        }
    }

    internal void Load(EditorConfigDocument doc, int section)
    {
        _loading = true;
        try
        {
            string Get(string key) => doc.Get(section, key) ?? string.Empty;
            Symbols = Get($"dotnet_naming_rule.{Name}.symbols");
            Style = Get($"dotnet_naming_rule.{Name}.style");
            Severity = EditorConfigValue.Split(Get($"dotnet_naming_rule.{Name}.severity")).Value is { Length: > 0 } s ? s : "suggestion";
            Kinds = Get($"dotnet_naming_symbols.{Symbols}.applicable_kinds");
            Accessibilities = Get($"dotnet_naming_symbols.{Symbols}.applicable_accessibilities");
            Modifiers = Get($"dotnet_naming_symbols.{Symbols}.required_modifiers");
            Capitalization = Get($"dotnet_naming_style.{Style}.capitalization") is { Length: > 0 } c ? c : null;
            Prefix = Get($"dotnet_naming_style.{Style}.required_prefix");
            Suffix = Get($"dotnet_naming_style.{Style}.required_suffix");
            WordSeparator = Get($"dotnet_naming_style.{Style}.word_separator");
            OnPropertyChanged(nameof(Sample));
        }
        finally
        {
            _loading = false;
        }
    }

    private void Write(string key, string? value)
    {
        if (!_loading)
        {
            _owner.SetKey(key, value);
            OnPropertyChanged(nameof(Sample));
        }
    }

    partial void OnSeverityChanged(string value) => Write($"dotnet_naming_rule.{Name}.severity", value);

    partial void OnKindsChanged(string value) => Write($"dotnet_naming_symbols.{Symbols}.applicable_kinds", value);

    /// <summary>Empty means any: Visual Studio asks for the key, so it is written as *.</summary>
    partial void OnAccessibilitiesChanged(string value) =>
        Write($"dotnet_naming_symbols.{Symbols}.applicable_accessibilities", string.IsNullOrWhiteSpace(value) ? "*" : value);

    partial void OnModifiersChanged(string value) => Write($"dotnet_naming_symbols.{Symbols}.required_modifiers", value);

    partial void OnCapitalizationChanged(string? value) => Write($"dotnet_naming_style.{Style}.capitalization", value);

    partial void OnPrefixChanged(string value) => Write($"dotnet_naming_style.{Style}.required_prefix", value);

    partial void OnSuffixChanged(string value) => Write($"dotnet_naming_style.{Style}.required_suffix", value);

    partial void OnWordSeparatorChanged(string value) => Write($"dotnet_naming_style.{Style}.word_separator", value);
}

/// <summary>
/// Creates and edits the .editorconfig of the workspace and its repositories: every-editor settings, .NET and C#
/// formatting, code style, naming rules and analyzer severities, with the accepted values in lists, what each one does
/// and a piece of code for each value. The file is kept line by line (comments, unknown keys, order and line endings)
/// and is only written on Save.
/// </summary>
public sealed partial class EditorConfigViewModel(IToolHost host, IDotnetCli dotnet) : WorkspaceToolViewModel(host), IClosingGuard
{
    private static readonly string[] RuleParts = ["symbols", "style", "severity"];

    private static readonly string[] SectionSuggestionsList = ["*", "*.cs", "*.{cs,vb}", "*.{csproj,props,targets}", "*.{json,yml,yaml}", "*.{xml,config}", "*.md", "*.razor"];

    private EditorConfigDocument _doc = EditorConfigDocument.Parse(string.Empty);
    private string _saved = string.Empty;

    /// <summary>The file as it was when it was opened, before what is changed here, saved or not.</summary>
    [ObservableProperty]
    private string _openedText = string.Empty;
    private bool _applying;
    private bool _switching;
    private readonly Dictionary<string, EditorConfigRowViewModel> _rowCache = new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<EditorConfigFolderViewModel> Folders { get; } = [];

    public ObservableCollection<EditorConfigSectionOption> Sections { get; } = [];

    public ObservableCollection<EditorConfigRowViewModel> Rows { get; } = [];

    public ObservableCollection<EditorConfigNamingViewModel> NamingRules { get; } = [];

    public IReadOnlyList<EditorConfigNaming.Preset> NamingPresets { get; } = EditorConfigNaming.Presets;

    public IReadOnlyList<string> SectionSuggestions { get; } = SectionSuggestionsList;

    public IReadOnlyList<EditorConfigCategoryOption> Categories { get; } =
    [
        new("Profiles", null, IsProfiles: true),
        .. Enum.GetValues<EditorConfigCategory>().Where(c => c is not (EditorConfigCategory.Analyzers or EditorConfigCategory.AnalyzerOptions))
            .Select(c => new EditorConfigCategoryOption(EditorConfigRules.CategoryTitle(c), c)),
        new("Naming", null, IsNaming: true),
        new(EditorConfigRules.CategoryTitle(EditorConfigCategory.Analyzers), EditorConfigCategory.Analyzers),
        new(EditorConfigRules.CategoryTitle(EditorConfigCategory.AnalyzerOptions), EditorConfigCategory.AnalyzerOptions),
        new("Set in this section", null, IsSet: true),
    ];

    public ObservableCollection<EditorConfigProfileViewModel> Profiles { get; } =
        [.. EditorConfigProfiles.All.Select(p => new EditorConfigProfileViewModel(p.Id, p.Title, p.Description, p.Text))];

    public string BuildNote { get; } = EditorConfigProfiles.BuildNote;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasProfile))]
    private EditorConfigProfileViewModel? _selectedProfile;

    /// <summary>How a profile goes into a file with text: 0 add what it lacks, 1 the profile's values win, 2 switch to the profile.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(KeepMine), nameof(UseProfileValues), nameof(SwitchToProfile), nameof(ApplyNote))]
    private int _profileMode;

    public string ApplyNote => (SwitchToProfile
        ? "Keys the profile doesn't have go, with their comments; the rest of the file stays in its order."
        : "Comments, other keys and their order stay.") + " Apply only changes the editor: Reload drops it, Save writes it.";

    public bool KeepMine
    {
        get => ProfileMode == 0;
        set
        {
            if (value)
            {
                ProfileMode = 0;
            }
        }
    }

    /// <summary>Keys the file already has take the profile's value.</summary>
    public bool UseProfileValues
    {
        get => ProfileMode == 1;
        set
        {
            if (value)
            {
                ProfileMode = 1;
            }
        }
    }

    /// <summary>The file becomes the profile: what it doesn't have goes (Strict to Modern, Hardened to the basics).</summary>
    public bool SwitchToProfile
    {
        get => ProfileMode == 2;
        set
        {
            if (value)
            {
                ProfileMode = 2;
            }
        }
    }

    /// <summary>When switching: keys none of the profiles write (the file's own) stay.</summary>
    [ObservableProperty]
    private bool _keepOwnKeys = true;

    /// <summary>The file's score on each scale, next to the picked profile's.</summary>
    public ObservableCollection<EditorConfigScoreRowViewModel> Scores { get; } = [];

    [ObservableProperty]
    private string _scoreSummary = string.Empty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasChanges))]
    private IReadOnlyList<EditorConfigChange> _profileChanges = [];

    [ObservableProperty]
    private string _profileSummary = string.Empty;

    public bool HasProfile => SelectedProfile is not null;

    public bool HasChanges => ProfileChanges.Any(c => c.Kind != EditorConfigChangeKind.Kept);

    public string SeverityHelp { get; } = EditorConfigRules.SeverityHelp;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection))]
    private EditorConfigFolderViewModel? _selected;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private string _text = string.Empty;

    [ObservableProperty]
    private bool _isDirty;

    [ObservableProperty]
    private bool _showText;

    [ObservableProperty]
    private bool _isRoot;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSection), nameof(SectionHint), nameof(HasSectionHint))]
    private EditorConfigSectionOption? _selectedSection;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsNaming), nameof(IsAnalyzers), nameof(IsRuleList), nameof(IsProfiles))]
    private EditorConfigCategoryOption? _selectedCategory;

    [ObservableProperty]
    private string _search = string.Empty;

    public const string AllGroups = "All groups";

    /// <summary>The groups the analyzer list can be narrowed to.</summary>
    public IReadOnlyList<string> AnalyzerGroups { get; } = [AllGroups, .. EditorConfigRules.AnalyzerGroups];

    [ObservableProperty]
    private string _selectedGroup = AllGroups;

    /// <summary>Only the keys this section sets.</summary>
    [ObservableProperty]
    private bool _onlySet;

    /// <summary>"42 of 670 rules".</summary>
    [ObservableProperty]
    private string _rowCountText = string.Empty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasRow), nameof(SectionHint), nameof(HasSectionHint))]
    private EditorConfigRowViewModel? _selectedRow;

    [ObservableProperty]
    private string _newSection = "*.cs";

    [ObservableProperty]
    private string _newDiagnosticId = string.Empty;

    /// <summary>Null until checked; then whether <c>dotnet new editorconfig</c> can run here.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanUseTemplate))]
    private bool? _hasDotnetSdk;

    public bool HasSelection => Selected is not null;

    public bool HasFolders => Folders.Count > 0;

    public bool IsEmpty => Text.Trim().Length == 0;

    public bool CanUseTemplate => HasDotnetSdk == true;

    public bool HasSection => SelectedSection is not null;

    public bool HasRow => SelectedRow is not null;

    public bool IsNaming => SelectedCategory?.IsNaming == true;

    public bool IsProfiles => SelectedCategory?.IsProfiles == true;

    public bool IsAnalyzers => SelectedCategory?.Category == EditorConfigCategory.Analyzers;

    public bool IsRuleList => !IsNaming && !IsProfiles;

    public bool HasNamingRules => NamingRules.Count > 0;

    /// <summary>The other sections that have naming rules, when this one has none.</summary>
    [ObservableProperty]
    private string _namingElsewhere = string.Empty;

    /// <summary>A warning when the section can't apply what is shown: the top of the file, or C# keys in a section for other files.</summary>
    public string? SectionHint =>
        SelectedSection?.Section switch
        {
            null => null,
            { IsPreamble: true } => "The top of the file only takes root = true: pick or add a section such as [*] or [*.cs] to set rules.",
            { CoversCSharp: false } s when SelectedRow?.Rule is { } r && (r.CSharpOnly || r.Category != EditorConfigCategory.General) =>
                $"[{s.Glob}] doesn't match C# files, so the compilers don't read this key here: use a [*.cs] section.",
            _ => null,
        };

    public bool HasSectionHint => SectionHint is not null;

    // ---------------------------------------------------------------- folders

    protected override async Task ScanCoreAsync(string folder, CancellationToken cancellationToken)
    {
        Summary = $"Looking for .editorconfig files under {folder}...";
        HasDotnetSdk ??= await DotnetGitIgnoreTemplate.IsAvailableAsync(dotnet, cancellationToken).ConfigureAwait(true);
        var found = await Task.Run(() =>
        {
            var folders = new List<string> { folder };
            folders.AddRange(FolderWalker.Repositories(folder, cancellationToken: cancellationToken));
            folders.AddRange(FolderWalker.Files(folder, p => System.IO.Path.GetFileName(p) == EditorConfigDocument.FileName, maxDepth: 6, cancellationToken)
                .Select(p => System.IO.Path.GetDirectoryName(p)!));
            return folders.Distinct(StringComparer.Ordinal)
                .Select(f => (Path: f, Count: KeyCount(f)))
                .OrderBy(f => f.Path == folder ? 0 : 1).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }).ConfigureAwait(true);

        var previous = Selected?.Path;
        Folders.Clear();
        foreach (var (path, count) in found)
        {
            var name = Workspace.SamePath(path, folder) ? System.IO.Path.GetFileName(path) + " (workspace)" : FolderWalker.Relative(folder, path);
            Folders.Add(new EditorConfigFolderViewModel(path, name) { KeyCount = count });
        }

        OnPropertyChanged(nameof(HasFolders));
        Summarise();
        if (!IsDirty)
        {
            Selected = Folders.FirstOrDefault(f => f.Path == previous) ?? Folders.FirstOrDefault(f => f.KeyCount >= 0) ?? Folders.FirstOrDefault();
        }
    }

    private void Summarise()
    {
        var files = Folders.Count(f => f.KeyCount >= 0);
        Summary = files switch
        {
            0 => "No .editorconfig yet: pick a folder and start one.",
            1 => "1 .editorconfig.",
            _ => $"{files} .editorconfig files.",
        } + " Editors use the nearest one and the ones above it, up to one with root = true.";
    }

    private static int KeyCount(string folder)
    {
        var path = EditorConfigDocument.PathIn(folder);
        if (!File.Exists(path))
        {
            return -1;
        }

        try
        {
            var doc = EditorConfigDocument.Parse(File.ReadAllText(path));
            return doc.Sections.Sum(s => doc.Properties(s.Index).Count);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    partial void OnSelectedChanged(EditorConfigFolderViewModel? oldValue, EditorConfigFolderViewModel? newValue) => _ = SwitchAsync(oldValue, newValue);

    private async Task SwitchAsync(EditorConfigFolderViewModel? oldValue, EditorConfigFolderViewModel? newValue)
    {
        if (_switching)
        {
            return;
        }

        if (IsDirty && oldValue is not null && newValue != oldValue)
        {
            var choice = await Host.Dialogs.ChooseAsync("Unsaved .editorconfig",
                $"The .editorconfig of {oldValue.Name} has changes that aren't saved.", ["Save", "Discard", "Cancel"], defaultIndex: 2).ConfigureAwait(true);
            if (choice == 0)
            {
                Save(oldValue);
            }
            else if (choice != 1)
            {
                _switching = true;
                Selected = oldValue;
                _switching = false;
                return;
            }
        }

        Load(newValue);
    }

    private void Load(EditorConfigFolderViewModel? folder)
    {
        try
        {
            _saved = folder is null ? string.Empty : EditorConfigDocument.Read(folder.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't read the .editorconfig: " + ex.Message);
            _saved = string.Empty;
        }

        _rowCache.Clear();
        SelectedSection = null;
        OpenedText = _saved;
        Text = _saved;
        IsDirty = false;
        PickSection();
        SelectedCategory ??= Categories[0];
    }

    /// <summary>The section to start on: the C# one with the most keys (naming rules aside) when there is one, else the first.</summary>
    private void PickSection()
    {
        var sections = Sections.Select(s => s.Section).ToList();
        var pick = sections.Where(s => s.CoversCSharp && s.Glob != "*").OrderByDescending(s => _doc.Properties(s.Index).Count(p => !p.Key.StartsWith("dotnet_naming_", StringComparison.Ordinal))).FirstOrDefault()
            ?? sections.FirstOrDefault(s => !s.IsPreamble) ?? sections.FirstOrDefault();
        SelectedSection = Sections.FirstOrDefault(s => s.Section == pick);
    }

    // ---------------------------------------------------------------- the document

    partial void OnTextChanged(string value)
    {
        IsDirty = value != _saved;
        if (_applying)
        {
            return;
        }

        // Typed in the text box, or loaded: read it again.
        _doc = EditorConfigDocument.Parse(value);
        RefreshSections();
        RefreshValues();
        if (IsProfiles)
        {
            _ = PreviewProfileAsync();
        }
    }

    private void Apply(Action<EditorConfigDocument> change)
    {
        change(_doc);
        _applying = true;
        try
        {
            Text = _doc.ToString();
        }
        finally
        {
            _applying = false;
        }

        RefreshSections();
        RefreshValues();
    }

    private void RefreshSections()
    {
        var sections = _doc.Sections;
        var wanted = sections.Select(s => s.IsPreamble
            ? new EditorConfigSectionOption(s, "Top of the file")
            : new EditorConfigSectionOption(s, sections.Count(x => x.Glob == s.Glob) > 1 ? $"[{s.Glob}]   line {s.LineNumber}" : $"[{s.Glob}]")).ToList();
        var selectedIndex = SelectedSection?.Section.Index;
        if (!wanted.Select(s => (s.Section.Index, s.Section.Glob, s.Display)).SequenceEqual(Sections.Select(s => (s.Section.Index, s.Section.Glob, s.Display))))
        {
            Sections.Clear();
            foreach (var s in wanted)
            {
                Sections.Add(s);
            }
        }

        // Stay on the same section; pick another when it is gone (or when there was none).
        if (Sections.FirstOrDefault(s => s.Section.Index == selectedIndex) is { } same)
        {
            SelectedSection = same;
        }
        else
        {
            PickSection();
        }

        IsRootSilently(_doc.IsRoot);
    }

    private bool _settingRoot;

    private void IsRootSilently(bool value)
    {
        _settingRoot = true;
        IsRoot = value;
        _settingRoot = false;
    }

    partial void OnIsRootChanged(bool value)
    {
        if (!_settingRoot && Selected is not null)
        {
            Apply(d => d.SetRoot(value));
        }
    }

    partial void OnSelectedSectionChanged(EditorConfigSectionOption? value) => RebuildRows();

    partial void OnSelectedCategoryChanged(EditorConfigCategoryOption? value)
    {
        RebuildRows();
        if (value?.IsProfiles == true)
        {
            SelectedProfile ??= Profiles.FirstOrDefault(p => p.Id == "modern");
            _ = PreviewProfileAsync();
        }
    }

    partial void OnSearchChanged(string value) => RebuildRows();

    partial void OnSelectedGroupChanged(string value) => RebuildRows();

    partial void OnOnlySetChanged(bool value) => RebuildRows();

    /// <summary>Opens a key in its category (an option of a rule, the rule of an option).</summary>
    [RelayCommand]
    private void GoToKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key) || EditorConfigRules.Find(key) is not { } rule)
        {
            return;
        }

        Search = string.Empty;
        OnlySet = false;
        SelectedGroup = AllGroups;
        SelectedCategory = Categories.First(c => c.Category == rule.Category);
        SelectedRow = Rows.FirstOrDefault(r => string.Equals(r.Key, rule.Key, StringComparison.OrdinalIgnoreCase));
    }

    private int SectionIndex => SelectedSection?.Section.Index ?? 0;

    private EditorConfigRowViewModel RowFor(string key, EditorConfigRule? rule)
    {
        if (!_rowCache.TryGetValue(key, out var row))
        {
            row = new EditorConfigRowViewModel(this, rule?.Key ?? key, rule);
            _rowCache[key] = row;
        }

        return row;
    }

    /// <summary>Fills the middle list for the section, category and search.</summary>
    private void RebuildRows()
    {
        var category = SelectedCategory;
        var previous = SelectedRow;
        Rows.Clear();
        NamingRules.Clear();
        if (category is null || SelectedSection is null)
        {
            SelectedRow = null;
            OnPropertyChanged(nameof(HasNamingRules));
            return;
        }

        if (category.IsNaming)
        {
            LoadNaming();
            SelectedRow = null;
            return;
        }

        IEnumerable<EditorConfigRowViewModel> rows;
        if (category.IsSet)
        {
            rows = _doc.Properties(SectionIndex).Select(p => p.Key).Distinct(StringComparer.Ordinal)
                .Where(k => k != "root")
                .Select(k => RowFor(k, EditorConfigRules.Find(k)));
        }
        else
        {
            var known = EditorConfigRules.All.Where(r => r.Category == category.Category).Select(r => RowFor(r.Key, r)).ToList();
            if (category.Category == EditorConfigCategory.AnalyzerOptions)
            {
                // The options of one rule (dotnet_code_quality.CA1062.api_surface) already in the section come first.
                var extra = _doc.Properties(SectionIndex).Select(p => p.Key).Distinct(StringComparer.Ordinal)
                    .Where(k => k.StartsWith("dotnet_code_quality.", StringComparison.Ordinal) && k.Count(c => c == '.') == 2)
                    .Select(k => RowFor(k, EditorConfigRules.Find(k)));
                known = [.. extra, .. known];
            }

            if (category.Category == EditorConfigCategory.Analyzers)
            {
                // Rules this app has no line for, already in the section, come first.
                var extra = _doc.Properties(SectionIndex).Select(p => p.Key).Distinct(StringComparer.Ordinal)
                    .Where(k => (EditorConfigRules.DiagnosticIdOf(k) is not null || k.StartsWith("dotnet_analyzer_diagnostic.", StringComparison.Ordinal)) && EditorConfigRules.Find(k) is null)
                    .Select(k => RowFor(k, null));
                known = [.. extra, .. known];
            }

            rows = known;
        }

        var search = Search.Trim();
        var group = category.Category == EditorConfigCategory.Analyzers && SelectedGroup != AllGroups ? SelectedGroup : null;
        var total = 0;
        foreach (var row in rows)
        {
            total++;
            if (group is not null && row.Rule?.Group != group)
            {
                continue;
            }

            if (search.Length == 0 || row.Key.Contains(search, StringComparison.OrdinalIgnoreCase) || row.Title.Contains(search, StringComparison.OrdinalIgnoreCase)
                || row.Description.Contains(search, StringComparison.OrdinalIgnoreCase))
            {
                LoadRow(row);
                if (!OnlySet || row.IsSet || category.IsSet)
                {
                    Rows.Add(row);
                }
            }
        }

        RowCountText = Rows.Count == total ? $"{total} keys" : $"{Rows.Count} of {total} keys";

        SelectedRow = previous is not null && Rows.Contains(previous) ? previous : Rows.FirstOrDefault();
    }

    /// <summary>After a change: new values in the rows that are shown, without rebuilding the list.</summary>
    private void RefreshValues()
    {
        if (SelectedCategory is { IsSet: true } && Rows.Select(r => r.Key).Except(_doc.Properties(SectionIndex).Select(p => p.Key)).Any())
        {
            RebuildRows();
            return;
        }

        if (SelectedCategory is { IsNaming: true })
        {
            // Reload the rules in place (a rebuild would take the focus away from the box being typed in).
            if (NamingNames().SequenceEqual(NamingRules.Select(r => r.Name)))
            {
                foreach (var rule in NamingRules)
                {
                    rule.Load(_doc, SectionIndex);
                }
            }
            else
            {
                RebuildRows();
            }

            return;
        }

        foreach (var row in Rows)
        {
            LoadRow(row);
        }

        OnPropertyChanged(nameof(SectionHint));
        OnPropertyChanged(nameof(HasSectionHint));
    }

    private void LoadRow(EditorConfigRowViewModel row)
    {
        var section = SectionIndex;
        var raw = _doc.Get(section, row.Key);
        var elsewhere = string.Join(Environment.NewLine, _doc.Sections.Where(s => s.Index != section && !s.IsPreamble)
            .Select(s => (Section: s, Value: _doc.Get(s.Index, row.Key)))
            .Where(x => x.Value is not null)
            .Select(x => $"[{x.Section.Glob}] line {x.Section.LineNumber}: {x.Value}"));
        if (row.IsAnalyzer || row.Rule is null)
        {
            row.Load(raw, null, string.Empty, elsewhere);
            return;
        }

        var (value, suffix) = EditorConfigValue.Split(raw);
        string? severity = null;
        var source = string.Empty;
        if (row.DiagnosticId is { } id)
        {
            var diagnosticKey = EditorConfigRules.DiagnosticKey(id);
            if (_doc.Get(section, diagnosticKey) is { } diag)
            {
                severity = diag;
                source = diagnosticKey;
            }
            else if (suffix is not null)
            {
                severity = suffix;
                source = $"the :{suffix} after the value (Visual Studio only; dotnet_diagnostic.{id}.severity also works in the build)";
            }
            else
            {
                source = $"dotnet_diagnostic.{id}.severity";
            }
        }

        row.Load(value, severity, source, elsewhere);
    }

    internal void SetValue(EditorConfigRowViewModel row, string? value)
    {
        if (Selected is null || SelectedSection is null)
        {
            return;
        }

        var section = SectionIndex;
        if (value is null || row.IsAnalyzer || row.Rule is null)
        {
            Apply(d => d.Set(section, row.Key, value));
            return;
        }

        // Keep a :severity suffix the line already had.
        var (_, suffix) = EditorConfigValue.Split(_doc.Get(section, row.Key));
        Apply(d => d.Set(section, row.Key, EditorConfigValue.Join(value, suffix)));
    }

    internal void SetSeverity(EditorConfigRowViewModel row, string? severity)
    {
        if (Selected is null || SelectedSection is null || row.DiagnosticId is not { } id)
        {
            return;
        }

        var section = SectionIndex;
        var diagnosticKey = EditorConfigRules.DiagnosticKey(id);
        var raw = _doc.Get(section, row.Key);
        var (value, suffix) = EditorConfigValue.Split(raw);
        if (suffix is not null && _doc.Get(section, diagnosticKey) is null)
        {
            // The file writes severities as value:severity: keep doing so for this key.
            Apply(d => d.Set(section, row.Key, EditorConfigValue.Join(value, severity)));
            return;
        }

        Apply(d => d.Set(section, diagnosticKey, severity));
    }

    internal void SetKey(string key, string? value)
    {
        if (Selected is not null && SelectedSection is not null)
        {
            var section = SectionIndex;
            Apply(d => d.Set(section, key, value));
        }
    }

    // ---------------------------------------------------------------- naming

    private List<string> NamingNames()
    {
        const string prefix = "dotnet_naming_rule.";
        return [.. _doc.Properties(SectionIndex).Select(p => p.Key)
            .Where(k => k.StartsWith(prefix, StringComparison.Ordinal) && k.LastIndexOf('.') > prefix.Length)
            .Select(k => k[prefix.Length..k.LastIndexOf('.')])
            .Distinct(StringComparer.Ordinal)];
    }

    private void LoadNaming()
    {
        var section = SectionIndex;
        foreach (var name in NamingNames())
        {
            var rule = new EditorConfigNamingViewModel(this, name);
            rule.Load(_doc, section);
            NamingRules.Add(rule);
        }

        NamingElsewhere = NamingRules.Count > 0 ? string.Empty : string.Join(", ", _doc.Sections
            .Where(s => s.Index != section && _doc.Properties(s.Index).Any(p => p.Key.StartsWith("dotnet_naming_rule.", StringComparison.Ordinal)))
            .Select(s => $"[{s.Glob}] line {s.LineNumber}"));
        if (NamingElsewhere.Length > 0)
        {
            NamingElsewhere = "Naming rules are in " + NamingElsewhere + ": pick that section to edit them.";
        }

        OnPropertyChanged(nameof(HasNamingRules));
    }

    [RelayCommand]
    private void AddNamingPreset(EditorConfigNaming.Preset? preset)
    {
        if (preset is null || Selected is null || SelectedSection is null || SelectedSection.Section.IsPreamble)
        {
            Host.Notifier.ShowError("Pick a section such as [*.cs] first.");
            return;
        }

        var section = SectionIndex;
        var name = preset.Name;
        for (var n = 2; _doc.Get(section, $"dotnet_naming_rule.{name}.symbols") is not null; n++)
        {
            name = $"{preset.Name}_{n}";
        }

        Apply(d =>
        {
            d.Set(section, $"dotnet_naming_rule.{name}.symbols", name);
            d.Set(section, $"dotnet_naming_rule.{name}.style", name);
            d.Set(section, $"dotnet_naming_rule.{name}.severity", "suggestion");
            d.Set(section, $"dotnet_naming_symbols.{name}.applicable_kinds", preset.Kinds);
            d.Set(section, $"dotnet_naming_symbols.{name}.applicable_accessibilities", preset.Accessibilities);
            d.Set(section, $"dotnet_naming_symbols.{name}.required_modifiers", preset.Modifiers);
            d.Set(section, $"dotnet_naming_style.{name}.capitalization", preset.Capitalization);
            d.Set(section, $"dotnet_naming_style.{name}.required_prefix", preset.Prefix);
            d.Set(section, $"dotnet_naming_style.{name}.required_suffix", preset.Suffix);
        });
        Host.Notifier.ShowInfo($"Added the naming rule {name}.");
    }

    [RelayCommand]
    private void RemoveNamingRule(EditorConfigNamingViewModel? rule)
    {
        if (rule is null || SelectedSection is null)
        {
            return;
        }

        var section = SectionIndex;
        Apply(d =>
        {
            foreach (var part in RuleParts)
            {
                d.Set(section, $"dotnet_naming_rule.{rule.Name}.{part}", null);
            }

            // The symbols and style go too when no other rule of the section uses them.
            var used = d.Properties(section).Where(p => p.Key.StartsWith("dotnet_naming_rule.", StringComparison.Ordinal)).Select(p => p.Value).ToHashSet(StringComparer.Ordinal);
            foreach (var (group, name) in new[] { ("dotnet_naming_symbols", rule.Symbols), ("dotnet_naming_style", rule.Style) })
            {
                if (name.Length > 0 && !used.Contains(name))
                {
                    foreach (var key in d.Properties(section).Select(p => p.Key).Where(k => k.StartsWith($"{group}.{name}.", StringComparison.Ordinal)).ToList())
                    {
                        d.Set(section, key, null);
                    }
                }
            }
        });
    }

    // ---------------------------------------------------------------- sections, analyzers, templates

    [RelayCommand]
    private void AddSection()
    {
        if (Selected is null || string.IsNullOrWhiteSpace(NewSection))
        {
            return;
        }

        var glob = NewSection.Trim().Trim('[', ']');
        var index = -1;
        Apply(d => index = d.AddSection(glob));
        SelectedSection = Sections.FirstOrDefault(s => s.Section.Index == index);
    }

    [RelayCommand]
    private void AddDiagnostic()
    {
        var id = NewDiagnosticId.Trim().ToUpperInvariant();
        if (id.Length == 0 || Selected is null || SelectedSection is null || SelectedSection.Section.IsPreamble)
        {
            return;
        }

        if (!id.All(char.IsLetterOrDigit))
        {
            Host.Notifier.ShowError("A rule ID has only letters and digits: CA1822, IDE0005, CS8618.");
            return;
        }

        var key = EditorConfigRules.DiagnosticKey(id);
        var section = SectionIndex;
        if (_doc.Get(section, key) is null)
        {
            Apply(d => d.Set(section, key, "warning"));
        }

        NewDiagnosticId = string.Empty;
        Search = string.Empty;
        RebuildRows();
        SelectedRow = Rows.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase));
    }

    // ---------------------------------------------------------------- profiles

    partial void OnSelectedProfileChanged(EditorConfigProfileViewModel? value) => _ = PreviewProfileAsync();

    partial void OnProfileModeChanged(int value) => _ = PreviewProfileAsync();

    partial void OnKeepOwnKeysChanged(bool value) => _ = PreviewProfileAsync();

    /// <summary>Scores the file in the editor and the picked profile, scale by scale, with what would raise each one.</summary>
    private void RefreshScores()
    {
        var mine = EditorConfigScoring.Score(_doc);
        var profile = SelectedProfile is { Text: not null } picked ? picked.Scores : null;
        var others = Profiles.Where(p => p.Text is not null).ToList();
        Scores.Clear();
        for (var i = 0; i < mine.Count; i++)
        {
            var scale = mine[i];
            var better = others.FirstOrDefault(p => p.Scores[i].Percent >= scale.Percent + 10);
            var hint = better is null ? null : $"{better.Title} takes it to {better.Scores[i].Grade} {better.Scores[i].Percent}.";
            Scores.Add(new EditorConfigScoreRowViewModel(scale, profile?[i], hint));
        }

        var overall = EditorConfigScoring.Overall(mine);
        ScoreSummary = $"This file: {EditorConfigScore.GradeOf(overall)} ({overall} of 100)"
                       + (profile is null ? "." : $" · {SelectedProfile!.Title}: {EditorConfigScore.GradeOf(EditorConfigScoring.Overall(profile))} ({EditorConfigScoring.Overall(profile)}).");
    }

    /// <summary>What the picked profile would add, change and take out in the editor's text.</summary>
    private async Task PreviewProfileAsync()
    {
        if (SelectedProfile is not { } profile)
        {
            ProfileChanges = [];
            ProfileSummary = string.Empty;
            RefreshScores();
            return;
        }

        if (profile.Text is null && !await LoadSdkTemplateAsync(profile).ConfigureAwait(true))
        {
            ProfileChanges = [];
            ProfileSummary = "dotnet new editorconfig didn't work here.";
            RefreshScores();
            return;
        }

        RefreshScores();
        if (IsEmpty)
        {
            ProfileChanges = EditorConfigProfiles.Preview(EditorConfigDocument.Parse(string.Empty), profile.Text!, overwrite: true);
            ProfileSummary = $"The file is empty: the profile is written whole, with its comments ({ProfileChanges.Count} settings).";
            return;
        }

        ProfileChanges = SwitchToProfile
            ? EditorConfigProfiles.PreviewSwitch(_doc, profile.Text!, KeepOwnKeys)
            : EditorConfigProfiles.Preview(_doc, profile.Text!, UseProfileValues);
        var added = ProfileChanges.Count(c => c.Kind == EditorConfigChangeKind.Added);
        var changed = ProfileChanges.Count(c => c.Kind == EditorConfigChangeKind.Changed);
        var kept = ProfileChanges.Count(c => c.Kind == EditorConfigChangeKind.Kept);
        var removed = ProfileChanges.Count(c => c.Kind == EditorConfigChangeKind.Removed);
        ProfileSummary = added + changed + removed == 0 && kept == 0
            ? (SwitchToProfile ? "The file already is this profile." : "The file already has everything this profile sets.")
            : $"{added} to add, {changed} to change" + (removed > 0 ? $", {removed} to take out" : string.Empty)
              + (kept > 0 ? $", {kept} of your values kept" : string.Empty) + ".";
        if (!SwitchToProfile && added + changed == 0 && profile.Scores.Count > 0
            && EditorConfigScoring.Overall(profile.Scores) < EditorConfigScoring.Overall(EditorConfigScoring.Score(_doc)))
        {
            ProfileSummary += " This profile is lighter than the file: pick \"Switch to this profile\" to take out what it doesn't have.";
        }
    }

    private async Task<bool> LoadSdkTemplateAsync(EditorConfigProfileViewModel profile)
    {
        IsBusy = true;
        try
        {
            var (template, error) = await DotnetNewTemplate.CreateAsync(dotnet, "editorconfig", EditorConfigDocument.FileName).ConfigureAwait(true);
            if (template is null)
            {
                Host.Notifier.ShowError(error ?? "dotnet new editorconfig failed.");
                return false;
            }

            profile.Text = template;
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Puts the profile in the editor: whole into an empty file, merged into one with text. Save writes it.</summary>
    [RelayCommand]
    private async Task ApplyProfileAsync()
    {
        if (Selected is null || SelectedProfile is not { } profile)
        {
            return;
        }

        if (profile.Text is null && !await LoadSdkTemplateAsync(profile).ConfigureAwait(true))
        {
            return;
        }

        if (IsEmpty)
        {
            _rowCache.Clear();
            Text = profile.Text!.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", Environment.NewLine, StringComparison.Ordinal);
            PickSection();
            Host.Notifier.ShowInfo($"{profile.Title} is in the editor: check it and Save.");
        }
        else
        {
            IReadOnlyList<EditorConfigChange> changes = [];
            Apply(d => changes = SwitchToProfile
                ? EditorConfigProfiles.SwitchTo(d, profile.Text!, KeepOwnKeys)
                : EditorConfigProfiles.Merge(d, profile.Text!, UseProfileValues));
            var done = changes.Count(c => c.Kind != EditorConfigChangeKind.Kept);
            Host.Notifier.ShowInfo(done == 0 ? "Nothing to change." : $"{done} settings from {profile.Title} are in the editor: check them and Save.");
        }

        await PreviewProfileAsync().ConfigureAwait(true);
    }

    /// <summary>Adds the SDK's template to the profiles once the SDK is found.</summary>
    partial void OnHasDotnetSdkChanged(bool? value)
    {
        if (value == true && Profiles.All(p => p.Id != "sdk"))
        {
            Profiles.Insert(2, new EditorConfigProfileViewModel("sdk", "SDK template (dotnet new editorconfig)",
                "The file the .NET SDK writes: the .NET and C# options at their defaults, with Visual Studio's severities after each value, and its naming rules.", null));
        }
    }

    [RelayCommand]
    private void ShowProfiles() => SelectedCategory = Categories.First(c => c.IsProfiles);

    [RelayCommand]
    private async Task OpenDocsAsync(string? url)
    {
        if (!string.IsNullOrEmpty(url) && !await Host.Dialogs.OpenInSystemAsync(url).ConfigureAwait(true))
        {
            Host.Notifier.ShowError($"Couldn't open {url}.");
        }
    }

    // ---------------------------------------------------------------- saving

    [RelayCommand]
    private void Save()
    {
        if (Selected is { } folder)
        {
            Save(folder);
        }
    }

    private bool Save(EditorConfigFolderViewModel folder)
    {
        try
        {
            EditorConfigDocument.Write(folder.Path, Text);
            _saved = EditorConfigDocument.Read(folder.Path);
            if (folder == Selected)
            {
                _applying = true;
                Text = _saved;
                _applying = false;
                _doc = EditorConfigDocument.Parse(_saved);
            }

            IsDirty = false;
            folder.KeyCount = KeyCount(folder.Path);
            Summarise();
            Host.Notifier.ShowInfo($"Saved {System.IO.Path.Combine(folder.Name, EditorConfigDocument.FileName)}.");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't save the .editorconfig: " + ex.Message);
            return false;
        }
    }

    [RelayCommand]
    private void Reload() => Load(Selected);

    public async Task<bool> CanCloseAsync()
    {
        if (!IsDirty || Selected is null)
        {
            return true;
        }

        var choice = await Host.Dialogs.ChooseAsync("Unsaved .editorconfig",
            $"The .editorconfig of {Selected.Name} has changes that aren't saved.", ["Save", "Discard", "Cancel"], defaultIndex: 2).ConfigureAwait(true);
        return choice switch
        {
            0 => Save(Selected),
            1 => true,
            _ => false,
        };
    }
}
