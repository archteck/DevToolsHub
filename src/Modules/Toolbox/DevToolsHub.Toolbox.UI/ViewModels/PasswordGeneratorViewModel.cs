using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

/// <summary>The options the tool remembers. Never the passwords.</summary>
public sealed class PasswordToolSettings
{
    public int Length { get; set; } = 20;

    public int Count { get; set; } = 5;

    public bool Uppercase { get; set; } = true;

    public bool Lowercase { get; set; } = true;

    public bool Digits { get; set; } = true;

    public bool Symbols { get; set; } = true;

    public string SymbolSet { get; set; } = PasswordOptions.DefaultSymbols;

    public bool ExcludeAmbiguous { get; set; }

    public bool RequireEveryKind { get; set; } = true;
}

[JsonSerializable(typeof(PasswordToolSettings))]
internal sealed partial class ToolboxJsonContext : JsonSerializerContext;

public sealed partial class PasswordGeneratorViewModel : ObservableObject
{
    public const int MaxCount = 100;
    private const string SettingsId = "password-generator";

    private readonly IToolHost _host;
    private readonly bool _loading;

    public PasswordGeneratorViewModel(IToolHost host)
    {
        _host = host;
        var saved = host.Settings.Load(SettingsId, ToolboxJsonContext.Default.PasswordToolSettings) ?? new PasswordToolSettings();
        _loading = true;
        Length = Math.Clamp(saved.Length, PasswordOptions.MinLength, PasswordOptions.MaxLength);
        Count = Math.Clamp(saved.Count, 1, MaxCount);
        Uppercase = saved.Uppercase;
        Lowercase = saved.Lowercase;
        Digits = saved.Digits;
        Symbols = saved.Symbols;
        SymbolSet = saved.SymbolSet;
        ExcludeAmbiguous = saved.ExcludeAmbiguous;
        RequireEveryKind = saved.RequireEveryKind;
        _loading = false;
        Generate();
    }

    [ObservableProperty]
    private decimal _length;

    [ObservableProperty]
    private decimal _count;

    [ObservableProperty]
    private bool _uppercase;

    [ObservableProperty]
    private bool _lowercase;

    [ObservableProperty]
    private bool _digits;

    [ObservableProperty]
    private bool _symbols;

    [ObservableProperty]
    private string _symbolSet = PasswordOptions.DefaultSymbols;

    [ObservableProperty]
    private bool _excludeAmbiguous;

    [ObservableProperty]
    private bool _requireEveryKind;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    [ObservableProperty]
    private string _strength = string.Empty;

    public bool HasError => Error is not null;

    public ObservableCollection<string> Passwords { get; } = [];

    internal PasswordOptions Options => new()
    {
        Length = (int)Length,
        Uppercase = Uppercase,
        Lowercase = Lowercase,
        Digits = Digits,
        Symbols = Symbols,
        SymbolSet = SymbolSet ?? string.Empty,
        ExcludeAmbiguous = ExcludeAmbiguous,
        RequireEveryKind = RequireEveryKind,
    };

    partial void OnLengthChanged(decimal value) => OptionsChanged();

    partial void OnCountChanged(decimal value) => OptionsChanged();

    partial void OnUppercaseChanged(bool value) => OptionsChanged();

    partial void OnLowercaseChanged(bool value) => OptionsChanged();

    partial void OnDigitsChanged(bool value) => OptionsChanged();

    partial void OnSymbolsChanged(bool value) => OptionsChanged();

    partial void OnSymbolSetChanged(string value) => OptionsChanged();

    partial void OnExcludeAmbiguousChanged(bool value) => OptionsChanged();

    partial void OnRequireEveryKindChanged(bool value) => OptionsChanged();

    private void OptionsChanged()
    {
        if (_loading)
        {
            return;
        }

        Generate();
        _host.Settings.Save(SettingsId, new PasswordToolSettings
        {
            Length = (int)Length,
            Count = (int)Count,
            Uppercase = Uppercase,
            Lowercase = Lowercase,
            Digits = Digits,
            Symbols = Symbols,
            SymbolSet = SymbolSet ?? string.Empty,
            ExcludeAmbiguous = ExcludeAmbiguous,
            RequireEveryKind = RequireEveryKind,
        }, ToolboxJsonContext.Default.PasswordToolSettings);
    }

    [RelayCommand]
    private void Generate()
    {
        Passwords.Clear();
        var options = Options;
        Error = PasswordGenerator.Validate(options);
        if (Error is not null)
        {
            Strength = string.Empty;
            return;
        }

        var bits = PasswordGenerator.EntropyBits(options);
        Strength = $"{PasswordGenerator.StrengthLabel(bits)} · about {bits:N0} bits of entropy";
        var count = Math.Clamp((int)Count, 1, MaxCount);
        for (var i = 0; i < count; i++)
        {
            Passwords.Add(PasswordGenerator.Generate(options));
        }
    }

    [RelayCommand]
    private async Task CopyAsync(string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            return;
        }

        await _host.Clipboard.SetTextAsync(password).ConfigureAwait(true);
        _host.Notifier.ShowInfo("Password copied.");
    }

    [RelayCommand]
    private async Task CopyAllAsync()
    {
        if (Passwords.Count == 0)
        {
            return;
        }

        await _host.Clipboard.SetTextAsync(string.Join(Environment.NewLine, Passwords)).ConfigureAwait(true);
        _host.Notifier.ShowInfo($"{Passwords.Count} passwords copied.");
    }

    [RelayCommand]
    private void ResetSymbols() => SymbolSet = PasswordOptions.DefaultSymbols;
}
