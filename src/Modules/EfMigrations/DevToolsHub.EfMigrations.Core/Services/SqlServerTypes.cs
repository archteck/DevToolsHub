using System.Globalization;
using System.Text.RegularExpressions;
using DevToolsHub.EfMigrations.Core.Models;

namespace DevToolsHub.EfMigrations.Core.Services;

/// <summary>
/// What <c>ALTER TABLE ... ALTER COLUMN</c> does to the values of a column when its type changes. The answers were
/// compared with what SQL Server 2022 does on a table with rows.
/// </summary>
internal static partial class SqlServerTypes
{
    private const string Rewrites = "SQL Server rewrites every row, and nobody can use the table until it ends.";

    private enum Family
    {
        Integer,
        Bit,
        Decimal,
        Float,
        Text,
        Binary,
        Date,
        Guid,
        Other,
    }

    /// <summary>What changing a column from one type to the other does; null when it changes nothing in the rows.</summary>
    public static (RiskKind Kind, string Detail)? Change(string from, string to)
    {
        var a = Parse(from);
        var b = Parse(to);
        if (a == b)
        {
            return null;
        }

        return (a.Family, b.Family) switch
        {
            (Family.Integer, Family.Integer) => b.Size > a.Size
                ? (RiskKind.Blocks, Rewrites)
                : Fails($"a value doesn't fit in {to}"),
            (Family.Integer, Family.Bit) => Changes("every number other than 0 becomes 1"),
            (Family.Bit, Family.Integer or Family.Decimal or Family.Float) => (RiskKind.Blocks, Rewrites),
            (Family.Integer, Family.Decimal) => b.Precision - b.Scale >= a.Precision ? (RiskKind.Blocks, Rewrites) : Fails($"a value doesn't fit in {to}"),
            (Family.Integer, Family.Float) => a.Precision <= b.Precision ? (RiskKind.Blocks, Rewrites) : Changes("large numbers are rounded"),
            (Family.Decimal, Family.Decimal) => Decimals(a, b, to),
            (Family.Decimal or Family.Float, Family.Integer) => Changes("everything after the decimal point is cut", $"a value doesn't fit in {to}"),
            (Family.Decimal or Family.Float, Family.Bit) => Changes("every number other than 0 becomes 1"),
            (Family.Float, Family.Decimal) => Changes(b.Scale == 0 ? "values are rounded to whole numbers" : $"values are rounded to {b.Scale} decimal places", $"a value doesn't fit in {to}"),
            (Family.Decimal, Family.Float) => Changes("values become approximate, so totals can stop matching"),
            (Family.Float, Family.Float) => b.Precision >= a.Precision ? (RiskKind.Blocks, Rewrites) : Changes("values keep about 7 digits"),
            (Family.Text, Family.Text) => Texts(a, b, to),
            (Family.Binary, Family.Binary) => b.Length < a.Length ? Fails($"a value is longer than {to}")
                : a.Fixed || b.Fixed || (b.Length == int.MaxValue && a.Length != int.MaxValue) ? (RiskKind.Blocks, Rewrites) : null,
            (Family.Date, Family.Date) => Dates(a, b, to),
            (Family.Text, Family.Integer or Family.Bit or Family.Decimal or Family.Float or Family.Date or Family.Guid) =>
                Fails($"a value can't be read as {to}"),
            (Family.Float, Family.Text) => Changes("numbers are written as text with 6 digits, such as 1.23457e+006"),
            (Family.Date, Family.Text) when a.Name is "datetime" or "smalldatetime" => Changes("dates are written as text such as \"May  6 2026  7:08AM\", without the seconds"),
            (Family.Integer or Family.Bit or Family.Decimal or Family.Date or Family.Guid, Family.Text) => Fails($"a value written as text is longer than {to}"),
            _ => (RiskKind.MayFail, $"SQL Server may refuse to turn {from} into {to}, or the values may not be the same afterwards: try it on a copy of the database."),
        };
    }

    private static (RiskKind, string)? Decimals(SqlType a, SqlType b, string to)
    {
        var losesDigits = b.Precision - b.Scale < a.Precision - a.Scale;
        if (b.Scale < a.Scale)
        {
            return Changes(b.Scale == 0 ? "values are rounded to whole numbers" : $"values are rounded to {b.Scale} decimal places",
                losesDigits ? $"a value doesn't fit in {to}" : null);
        }

        // Same scale and more digits: the rows change only when the number takes more bytes.
        return losesDigits ? Fails($"a value doesn't fit in {to}")
            : a.Name == b.Name && a.Scale == b.Scale && a.Size == b.Size ? null
            : (RiskKind.Blocks, Rewrites);
    }

    private static (RiskKind, string)? Texts(SqlType a, SqlType b, string to)
    {
        var shorter = b.Length < a.Length;
        if (a.Unicode && !b.Unicode)
        {
            return Changes($"characters that {b.Name} doesn't have, such as those of other alphabets, become \"?\"", shorter ? $"a value is longer than {to}" : null);
        }

        return shorter ? Fails($"a value is longer than {to}")
            : a.Unicode != b.Unicode || a.Fixed || b.Fixed || (b.Length == int.MaxValue && a.Length != int.MaxValue) ? (RiskKind.Blocks, Rewrites)
            : null;
    }

