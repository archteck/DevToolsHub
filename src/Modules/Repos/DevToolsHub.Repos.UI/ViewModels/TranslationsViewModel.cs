using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>The files of the same texts, in the list at the side.</summary>
public sealed class TranslationSetViewModel(ResxSet set, IReadOnlyList<TranslationRow> rows, string root)
{
    public ResxSet Set { get; } = set;

    public IReadOnlyList<TranslationRow> Rows { get; } = rows;

    public string Name => Set.Name;

    public string Folder { get; } = root.Length == 0 ? set.Folder : FolderWalker.Relative(root, set.Folder);

    public string LanguagesText { get; } = string.Join(", ", set.Files.Select(f => f.Language).OfType<string>());

    public int Problems { get; } = rows.Count(r => r.HasProblem) + set.Files.Count(f => f.Error is not null);

    public string ProblemsText => $"{Problems} to look at";

    public bool HasProblems => Problems > 0;
}

/// <summary>A column of the table, and what can be picked to copy or paste.</summary>
public sealed record TranslationLanguage(string? Code, string Title, string Tip)
{
    public override string ToString() => TranslationTable.NameOf(Code);
}

public sealed class TranslationCellViewModel(TranslationCell cell, bool isDefault)
{
    public string Text { get; } = cell.State switch
    {
        TranslationState.Missing => "missing",
        TranslationState.Empty => "empty",
        TranslationState.None => "–",
        TranslationState.Unknown => "can't read",
        _ when cell.Value is { Length: 0 } => "empty",
        _ => cell.Value!.ReplaceLineEndings(" "),
    };

    public bool IsProblem { get; } = cell.IsProblem;

    public bool IsQuiet { get; } = cell.State is TranslationState.Same or TranslationState.FromParent or TranslationState.None or TranslationState.Unknown
                                   || (!cell.IsProblem && cell.Value is { Length: 0 });

    public string FullText => cell.IsProblem || cell.Value is null ? Text : cell.Value;

    public string Tip { get; } = cell.State switch
    {
        TranslationState.Missing when isDefault => "Only some languages have it: in all the others the app has no text to show.",
        TranslationState.Missing => "Not in this language: the app shows the default text, or the key when there is no default.",
        TranslationState.Empty => "There, without a text: the app shows nothing, not even the default.",
        TranslationState.Placeholders => $"Against the original, it {cell.Detail}."
            + (cell.Detail!.Contains("has {", StringComparison.Ordinal) ? " A number the code doesn't fill in fails when the text is shown." : " What goes there isn't shown."),
        TranslationState.Same => "The same text as the default: a word both languages share, or one still to translate.",
        TranslationState.FromParent => $"Not in this file: the text comes from {cell.Detail}.",
        TranslationState.None when cell.Detail is not null => $"Not here, nor in {cell.Detail}: once {cell.Detail} has it, this language shows it too.",
        TranslationState.None => "Not here, and there is no default text to translate.",
        TranslationState.Unknown => "The file couldn't be read.",
        _ => "In this file.",
    };
}

/// <param name="hasDefault">The first cell is the one of the default file.</param>
public sealed class TranslationRowViewModel(TranslationRow row, bool hasDefault)
{
    public string Key => row.Key;

    public string Comment => row.Comment ?? string.Empty;

    public bool HasComment => row.Comment is not null;

    public IReadOnlyList<TranslationCellViewModel> Cells { get; } = [.. row.Cells.Select((c, i) => new TranslationCellViewModel(c, hasDefault && i == 0))];

    internal TranslationRow Row => row;
}

/// <summary>The whole text of a key in one language, under the table.</summary>
public sealed class TranslationTextViewModel(ResxFile file, TranslationCell cell, bool canOpen)
{
    public string Language { get; } = TranslationTable.NameOf(file.Language);

    public string Text { get; } = cell.State is TranslationState.Missing or TranslationState.Empty or TranslationState.None or TranslationState.Unknown
        ? new TranslationCellViewModel(cell, file.Language is null).Text : cell.Value ?? string.Empty;

    public string Tip { get; } = cell.State == TranslationState.Translated ? string.Empty : new TranslationCellViewModel(cell, file.Language is null).Tip;

    public bool HasTip => Tip.Length > 0;

    public bool CanOpen { get; } = canOpen && cell.Line > 0;

    internal string? Path => file.Path;

    internal int Line => cell.Line;
}

/// <summary>The .resx files of the workspace, each text next to its translations, with what every language lacks.</summary>
public sealed partial class TranslationsViewModel(IToolHost host, Func<IReadOnlyList<CodeOpener>>? findEditors = null) : FileWritingToolViewModel(host), IHasExample
{
    private readonly Func<IReadOnlyList<CodeOpener>> _findEditors = findEditors ?? CodeOpener.Find;
    private FileChange? _pasted;
    private bool _isExample;

