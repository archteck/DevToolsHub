using System.Globalization;
using System.Text.RegularExpressions;

namespace DevToolsHub.Toolbox.Core;

/// <summary>A colour: red, green and blue from 0 to 255, alpha from 0 (clear) to 1 (opaque).</summary>
public readonly record struct Rgba(byte R, byte G, byte B, double A = 1)
{
    public bool IsOpaque => A >= 0.9995;

    public byte Alpha255 => (byte)Math.Round(Math.Clamp(A, 0, 1) * 255);
}

/// <summary>Hue in degrees (0-360), the other two from 0 to 100.</summary>
public readonly record struct Hsx(double H, double S, double X);

/// <summary>The ways a colour is written, ready to copy.</summary>
public sealed record ColorViews(string Hex, string Rgb, string Hsl, string Hsv, string Xaml, string CSharp, string? Name);

public sealed record ColorParse(Rgba? Color, string? Error);

/// <summary>
/// Reads and writes colours as HEX, rgb(), hsl(), hsv(), XAML #AARRGGBB, 0xAARRGGBB, Color.FromArgb and CSS names,
/// and works out the contrast of a colour against white and black (WCAG 2).
/// </summary>
public static partial class ColorCodec
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static ColorParse Parse(string? text)
    {
        var s = (text ?? string.Empty).Trim().TrimEnd(';').Trim().Trim('"', '\'').Trim();
        if (s.Length == 0)
        {
            return new ColorParse(null, null);
        }

        var lower = s.ToLowerInvariant();
        if (Named.TryGetValue(lower.Replace(" ", string.Empty, StringComparison.Ordinal), out var named))
        {
            return new ColorParse(named, null);
        }

        if (lower.StartsWith('#'))
        {
            return ParseHex(lower[1..], argb: false);
        }

        if (lower.StartsWith("0x", StringComparison.Ordinal))
        {
            // 0xAARRGGBB or 0xRRGGBB: the .NET / Win32 way, alpha first.
            return ParseHex(lower[2..], argb: true);
        }

        var call = FunctionCall().Match(lower);
        if (call.Success)
        {
            return ParseFunction(call.Groups["name"].Value, call.Groups["args"].Value);
        }

        if (HexDigits().IsMatch(lower) && lower.Length is 3 or 6 or 8 && lower.Any(c => c is >= 'a' and <= 'f'))
        {
            return ParseHex(lower, argb: false);
        }

        var parts = SplitArguments(lower);
        if (parts.Count is 3 or 4 && parts.All(p => p.Length > 0 && (char.IsDigit(p[0]) || p[0] == '.')))
        {
            return ParseFunction("rgb", lower);
        }

        if (HexDigits().IsMatch(lower) && lower.Length is 6)
        {
            return ParseHex(lower, argb: false);
        }

        return new ColorParse(null, "Not a colour I know: try #3b82f6, rgb(59, 130, 246), hsl(217, 91%, 60%), hsv(217, 76%, 96%) or a name like teal.");
    }

    private static ColorParse ParseHex(string hex, bool argb)
    {
        hex = hex.Replace("_", string.Empty, StringComparison.Ordinal);
        if (!HexDigits().IsMatch(hex))
        {
            return new ColorParse(null, "A HEX colour has only the digits 0-9 and a-f.");
        }

        if (hex.Length is 3 or 4 && !argb)
        {
            hex = string.Concat(hex.Select(c => new string(c, 2)));
        }

        byte At(int i) => byte.Parse(hex.AsSpan(i, 2), NumberStyles.HexNumber, Inv);
        return hex.Length switch
        {
            6 => new ColorParse(new Rgba(At(0), At(2), At(4)), null),
            8 when argb => new ColorParse(new Rgba(At(2), At(4), At(6), At(0) / 255.0), null),
            8 => new ColorParse(new Rgba(At(0), At(2), At(4), At(6) / 255.0), null),
            _ => new ColorParse(null, "A HEX colour has 3, 4, 6 or 8 digits: #f80, #f80c, #ff8800, #ff8800cc."),
        };
    }

    private static ColorParse ParseFunction(string name, string args)
    {
        var parts = SplitArguments(args);
        try
        {
            switch (name)
            {
                case "rgb" or "rgba":
                    if (parts.Count is not (3 or 4))
                    {
                        return new ColorParse(null, "rgb() takes red, green and blue (0-255 or %), and an optional alpha.");
                    }

                    return new ColorParse(new Rgba(Channel(parts[0]), Channel(parts[1]), Channel(parts[2]), parts.Count == 4 ? Alpha(parts[3]) : 1), null);
                case "hsl" or "hsla" or "hsv" or "hsva" or "hsb" or "hsba":
                    if (parts.Count is not (3 or 4))
                    {
                        return new ColorParse(null, $"{name}() takes a hue (0-360), two percentages and an optional alpha.");
                    }

                    var hsx = new Hsx(Hue(parts[0]), Percent(parts[1]), Percent(parts[2]));
                    var alpha = parts.Count == 4 ? Alpha(parts[3]) : 1;
                    var rgb = name.StartsWith("hsl", StringComparison.Ordinal) ? FromHsl(hsx) : FromHsv(hsx);
                    return new ColorParse(rgb with { A = alpha }, null);
                case "color.fromargb" or "fromargb":
                    var n = parts.Select(p => int.Parse(p, NumberStyles.Integer, Inv)).ToList();
                    if (n.Count == 1)
                    {
                        var v = unchecked((uint)n[0]);
                        return new ColorParse(new Rgba((byte)(v >> 16), (byte)(v >> 8), (byte)v, (byte)(v >> 24) / 255.0), null);
                    }

                    return n.Count switch
                    {
                        3 => new ColorParse(new Rgba(Byte(n[0]), Byte(n[1]), Byte(n[2])), null),
                        4 => new ColorParse(new Rgba(Byte(n[1]), Byte(n[2]), Byte(n[3]), Byte(n[0]) / 255.0), null),
                        _ => new ColorParse(null, "Color.FromArgb takes (r, g, b) or (a, r, g, b)."),
                    };
                case "color.fromrgb" or "fromrgb":
                    var m = parts.Select(p => int.Parse(p, NumberStyles.Integer, Inv)).ToList();
                    return m.Count == 3 ? new ColorParse(new Rgba(Byte(m[0]), Byte(m[1]), Byte(m[2])), null) : new ColorParse(null, "Color.FromRgb takes (r, g, b).");
                default:
                    return new ColorParse(null, $"{name}() isn't a colour function I know: use rgb(), hsl() or hsv().");
            }
        }
        catch (FormatException)
        {
            return new ColorParse(null, $"A value of {name}() isn't a number.");
        }
        catch (OverflowException)
        {
            return new ColorParse(null, $"A value of {name}() is out of range.");
        }
    }

    private static List<string> SplitArguments(string args) =>
        [.. args.Replace("/", " ", StringComparison.Ordinal).Split([',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private static byte Byte(int value) => value is >= 0 and <= 255 ? (byte)value : throw new OverflowException();

    private static byte Channel(string s) => s.EndsWith('%')
        ? (byte)Math.Round(Math.Clamp(Number(s[..^1]), 0, 100) * 2.55)
        : (byte)Math.Round(Math.Clamp(Number(s), 0, 255));

    private static double Alpha(string s) => s.EndsWith('%') ? Math.Clamp(Number(s[..^1]) / 100, 0, 1) : Math.Clamp(Number(s), 0, 1);

    private static double Percent(string s) => Math.Clamp(Number(s.TrimEnd('%')), 0, 100);

    private static double Hue(string s)
    {
        var turn = s.EndsWith("turn", StringComparison.Ordinal);
        var value = Number(s.Replace("deg", string.Empty, StringComparison.Ordinal).Replace("turn", string.Empty, StringComparison.Ordinal).TrimEnd('°'));
        value = turn ? value * 360 : value;
        return ((value % 360) + 360) % 360;
    }

    private static double Number(string s) => double.Parse(s, NumberStyles.Float, Inv);

    // ---------------------------------------------------------------- formats

    public static ColorViews Format(Rgba c)
    {
        var hsl = ToHsl(c);
        var hsv = ToHsv(c);
        var a = Round(c.A, 3);
        return new ColorViews(
            Hex(c),
            c.IsOpaque ? $"rgb({c.R}, {c.G}, {c.B})" : $"rgba({c.R}, {c.G}, {c.B}, {a})",
            c.IsOpaque ? $"hsl({Round(hsl.H, 0)}, {Round(hsl.S, 0)}%, {Round(hsl.X, 0)}%)" : $"hsla({Round(hsl.H, 0)}, {Round(hsl.S, 0)}%, {Round(hsl.X, 0)}%, {a})",
            c.IsOpaque ? $"hsv({Round(hsv.H, 0)}, {Round(hsv.S, 0)}%, {Round(hsv.X, 0)}%)" : $"hsva({Round(hsv.H, 0)}, {Round(hsv.S, 0)}%, {Round(hsv.X, 0)}%, {a})",
            $"#{c.Alpha255:X2}{c.R:X2}{c.G:X2}{c.B:X2}",
            c.IsOpaque ? $"Color.FromArgb({c.R}, {c.G}, {c.B})" : $"Color.FromArgb({c.Alpha255}, {c.R}, {c.G}, {c.B})",
            NameOf(c));
    }

    /// <summary>#rrggbb, or #rrggbbaa when the colour isn't opaque (CSS order: alpha last).</summary>
    public static string Hex(Rgba c) => c.IsOpaque ? $"#{c.R:x2}{c.G:x2}{c.B:x2}" : $"#{c.R:x2}{c.G:x2}{c.B:x2}{c.Alpha255:x2}";

    private static string Round(double value, int digits) => Math.Round(value, digits, MidpointRounding.AwayFromZero).ToString(Inv);

    public static string? NameOf(Rgba c) =>
        c.IsOpaque ? Named.Where(n => n.Value == c && n.Key != "transparent").Select(n => n.Key).Order(StringComparer.Ordinal).FirstOrDefault() : null;

    // ---------------------------------------------------------------- HSL and HSV

    public static Hsx ToHsl(Rgba c)
    {
        var (r, g, b) = (c.R / 255.0, c.G / 255.0, c.B / 255.0);
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2;
        var d = max - min;
        var s = d == 0 ? 0 : d / (1 - Math.Abs((2 * l) - 1));
        return new Hsx(HueOf(r, g, b, max, d), s * 100, l * 100);
    }

    public static Hsx ToHsv(Rgba c)
    {
        var (r, g, b) = (c.R / 255.0, c.G / 255.0, c.B / 255.0);
        var max = Math.Max(r, Math.Max(g, b));
        var d = max - Math.Min(r, Math.Min(g, b));
        return new Hsx(HueOf(r, g, b, max, d), max == 0 ? 0 : d / max * 100, max * 100);
    }

    private static double HueOf(double r, double g, double b, double max, double d)
    {
        if (d == 0)
        {
            return 0;
        }

        double h;
        if (max == r)
        {
            h = ((g - b) / d) % 6;
        }
        else if (max == g)
        {
            h = ((b - r) / d) + 2;
        }
        else
        {
            h = ((r - g) / d) + 4;
        }

        h *= 60;
        return h < 0 ? h + 360 : h;
    }

    public static Rgba FromHsl(Hsx hsl)
    {
        var s = Math.Clamp(hsl.S, 0, 100) / 100;
        var l = Math.Clamp(hsl.X, 0, 100) / 100;
        var chroma = (1 - Math.Abs((2 * l) - 1)) * s;
        return FromChroma(hsl.H, chroma, l - (chroma / 2));
    }

    public static Rgba FromHsv(Hsx hsv)
    {
        var s = Math.Clamp(hsv.S, 0, 100) / 100;
        var v = Math.Clamp(hsv.X, 0, 100) / 100;
        var chroma = v * s;
        return FromChroma(hsv.H, chroma, v - chroma);
    }

    private static Rgba FromChroma(double hue, double chroma, double m)
    {
        var h = (((hue % 360) + 360) % 360) / 60;
        var x = chroma * (1 - Math.Abs((h % 2) - 1));
        var (r, g, b) = h switch
        {
            < 1 => (chroma, x, 0.0),
            < 2 => (x, chroma, 0.0),
            < 3 => (0.0, chroma, x),
            < 4 => (0.0, x, chroma),
            < 5 => (x, 0.0, chroma),
            _ => (chroma, 0.0, x),
        };
        static byte To255(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255, MidpointRounding.AwayFromZero);
        return new Rgba(To255(r + m), To255(g + m), To255(b + m));
    }

    // ---------------------------------------------------------------- contrast

    /// <summary>WCAG 2 relative luminance, from 0 (black) to 1 (white). Alpha is ignored.</summary>
    public static double Luminance(Rgba c)
    {
        static double Linear(byte v)
        {
            var s = v / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Linear(c.R)) + (0.7152 * Linear(c.G)) + (0.0722 * Linear(c.B));
    }

    /// <summary>WCAG 2 contrast ratio, from 1 to 21.</summary>
    public static double Contrast(Rgba a, Rgba b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>"AAA", "AA", "AA large" or "Fails", for normal text at the given ratio.</summary>
    public static string ContrastGrade(double ratio) => ratio switch
    {
        >= 7 => "AAA",
        >= 4.5 => "AA",
        >= 3 => "AA large text only",
        _ => "Fails",
    };

    /// <summary>Lighter and darker steps of a colour (same hue and saturation), from light to dark.</summary>
    public static IReadOnlyList<Rgba> Shades(Rgba c, int steps = 9)
    {
        var hsl = ToHsl(c);
        return [.. Enumerable.Range(1, steps).Select(i => FromHsl(hsl with { X = 100.0 - (i * 100.0 / (steps + 1)) }) with { A = c.A })];
    }

    // ---------------------------------------------------------------- names

    /// <summary>The CSS named colours.</summary>
    public static IReadOnlyDictionary<string, Rgba> Named { get; } = BuildNames();

    private static Dictionary<string, Rgba> BuildNames()
    {
        const string table = """
            aliceblue f0f8ff antiquewhite faebd7 aqua 00ffff aquamarine 7fffd4 azure f0ffff beige f5f5dc bisque ffe4c4 black 000000
            blanchedalmond ffebcd blue 0000ff blueviolet 8a2be2 brown a52a2a burlywood deb887 cadetblue 5f9ea0 chartreuse 7fff00
            chocolate d2691e coral ff7f50 cornflowerblue 6495ed cornsilk fff8dc crimson dc143c cyan 00ffff darkblue 00008b
            darkcyan 008b8b darkgoldenrod b8860b darkgray a9a9a9 darkgreen 006400 darkgrey a9a9a9 darkkhaki bdb76b darkmagenta 8b008b
            darkolivegreen 556b2f darkorange ff8c00 darkorchid 9932cc darkred 8b0000 darksalmon e9967a darkseagreen 8fbc8f
            darkslateblue 483d8b darkslategray 2f4f4f darkslategrey 2f4f4f darkturquoise 00ced1 darkviolet 9400d3 deeppink ff1493
            deepskyblue 00bfff dimgray 696969 dimgrey 696969 dodgerblue 1e90ff firebrick b22222 floralwhite fffaf0 forestgreen 228b22
            fuchsia ff00ff gainsboro dcdcdc ghostwhite f8f8ff gold ffd700 goldenrod daa520 gray 808080 green 008000 greenyellow adff2f
            grey 808080 honeydew f0fff0 hotpink ff69b4 indianred cd5c5c indigo 4b0082 ivory fffff0 khaki f0e68c lavender e6e6fa
            lavenderblush fff0f5 lawngreen 7cfc00 lemonchiffon fffacd lightblue add8e6 lightcoral f08080 lightcyan e0ffff
            lightgoldenrodyellow fafad2 lightgray d3d3d3 lightgreen 90ee90 lightgrey d3d3d3 lightpink ffb6c1 lightsalmon ffa07a
            lightseagreen 20b2aa lightskyblue 87cefa lightslategray 778899 lightslategrey 778899 lightsteelblue b0c4de lightyellow ffffe0
            lime 00ff00 limegreen 32cd32 linen faf0e6 magenta ff00ff maroon 800000 mediumaquamarine 66cdaa mediumblue 0000cd
            mediumorchid ba55d3 mediumpurple 9370db mediumseagreen 3cb371 mediumslateblue 7b68ee mediumspringgreen 00fa9a
            mediumturquoise 48d1cc mediumvioletred c71585 midnightblue 191970 mintcream f5fffa mistyrose ffe4e1 moccasin ffe4b5
            navajowhite ffdead navy 000080 oldlace fdf5e6 olive 808000 olivedrab 6b8e23 orange ffa500 orangered ff4500 orchid da70d6
            palegoldenrod eee8aa palegreen 98fb98 paleturquoise afeeee palevioletred db7093 papayawhip ffefd5 peachpuff ffdab9
            peru cd853f pink ffc0cb plum dda0dd powderblue b0e0e6 purple 800080 rebeccapurple 663399 red ff0000 rosybrown bc8f8f
            royalblue 4169e1 saddlebrown 8b4513 salmon fa8072 sandybrown f4a460 seagreen 2e8b57 seashell fff5ee sienna a0522d
            silver c0c0c0 skyblue 87ceeb slateblue 6a5acd slategray 708090 slategrey 708090 snow fffafa springgreen 00ff7f
            steelblue 4682b4 tan d2b48c teal 008080 thistle d8bfd8 tomato ff6347 turquoise 40e0d0 violet ee82ee wheat f5deb3
            white ffffff whitesmoke f5f5f5 yellow ffff00 yellowgreen 9acd32
            """;
        var words = table.Split([' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var names = new Dictionary<string, Rgba>(StringComparer.Ordinal);
        for (var i = 0; i + 1 < words.Length; i += 2)
        {
            var hex = words[i + 1];
            names[words[i]] = new Rgba(
                byte.Parse(hex.AsSpan(0, 2), NumberStyles.HexNumber, Inv),
                byte.Parse(hex.AsSpan(2, 2), NumberStyles.HexNumber, Inv),
                byte.Parse(hex.AsSpan(4, 2), NumberStyles.HexNumber, Inv));
        }

        names["transparent"] = new Rgba(0, 0, 0, 0);
        return names;
    }

    [GeneratedRegex(@"^(?<name>[a-z.]+)\s*\((?<args>[^()]*)\)$", RegexOptions.CultureInvariant)]
    private static partial Regex FunctionCall();

    [GeneratedRegex("^[0-9a-f]+$", RegexOptions.CultureInvariant)]
    private static partial Regex HexDigits();
}
