using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

/// <summary>A field the user can tick and rename.</summary>
public sealed partial class FakeFieldRow(FakeDataViewModel owner, FakeField field, string title, bool isChecked) : ObservableObject
{
    public FakeField Field { get; } = field;

    public string Title { get; } = title;

    [ObservableProperty]
    private bool _isChecked = isChecked;

    [ObservableProperty]
    private string _name = FakeData.DefaultName(field);

    partial void OnIsCheckedChanged(bool value) => owner.Regenerate();

    partial void OnNameChanged(string value) => owner.Regenerate();
}

public sealed partial class FakeDataViewModel : SmallToolViewModel
{
    private Random _random = new();
    private int _seed = Environment.TickCount;

    public FakeDataViewModel(IToolHost host)
        : base(host)
    {
        Fields =
        [
            new(this, FakeField.Id, "Id (1, 2, 3...)", true),
            new(this, FakeField.Uuid, "GUID", false),
            new(this, FakeField.FirstName, "First name", false),
            new(this, FakeField.LastName, "Last name", false),
            new(this, FakeField.FullName, "Full name", true),
            new(this, FakeField.Email, "Email", true),
            new(this, FakeField.Phone, "Phone", false),
            new(this, FakeField.Company, "Company", false),
            new(this, FakeField.Street, "Street address", false),
            new(this, FakeField.City, "City", true),
            new(this, FakeField.PostalCode, "Postal code", false),
            new(this, FakeField.Country, "Country", false),
            new(this, FakeField.Date, "Date (birth date)", false),
            new(this, FakeField.DateTime, "Date and time (UTC)", false),
            new(this, FakeField.Number, "Whole number", false),
            new(this, FakeField.Amount, "Amount (2 decimals)", false),
            new(this, FakeField.Boolean, "Yes / no", false),
            new(this, FakeField.Iban, "IBAN (valid check digits)", false),
            new(this, FakeField.TaxNumber, "Tax number (NIF for Portugal)", false),
            new(this, FakeField.Sentence, "Sentence", false),
        ];
        _loaded = true;
        Regenerate();
    }

    private readonly bool _loaded;

    public IReadOnlyList<string> Units { get; } = ["Paragraphs", "Sentences", "Words"];

    public IReadOnlyList<string> Locales { get; } = ["English", "Portuguese"];

    public IReadOnlyList<string> Formats { get; } = ["JSON", "CSV", "SQL INSERT", "C# list"];

    public ObservableCollection<FakeFieldRow> Fields { get; }

    [ObservableProperty]
    private int _page;

    [ObservableProperty]
    private string _unit = "Paragraphs";

    [ObservableProperty]
    private decimal? _loremCount = 3;

    [ObservableProperty]
    private bool _startWithLorem = true;

    [ObservableProperty]
    private string _loremText = string.Empty;

    [ObservableProperty]
    private decimal? _rowCount = 10;

    [ObservableProperty]
    private string _locale = "Portuguese";

    [ObservableProperty]
    private string _format = "JSON";

    [ObservableProperty]
    private string _tableName = "Customers";

    [ObservableProperty]
    private string _dataText = string.Empty;

    partial void OnUnitChanged(string value) => MakeLorem();

    partial void OnLoremCountChanged(decimal? value) => MakeLorem();

    partial void OnStartWithLoremChanged(bool value) => MakeLorem();

    partial void OnRowCountChanged(decimal? value) => Regenerate();

    partial void OnLocaleChanged(string value) => Regenerate();

    partial void OnFormatChanged(string value) => Regenerate();

    partial void OnTableNameChanged(string value) => Regenerate();

    /// <summary>New random values (the same settings).</summary>
    [RelayCommand]
    private void Shuffle()
    {
        _seed = Environment.TickCount ^ _random.Next();
        _random = new Random(_seed);
        MakeLorem();
        Regenerate();
    }

    protected override void OnPaste(string text)
    {
        // Nothing to paste into: the tool only makes text.
    }

    private void MakeLorem()
    {
        var unit = Unit switch
        {
            "Sentences" => LoremUnit.Sentences,
            "Words" => LoremUnit.Words,
            _ => LoremUnit.Paragraphs,
        };
        LoremText = FakeData.Lorem(unit, (int)(LoremCount ?? 1), StartWithLorem, new Random(_seed));
    }

    internal void Regenerate()
    {
        if (!_loaded)
        {
            return;
        }

        if (LoremText.Length == 0)
        {
            MakeLorem();
        }

        var columns = Fields.Where(f => f.IsChecked).Select(f => new FakeColumn(f.Field, string.IsNullOrWhiteSpace(f.Name) ? FakeData.DefaultName(f.Field) : f.Name.Trim())).ToList();
        if (columns.Count == 0)
        {
            DataText = string.Empty;
            return;
        }

        var locale = Locale == "English" ? FakeLocale.English : FakeLocale.Portuguese;
        var rows = FakeData.Rows(columns, (int)Math.Clamp(RowCount ?? 1, 1, 10_000), locale, new Random(_seed));
        var format = Format switch
        {
            "CSV" => FakeFormat.Csv,
            "SQL INSERT" => FakeFormat.SqlInsert,
            "C# list" => FakeFormat.CSharp,
            _ => FakeFormat.Json,
        };
        DataText = FakeData.Format(columns, rows, format, TableName);
    }
}
