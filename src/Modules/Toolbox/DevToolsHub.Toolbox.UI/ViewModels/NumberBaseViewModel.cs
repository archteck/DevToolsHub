using System.Globalization;
using System.Numerics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed record BaseOption(int Base, string Name);

/// <summary>One bit of the number: <paramref name="Index"/> 0 is the last one.</summary>
public sealed record BitCell(int Index, bool IsOn)
{
    public string Text => IsOn ? "1" : "0";

    public string Tip => $"Bit {Index}, worth {(BigInteger.One << Index).ToString("N0", CultureInfo.InvariantCulture)}. Click to turn it {(IsOn ? "off" : "on")}.";
}

/// <summary>Eight bits, the way a memory view groups them.</summary>
public sealed record ByteCells(string Range, string Hex, IReadOnlyList<BitCell> Bits);

public sealed partial class NumberBaseViewModel(IToolHost host) : SmallToolViewModel(host)
{
    public IReadOnlyList<BaseOption> Bases { get; } =
        [new(0, "Guess from 0x / 0b / 0o"), new(10, "Decimal"), new(16, "Hexadecimal"), new(2, "Binary"), new(8, "Octal")];

    [ObservableProperty]
    private string _input = string.Empty;

    [ObservableProperty]
    private BaseOption? _selectedBase;

    [ObservableProperty]
    private NumberViews _views = NumberBases.Convert(string.Empty);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    /// <summary>The bytes of the number, the highest first; empty when it needs more than 64 bits.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBits), nameof(BitsTitle))]
    private IReadOnlyList<ByteCells> _bytes = [];

    public bool HasBits => Bytes.Count > 0;

    public string BitsTitle => $"BITS ({Bytes.Count * 8})";

    public bool HasError => Error is not null;

    partial void OnInputChanged(string value) => Run();

    partial void OnSelectedBaseChanged(BaseOption? value) => Run();

    protected override string? Example => ToolExamples.NumberInput;

    protected override void OnPaste(string text) => Input = text.Trim();

    private void Run()
    {
        Views = NumberBases.Convert(Input, SelectedBase?.Base ?? 0);
        Error = Views.Error;
        Bytes = Views.Value is { } value ? [.. BytesOf(value, Views.BitCount)] : [];
    }

    private static IEnumerable<ByteCells> BytesOf(BigInteger value, int bitCount)
    {
        for (var first = bitCount - 8; first >= 0; first -= 8)
        {
            var part = (int)((value >> first) & 0xFF);
            var low = first;
            yield return new ByteCells($"{first + 7}-{first}", part.ToString("X2", CultureInfo.InvariantCulture),
                [.. Enumerable.Range(0, 8).Select(i => new BitCell(low + 7 - i, ((part >> (7 - i)) & 1) == 1))]);
        }
    }

    /// <summary>Turns a bit round and writes the number again, in the base it was typed in.</summary>
    [RelayCommand]
    private void ToggleBit(BitCell? bit)
    {
        if (bit is null || Views.Value is not { } value)
        {
            return;
        }

        var typed = SelectedBase?.Base ?? 0;
        var text = Input.Trim().TrimStart('-');
        var toBase = typed != 0 ? typed
            : text.StartsWith("0b", StringComparison.OrdinalIgnoreCase) ? 2
            : text.StartsWith("0o", StringComparison.OrdinalIgnoreCase) ? 8
            : text.Any(char.IsAsciiLetter) ? 16 : 10;
        Input = NumberBases.Write(NumberBases.ToggleBit(value, bit.Index, Views.BitCount), toBase, withPrefix: typed == 0);
    }
}
