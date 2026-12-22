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

/// <summary>Something a property of the sample can hold.</summary>
public sealed record FakeChoice(FakeRule Rule, string Title)
{
    public override string ToString() => Title;
}

/// <summary>A property of the sample JSON: what to put in it and, for a list, how many items.</summary>
public sealed partial class FakeJsonRow : ObservableObject
{
    private readonly FakeDataViewModel _owner;
    private readonly FakeJsonNode _node;
    private readonly FakeJsonNode? _value;

    public FakeJsonRow(FakeDataViewModel owner, FakeJsonNode node, int depth)
    {
        _owner = owner;
        _node = node;
        _value = node.Shape == FakeShape.Value ? node : node.Item is { Shape: FakeShape.Value } item ? item : null;
        Indent = depth * 16;
        _count = node.Count;
        _choice = _value is null ? null : owner.Choices.FirstOrDefault(c => c.Rule == _value.Rule);
    }

    public IReadOnlyList<FakeChoice> Choices => _owner.Choices;

    public double Indent { get; }

    public string Name => _node.Name.Length > 0 ? _node.Name : "(list)";

    public string Path => _node.Path;

    /// <summary>The sample's value, to recognise the property by.</summary>
    public string Sample => _value is { Samples: [var first, ..] } ? first.ToString() : string.Empty;

    public bool IsList => _node.Shape == FakeShape.List;

    public bool HasValue => _value is not null;

    [ObservableProperty]
    private FakeChoice? _choice;

    [ObservableProperty]
    private decimal? _count;

    partial void OnChoiceChanged(FakeChoice? value)
    {
        if (value is not null && _value is not null)
        {
            _value.Rule = value.Rule;
            _owner.RegenerateJson();
        }
    }

    partial void OnCountChanged(decimal? value)
    {
        _node.Count = (int)Math.Clamp(value ?? 0, 0, 1000);
        _owner.RegenerateJson();
    }
}

public sealed partial class FakeDataViewModel : SmallToolViewModel
{
    private const int JsonPage = 1;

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
            new(this, FakeField.Words, "Short text (2 or 3 words)", false),
            new(this, FakeField.Url, "Web address", false),
        ];
        Choices =
        [
            new(new FakeRule(FakeRuleKind.Sample), "Same as the sample"),
            new(new FakeRule(FakeRuleKind.Pattern), "Sample, other digits"),
            .. Fields.Select(f => new FakeChoice(new FakeRule(FakeRuleKind.Field, f.Field), f.Title)),
            new(new FakeRule(FakeRuleKind.Omit), "Leave it out"),
        ];
        _loaded = true;
        Regenerate();
    }

    private readonly bool _loaded;
    private FakeJsonNode? _root;

    public IReadOnlyList<string> Units { get; } = ["Paragraphs", "Sentences", "Words"];

    public IReadOnlyList<string> Locales { get; } = ["English", "Portuguese"];

    public IReadOnlyList<string> Formats { get; } = ["JSON", "CSV", "SQL INSERT", "C# list"];

    public ObservableCollection<FakeFieldRow> Fields { get; }

    /// <summary>What a property of the sample JSON can hold.</summary>
    public IReadOnlyList<FakeChoice> Choices { get; }

    public IReadOnlyList<string> Results { get; } = ["One object", "List"];

    [ObservableProperty]
    private string _sampleJson = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSampleError))]
    private string _sampleError = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<FakeJsonRow> _jsonRows = [];

    /// <summary>One object like the sample, or a list of them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsJsonList))]
    private string _result = "One object";

    [ObservableProperty]
    private decimal? _jsonCount = 10;

    [ObservableProperty]
    private string _jsonText = string.Empty;

    public bool IsJsonList => Result == "List";

    public bool HasSampleError => SampleError.Length > 0;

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

    partial void OnLocaleChanged(string value)
    {
        Regenerate();
        RegenerateJson();
    }

    partial void OnSampleJsonChanged(string value) => ReadSample();

    partial void OnResultChanged(string value) => RegenerateJson();

    partial void OnJsonCountChanged(decimal? value) => RegenerateJson();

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
        RegenerateJson();
    }

    protected override string? Example => ToolExamples.FakeJson;

    /// <summary>Text pasted into the tool is a sample JSON.</summary>
    protected override void OnPaste(string text)
    {
        Page = JsonPage;
        SampleJson = text;
    }

    [RelayCommand]
    private void ClearSample() => SampleJson = string.Empty;

    private void ReadSample()
    {
        var (root, error) = FakeJson.Analyze(SampleJson);
        SampleError = error ?? string.Empty;
        if (error is not null)
        {
            return; // Half typed: the rows and what was chosen for them stay until it reads again.
        }

        if (root is not null && _root is not null)
        {
            FakeJson.CopyChoices(_root, root);
        }

        if (root is not null && root.Shape != _root?.Shape)
        {
            Result = root.Shape == FakeShape.List ? "List" : "One object";
        }

        _root = root;
        var rows = new List<FakeJsonRow>();
        if (root is not null)
        {
            AddRows(root.Item ?? root, 0, rows);
        }

        JsonRows = rows;
        RegenerateJson();
    }

    /// <summary>The rows of what is inside a node, one level deeper for each object or list.</summary>
    private void AddRows(FakeJsonNode node, int depth, List<FakeJsonRow> rows)
    {
        if (node.Shape != FakeShape.Group)
        {
            rows.Add(new FakeJsonRow(this, node, depth));
            if (node.Item is { Shape: not FakeShape.Value } item)
            {
                AddRows(item, depth + 1, rows);
            }

            return;
        }

        foreach (var child in node.Children)
        {
            if (child.Shape == FakeShape.Group)
            {
                rows.Add(new FakeJsonRow(this, child, depth));
                AddRows(child, depth + 1, rows);
            }
            else
            {
                AddRows(child, depth, rows);
            }
        }
    }

    internal void RegenerateJson()
    {
        if (_root is null)
        {
            JsonText = string.Empty;
            return;
        }

        int? count = IsJsonList ? (int)Math.Clamp(JsonCount ?? 1, 1, 10_000) : null;
        var result = FakeJson.Generate(_root, count, Locale == "English" ? FakeLocale.English : FakeLocale.Portuguese, new Random(_seed));
        SampleError = result.Error ?? string.Empty;
        JsonText = result.Text;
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
