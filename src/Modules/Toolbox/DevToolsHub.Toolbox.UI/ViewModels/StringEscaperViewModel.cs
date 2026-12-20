using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed record EscapeOption(EscapeLanguage Language, string Name);

public sealed partial class StringEscaperViewModel : SmallToolViewModel
{
    public StringEscaperViewModel(IToolHost host)
        : base(host)
    {
        Languages = [.. StringEscaper.Languages.Select(l => new EscapeOption(l.Language, l.Title))];
        _selectedLanguage = Languages[0];
    }

    public IReadOnlyList<EscapeOption> Languages { get; }

    [ObservableProperty]
    private EscapeOption _selectedLanguage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InputLabel), nameof(OutputLabel), nameof(CanQuote))]
    private bool _unescape;

    [ObservableProperty]
    private bool _addQuotes = true;

    [ObservableProperty]
    private string _input = string.Empty;

    [ObservableProperty]
    private string _output = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool HasError => Error is not null;

    public bool CanQuote => !Unescape;

    public string InputLabel => Unescape ? "ESCAPED " + SelectedLanguage.Name.ToUpperInvariant() : "TEXT";

    public string OutputLabel => Unescape ? "TEXT" : "ESCAPED " + SelectedLanguage.Name.ToUpperInvariant();

    partial void OnSelectedLanguageChanged(EscapeOption value)
    {
        OnPropertyChanged(nameof(InputLabel));
        OnPropertyChanged(nameof(OutputLabel));
        Convert();
    }

    partial void OnUnescapeChanged(bool value) => Convert();

    partial void OnAddQuotesChanged(bool value) => Convert();

    partial void OnInputChanged(string value) => Convert();

    [RelayCommand]
    private void Swap()
    {
        var output = Output;
        Unescape = !Unescape;
        Input = output;
    }

    [RelayCommand]
    private void Clear() => Input = string.Empty;

    protected override string? Example => ToolExamples.TextToEscape;

    protected override void OnPaste(string text) => Input = text;

    private void Convert()
    {
        if (string.IsNullOrEmpty(Input))
        {
            Output = string.Empty;
            Error = null;
            return;
        }

        var result = Unescape ? StringEscaper.Unescape(SelectedLanguage.Language, Input) : StringEscaper.Escape(SelectedLanguage.Language, Input, AddQuotes);
        Output = result.Text;
        Error = result.Error;
    }
}
