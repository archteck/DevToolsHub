using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

/// <summary>One step of the lighter-to-darker strip: click it to pick that colour.</summary>
public sealed record ColorShade(Rgba Color, IBrush Brush, string Hex);

/// <summary>
/// HEX, RGB, HSL and HSV of a colour typed or pasted in any of those forms (or as a CSS name, XAML #AARRGGBB,
/// 0xAARRGGBB or Color.FromArgb), with sliders, a preview, lighter and darker steps and the contrast with white and black.
/// </summary>
public sealed partial class ColorViewModel : SmallToolViewModel
{
    private static readonly Rgba White = new(255, 255, 255);
    private static readonly Rgba Black = new(0, 0, 0);

    private bool _syncing;

    public ColorViewModel(IToolHost host) : base(host) => Show(new Rgba(59, 130, 246), updateInput: true);

    [ObservableProperty]
    private string _input = string.Empty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool HasError => Error is not null;

    [ObservableProperty]
    private Rgba _color;

    [ObservableProperty]
    private ColorViews _views = ColorCodec.Format(default);

    [ObservableProperty]
    private IBrush _brush = Brushes.Transparent;

    /// <summary>White or black, whichever reads better on the colour.</summary>
    [ObservableProperty]
    private IBrush _textOnColor = Brushes.White;

    [ObservableProperty]
    private string _onWhite = string.Empty;

    [ObservableProperty]
    private string _onBlack = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<ColorShade> _shades = [];

    // The sliders: hue 0-360, the rest 0-100.
    [ObservableProperty]
    private double _hue;

    [ObservableProperty]
    private double _saturation;

    [ObservableProperty]
    private double _lightness;

    [ObservableProperty]
    private double _alpha = 100;

    protected override string? Example => "hsl(160, 84%, 39%)";

    protected override void OnPaste(string text) => Input = text.Trim();

    partial void OnInputChanged(string value)
    {
        if (_syncing)
        {
            return;
        }

        var parsed = ColorCodec.Parse(value);
        Error = parsed.Error;
        if (parsed.Color is { } color)
        {
            Show(color, updateInput: false);
        }
    }

    partial void OnHueChanged(double value) => FromSliders();

    partial void OnSaturationChanged(double value) => FromSliders();

    partial void OnLightnessChanged(double value) => FromSliders();

    partial void OnAlphaChanged(double value) => FromSliders();

    private void FromSliders()
    {
        if (_syncing)
        {
            return;
        }

        var color = ColorCodec.FromHsl(new Hsx(Hue, Saturation, Lightness)) with { A = Math.Round(Alpha) / 100 };
        Show(color, updateInput: true, keepSliders: true);
    }

    [RelayCommand]
    private void Pick(ColorShade? shade)
    {
        if (shade is not null)
        {
            Show(shade.Color, updateInput: true);
        }
    }

    private void Show(Rgba color, bool updateInput, bool keepSliders = false)
    {
        _syncing = true;
        try
        {
            Color = color;
            Views = ColorCodec.Format(color);
            Brush = new SolidColorBrush(ToAvalonia(color));
            var onWhite = ColorCodec.Contrast(color, White);
            var onBlack = ColorCodec.Contrast(color, Black);
            TextOnColor = onBlack >= onWhite ? Brushes.Black : Brushes.White;
            OnWhite = Ratio(onWhite);
            OnBlack = Ratio(onBlack);
            Shades = [.. ColorCodec.Shades(color).Select(c => new ColorShade(c, new SolidColorBrush(ToAvalonia(c)), ColorCodec.Hex(c)))];
            if (!keepSliders)
            {
                var hsl = ColorCodec.ToHsl(color);
                Hue = Math.Round(hsl.H);
                Saturation = Math.Round(hsl.S);
                Lightness = Math.Round(hsl.X);
                Alpha = Math.Round(color.A * 100);
            }

            if (updateInput)
            {
                Input = Views.Hex;
                Error = null;
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private static string Ratio(double ratio) =>
        string.Create(CultureInfo.InvariantCulture, $"{ratio:0.00}:1 · {ColorCodec.ContrastGrade(ratio)}");

    private static Color ToAvalonia(Rgba c) => Avalonia.Media.Color.FromArgb(c.Alpha255, c.R, c.G, c.B);
}