    public ObservableCollection<TranslationSetViewModel> Sets { get; } = [];

    public ObservableCollection<TranslationLanguage> Languages { get; } = [];

    public ObservableCollection<TranslationRowViewModel> Rows { get; } = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasTable))]
    private TranslationSetViewModel? _selected;

    /// <summary>The language to copy and paste for.</summary>
    [ObservableProperty]
    private TranslationLanguage? _language;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelectedRow))]
    private TranslationRowViewModel? _selectedRow;

    [ObservableProperty]
    private IReadOnlyList<TranslationTextViewModel> _selectedTexts = [];

    [ObservableProperty]
    private bool _onlyProblems;

    [ObservableProperty]
    private bool _onlySame;

    [ObservableProperty]
    private string _filterText = string.Empty;

    [ObservableProperty]
    private string _tableSummary = string.Empty;

    /// <summary>What is wrong with the files themselves: one that can't be read, a key that is there twice.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasNotices))]
    private string _notices = string.Empty;

    public bool HasTable => Selected is not null;

    public bool HasSelectedRow => SelectedRow is not null;

    public bool HasNotices => Notices.Length > 0;

    public bool HasExample => true;

    protected override async Task ScanCoreAsync(string folder, CancellationToken cancellationToken)
    {
        Summary = $"Looking for .resx files under {folder}...";
        var (scan, found) = await Task.Run(() =>
        {
            var read = ResxFiles.Scan(folder, cancellationToken);
            return (read, read.Sets.Select(s => new TranslationSetViewModel(s, Translations.Compare(s), folder)).ToList());
        }, cancellationToken).ConfigureAwait(true);
        _isExample = false;
        Show(found);
        var alone = scan.Alone == 0 ? string.Empty : $" {SolutionRowViewModel.Plural(scan.Alone, "file")} in one language only, left out.";
        var behind = found.Count(s => s.HasProblems);
        Summary = found.Count == 0 ? $"No .resx files in more than one language under {folder}.{alone}"
            : $"{SolutionRowViewModel.Plural(found.Count, "text file")} with translations · {(behind == 0 ? "nothing missing" : $"{behind} to look at")}.{alone}";
    }

    private void Show(List<TranslationSetViewModel> sets)
    {
        var (folder, name) = (Selected?.Set.Folder, Selected?.Set.Name);
        Selected = null;
        Sets.Clear();
        foreach (var set in sets)
        {
            Sets.Add(set);
        }

        Selected = Sets.FirstOrDefault(s => s.Set.Folder == folder && s.Name == name) ?? Sets.FirstOrDefault(s => s.HasProblems) ?? Sets.FirstOrDefault();
    }

    partial void OnSelectedChanged(TranslationSetViewModel? value)
    {
        ClosePasting();
        var chosen = Language?.Code;
        var had = Language is not null;
        Languages.Clear();
        if (value is null)
        {
            Notices = string.Empty;
            Filter();
            return;
        }

        foreach (var file in value.Set.Files)
        {
            Languages.Add(new TranslationLanguage(file.Language,
                TranslationTable.NameOf(file.Language) + (file.Language is null && value.Set.DefaultLanguage is { } own ? $" ({own})" : string.Empty),
                file.Path is { } path ? Path.GetFileName(path) + (file.Language is null ? ": what the app shows when a language doesn't have the text" : string.Empty)
                    : $"No {Path.GetFileName(value.Set.PathOf(file.Language))}: other files of the project have this language."));
        }

        Notices = string.Join(Environment.NewLine, value.Set.Files.SelectMany(NoticesOf));
        var worst = Enumerable.Range(0, Languages.Count).Where(i => Languages[i].Code is not null).MaxBy(i => value.Rows.Count(r => r.Cells[i].IsProblem));
        Language = (had ? Languages.FirstOrDefault(l => l.Code == chosen && chosen is not null) : null) ?? Languages[worst];
        Filter();
    }

    private static IEnumerable<string> NoticesOf(ResxFile file)
    {
        var name = Path.GetFileName(file.Path);
        if (file.Error is not null)
        {
            yield return $"Couldn't read {name}: {file.Error}";
        }

        if (file.Repeated.Count > 0)
        {
            yield return $"{name} has {string.Join(", ", file.Repeated.Take(5))}{(file.Repeated.Count > 5 ? $" and {file.Repeated.Count - 5} more" : string.Empty)} more than once: the build keeps the first.";
        }
    }

    partial void OnLanguageChanged(TranslationLanguage? value) => ClosePasting();

    partial void OnOnlyProblemsChanged(bool value) => Filter();

    partial void OnOnlySameChanged(bool value) => Filter();

    partial void OnFilterTextChanged(string value) => Filter();

    partial void OnSelectedRowChanged(TranslationRowViewModel? value) =>
        SelectedTexts = value is null || Selected is not { } set ? []
            : [.. set.Set.Files.Select((f, i) => new TranslationTextViewModel(f, value.Row.Cells[i], !_isExample))];

    private IEnumerable<TranslationRow> Filtered()
    {
        var text = FilterText.Trim();
        return (Selected?.Rows ?? []).Where(r => ((!OnlyProblems && !OnlySame) || (OnlyProblems && r.HasProblem) || (OnlySame && r.HasSame))
            && (text.Length == 0 || r.Key.Contains(text, StringComparison.OrdinalIgnoreCase)
                || r.Cells.Any(c => c.Value?.Contains(text, StringComparison.CurrentCultureIgnoreCase) == true)));
    }

    private void Filter()
    {
        var selected = SelectedRow?.Key;
        Rows.Clear();
        foreach (var row in Filtered())
        {
            Rows.Add(new TranslationRowViewModel(row, Selected?.Set.HasDefault == true));
        }

        SelectedRow = selected is null ? null : Rows.FirstOrDefault(r => r.Key == selected);
        if (Selected is not { } set)
        {
            TableSummary = string.Empty;
            return;
        }

        var missing = Languages.Select((l, i) => (Name: TranslationTable.NameOf(l.Code), Count: set.Rows.Count(r => r.Cells[i].State is TranslationState.Missing or TranslationState.Empty)))
            .Where(l => l.Count > 0).Select(l => $"{l.Name} lacks {l.Count}").ToList();
        var other = set.Rows.Count(r => r.Cells.Any(c => c.State == TranslationState.Placeholders));
        TableSummary = $"{SolutionRowViewModel.Plural(set.Rows.Count, "text")} · {(missing.Count == 0 ? "nothing missing" : string.Join(", ", missing))}"
            + (other > 0 ? $" · {other} with other placeholders" : string.Empty)
            + (Rows.Count < set.Rows.Count ? $" · {Rows.Count} shown" : string.Empty);
    }

    [RelayCommand]
    private Task OpenTextAsync(TranslationTextViewModel? text) =>
        text is not { CanOpen: true, Path: { } path } ? Task.CompletedTask : OpenAtLineAsync(path, text.Line, _findEditors);

    // ---------------------------------------------------------------- copy and paste

    [RelayCommand]
    private async Task CopyTableAsync()
    {
        if (Selected is { } set)
        {
            var rows = Filtered().ToList();
            await Host.Clipboard.SetTextAsync(TranslationTable.Copy(set.Set, rows, CultureInfo.CurrentCulture)).ConfigureAwait(true);
            Host.Notifier.ShowInfo($"Copied {SolutionRowViewModel.Plural(rows.Count, "text")}, to paste in Excel.");
        }
    }

    [RelayCommand]
    private async Task CopyMissingAsync()
    {
        if (Selected is not { } set || Language is not { } language)
        {
            return;
        }

        var (text, count) = TranslationTable.CopyMissing(set.Set, set.Rows, language.Code, CultureInfo.CurrentCulture);
        if (count == 0)
        {
            Host.Notifier.ShowInfo($"Nothing is missing in {language}.");
            return;
        }

        await Host.Clipboard.SetTextAsync(text).ConfigureAwait(true);
        Host.Notifier.ShowInfo($"Copied {SolutionRowViewModel.Plural(count, "text")} to translate. Fill in the last column, copy the cells and paste them back here.");
    }

    /// <summary>The file with the pasted translations shows in place of the table: nothing is written yet.</summary>
    [ObservableProperty]
    private bool _isPasting;

    [ObservableProperty]
    private string _pastedTitle = string.Empty;

    [ObservableProperty]
    private string _pastedNote = string.Empty;

    [ObservableProperty]
    private string _pastedFile = string.Empty;

    [ObservableProperty]
    private string _pastedBefore = string.Empty;

    [ObservableProperty]
    private string _pastedAfter = string.Empty;

    [RelayCommand]
    private async Task PasteAsync()
    {
        var text = await Host.Clipboard.GetTextAsync().ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(text))
        {
            Host.Notifier.ShowError("The clipboard is empty: copy the keys and their translations first.");
            return;
        }

        ShowPasted(text);
    }

    internal void ShowPasted(string text)
    {
        if (Selected is not { } set || Language is not { } language)
        {
            return;
        }

        if (_isExample)
        {
            Host.Notifier.ShowInfo("The example has no files to write to: scan a folder.");
            return;
        }

        var pasted = TranslationTable.Read(set.Set, language.Code, text);
        if (pasted.Error is not null)
        {
            Host.Notifier.ShowError(pasted.Error);
            return;
        }

        try
        {
            var path = set.Set.PathOf(language.Code);
            var before = File.Exists(path) ? File.ReadAllText(path) : null;
            var result = ResxWriter.Write(before, pasted.Texts);
            if (result.Error is not null)
            {
                Host.Notifier.ShowError($"Can't edit {Path.GetFileName(path)}: {result.Error}");
                return;
            }

            if (result.Added + result.Changed == 0)
            {
                Host.Notifier.ShowInfo($"{Path.GetFileName(path)} already has these texts.");
                return;
            }

            _pasted = new FileChange(path, before, result.Text);
            PastedFile = Path.GetFileName(path);
            PastedTitle = $"{PastedFile}: " + string.Join(", ", new[]
            {
                result.Added > 0 ? $"{SolutionRowViewModel.Plural(result.Added, "new text")}" : null,
                result.Changed > 0 ? $"{result.Changed} changed" : null,
            }.OfType<string>());
            PastedNote = string.Join(" ", NotesOf(set.Set, language.Code, pasted, before is null));
            PastedBefore = before ?? string.Empty;
            PastedAfter = result.Text;
            IsPasting = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't read the file: " + ex.Message);
        }
    }

    private static IEnumerable<string> NotesOf(ResxSet set, string? language, PastedTranslations pasted, bool isNew)
    {
        yield return "Check the change before it is written.";
        if (isNew)
        {
            yield return "The file doesn't exist yet: it is created. An old-style .NET Framework project also needs it added to the project.";
        }

        if (language is not null && set.HasDefault)
        {
            var originals = set.Files[0].Texts.ToDictionary(t => t.Key, t => t.Value, StringComparer.Ordinal);
            var other = pasted.Texts.Where(t => originals.TryGetValue(t.Key, out var original) && Translations.DifferentPlaceholders(original, t.Value) is not null).Select(t => t.Key).ToList();
            if (other.Count > 0)
            {
                yield return $"The placeholders aren't the ones of the default in: {Some(other)}.";
            }
        }

        if (pasted.Unknown.Count > 0)
        {
            yield return $"Left out, because no file has the key: {Some(pasted.Unknown)}.";
        }

        static string Some(IReadOnlyList<string> keys) => string.Join(", ", keys.Take(5)) + (keys.Count > 5 ? $" and {keys.Count - 5} more" : string.Empty);
    }

    [RelayCommand]
    private void ClosePasting()
    {
        IsPasting = false;
        _pasted = null;
    }

    [RelayCommand]
    private async Task WritePastedAsync()
    {
        if (!IsBusy && _pasted is { } change && await WriteAsync([change], $"Wrote {Path.GetFileName(change.Path)}.").ConfigureAwait(true))
        {
            ClosePasting();
            await ScanCommand.ExecuteAsync(null).ConfigureAwait(true);
        }
    }

    protected override Task AfterUndoAsync() => ScanCommand.ExecuteAsync(null);

    public void LoadExample()
    {
        _isExample = true;
        var set = new ResxSet("Bookstore.Web/Resources", "Messages", "en",
        [
            Example(null, ("Welcome", "Welcome to the bookstore"), ("Cart.Items", "{0} books in your cart"), ("Cart.Empty", "Your cart is empty"), ("Order.Sent", "Order {0} was sent on {1:d}"),
                ("Menu", "Menu"), ("Checkout", "Go to checkout")),
            Example("fr", ("Welcome", "Bienvenue à la librairie"), ("Cart.Items", "{0} livres dans votre panier"), ("Order.Sent", "La commande {0} a été envoyée"), ("Menu", "Menu")),
            Example("pt", ("Welcome", "Bem-vindo à livraria"), ("Cart.Items", "{0} livros no carrinho"), ("Cart.Empty", "O carrinho está vazio"), ("Order.Sent", "A encomenda {0} foi enviada a {1:d}"),
                ("Menu", "Menu"), ("Checkout", ""), ("Gift", "Embrulhar para oferta")),
            Example("pt-BR", ("Cart.Items", "{0} livros no seu carrinho"), ("Order.Sent", "O pedido {0} foi enviado em {1:d}")),
        ]);
        Show([new TranslationSetViewModel(set, Translations.Compare(set), string.Empty)]);
        Summary = "An example: scan a folder to see your own files.";

        static ResxFile Example(string? language, params (string Key, string Text)[] texts) =>
            new(language is null ? "Messages.resx" : $"Messages.{language}.resx", language, [.. texts.Select((t, i) => new ResxText(t.Key, t.Text, null, i + 1))], []);
    }
}