    private static (RiskKind, string)? Dates(SqlType a, SqlType b, string to)
    {
        var lost = new List<string>();
        if (a.HasDate && !b.HasDate)
        {
            lost.Add("the date is lost");
        }

        if (a.HasTime && !b.HasTime)
        {
            lost.Add("the time is lost");
        }

        if (a.HasOffset && !b.HasOffset)
        {
            lost.Add("the time zone offset is lost");
        }

        if (a.HasTime && b.HasTime && b.Precision < a.Precision)
        {
            lost.Add(b.Name == "smalldatetime" ? "times are rounded to the minute" : "fractions of a second are rounded");
        }

        var range = b.Name is "datetime" or "smalldatetime" && a.HasDate && a.Name != b.Name && !(a.Name == "smalldatetime" && b.Name == "datetime")
            ? $"a date is outside what {to} can hold"
            : null;
        return lost.Count > 0 ? Changes(string.Join(" and ", lost), range)
            : range is not null ? Fails(range)
            : (RiskKind.Blocks, Rewrites);
    }

    private static (RiskKind, string) Changes(string what, string? fails = null) =>
        (RiskKind.ChangesData, $"{char.ToUpperInvariant(what[0])}{what[1..]}, and reverting doesn't bring them back.{(fails is null ? string.Empty : $" It fails if {fails}.")} The table is blocked while it runs.");

    private static (RiskKind, string) Fails(string when) => (RiskKind.MayFail, $"Fails if {when}. The table is blocked while SQL Server goes through the rows.");

    private static SqlType Parse(string text)
    {
        var match = TypePattern.Match(text);
        var name = match.Groups["name"].Value.ToLowerInvariant();
        int? first = match.Groups["a"].Value is { Length: > 0 } n
            ? n.Equals("max", StringComparison.OrdinalIgnoreCase) ? int.MaxValue : int.Parse(n, CultureInfo.InvariantCulture)
            : null;
        var second = match.Groups["b"].Value is { Length: > 0 } s ? int.Parse(s, CultureInfo.InvariantCulture) : 0;
        return name switch
        {
            "tinyint" => new(name, Family.Integer) { Size = 1, Precision = 3 },
            "smallint" => new(name, Family.Integer) { Size = 2, Precision = 5 },
            "int" => new(name, Family.Integer) { Size = 4, Precision = 10 },
            "bigint" => new(name, Family.Integer) { Size = 8, Precision = 19 },
            "bit" => new(name, Family.Bit),
            "decimal" or "numeric" or "dec" => new("decimal", Family.Decimal) { Precision = first ?? 18, Scale = second, Size = DecimalBytes(first ?? 18) },
            "money" => new(name, Family.Decimal) { Precision = 19, Scale = 4, Size = 8 },
            "smallmoney" => new(name, Family.Decimal) { Precision = 10, Scale = 4, Size = 4 },
            "real" => new("float", Family.Float) { Precision = 7 },
            "float" => new("float", Family.Float) { Precision = first is <= 24 ? 7 : 15 },
            "char" or "varchar" or "nchar" or "nvarchar" => new(name, Family.Text) { Length = first ?? 1, Unicode = name[0] == 'n', Fixed = !name.Contains("var", StringComparison.Ordinal) },
            "text" => new("varchar", Family.Text) { Length = int.MaxValue },
            "ntext" => new("nvarchar", Family.Text) { Length = int.MaxValue, Unicode = true },
            "binary" or "varbinary" => new(name, Family.Binary) { Length = first ?? 1, Fixed = name == "binary" },
            "image" => new("varbinary", Family.Binary) { Length = int.MaxValue },
            "date" => new(name, Family.Date) { HasDate = true },
            "time" => new(name, Family.Date) { HasTime = true, Precision = first ?? 7 },
            "datetime" => new(name, Family.Date) { HasDate = true, HasTime = true, Precision = 3 },
            "smalldatetime" => new(name, Family.Date) { HasDate = true, HasTime = true, Precision = -1 },
            "datetime2" => new(name, Family.Date) { HasDate = true, HasTime = true, Precision = first ?? 7 },
            "datetimeoffset" => new(name, Family.Date) { HasDate = true, HasTime = true, HasOffset = true, Precision = first ?? 7 },
            "uniqueidentifier" => new(name, Family.Guid),
            _ => new(text.Trim().ToLowerInvariant(), Family.Other),
        };
    }

    private static int DecimalBytes(int precision) => precision switch { <= 9 => 5, <= 19 => 9, <= 28 => 13, _ => 17 };

    /// <summary>Types whose values don't live in the row, or can't have a default kept apart from the rows.</summary>
    public static bool IsLarge(string type) => Parse(type) is { Length: int.MaxValue } or { Name: "xml" or "json" };

    [GeneratedRegex(@"^\s*\[?(?<name>[A-Za-z_][\w ]*?)\]?\s*(?:\(\s*(?<a>\d{1,4}|max)\s*(?:,\s*(?<b>\d{1,2})\s*)?\))?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex TypePattern { get; }

    private sealed record SqlType(string Name, Family Family)
    {
        public int Size { get; init; }

        public int Precision { get; init; }

        public int Scale { get; init; }

        public int Length { get; init; }

        public bool Unicode { get; init; }

        public bool Fixed { get; init; }

        public bool HasDate { get; init; }

        public bool HasTime { get; init; }

        public bool HasOffset { get; init; }
    }
}
