using CommunityToolkit.Mvvm.ComponentModel;

namespace DevToolsHub.Secrets.UI.ViewModels;

/// <summary>One secret: its flat name and value. The value stays hidden until revealed.</summary>
public sealed partial class SecretEntryViewModel : ViewModelBase
{
    private readonly Action _changed;

    public SecretEntryViewModel(string key, string value, bool isNew, Action changed)
    {
        _key = key;
        _value = value;
        IsNew = isNew;
        _changed = changed;
    }

    public bool IsNew { get; }

    [ObservableProperty] private string _key;
    [ObservableProperty] private string _value;
    [ObservableProperty] private bool _isRevealed;
    [ObservableProperty] private bool _isVisible = true;

    /// <summary>The section part of the name ("Logging:LogLevel" for "Logging:LogLevel:Default").</summary>
    public string Section => Key.LastIndexOf(':') is var i and > 0 ? Key[..i] : string.Empty;

    public KeyValuePair<string, string> ToPair() => new(Key, Value);

    partial void OnKeyChanged(string value)
    {
        OnPropertyChanged(nameof(Section));
        _changed();
    }

    partial void OnValueChanged(string value) => _changed();
}
