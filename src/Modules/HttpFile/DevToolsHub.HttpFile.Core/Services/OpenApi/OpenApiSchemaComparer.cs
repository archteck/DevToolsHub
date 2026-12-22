using System.Globalization;
using Microsoft.OpenApi;

namespace DevToolsHub.HttpFile.Core.Services.OpenApi;

/// <summary>
/// The differences of one operation or one pair of named schemas. Named schemas are compared once and linked from
/// everything that uses them, so a change in Book is one change however many operations return books.
/// </summary>
internal sealed class OpenApiFindings
{
    public List<OpenApiChange> Changes { get; } = [];

    public HashSet<OpenApiFindings> Uses { get; } = [];

    public void Add(OpenApiImpact impact, string location, string what, string? before, string? after, string why) =>
        Changes.Add(new OpenApiChange(impact, location, what, before, after, why));
}

/// <summary>
/// Compares two schemas from the client's side. The direction decides everything: a new required property breaks what the
/// client sends and is harmless in what it receives; a removed enum value the other way around.
/// </summary>
internal sealed class OpenApiSchemaComparer
{
    // Only reached by descriptions whose schemas go around in circles without a name.
    private const int MaxDepth = 64;

    // Changing one of these for another changes the type in the generated code, but not what travels.
    private static readonly HashSet<string> s_numberFormats = new(StringComparer.OrdinalIgnoreCase) { "int8", "uint8", "int16", "uint16", "int32", "uint32", "int64", "uint64", "float", "double", "decimal" };
    private static readonly string[] s_integerSizes = ["int8", "uint8", "int16", "uint16", "int32", "uint32", "int64", "uint64"];

    // The formats a generator turns into a type that can't hold any other text (Guid, DateTimeOffset...).
    private static readonly HashSet<string> s_strictFormats = new(StringComparer.OrdinalIgnoreCase) { "date-time", "date", "time", "duration", "uuid", "byte", "binary", "base64url" };

    private readonly Dictionary<(string Old, string New, bool Sent), OpenApiFindings> _named = [];

    /// <summary>References that lead nowhere: what is behind them wasn't compared.</summary>
    public HashSet<string> Unresolved { get; } = new(StringComparer.Ordinal);

    /// <param name="sent">True for what the client sends, false for what it receives.</param>
    public void Compare(IOpenApiSchema? before, IOpenApiSchema? after, bool sent, string location, OpenApiFindings findings, int depth = 0)
    {
        if ((before is null && after is null) || depth > MaxDepth)
        {
            return;
        }

        var (a, b) = (OpenApiShape.Read(before), OpenApiShape.Read(after));
        if (a.IsUnresolved || b.IsUnresolved)
        {
            Unresolved.Add((a.IsUnresolved ? a.Name : b.Name) ?? location);
            return;
        }

        if (a.Name is null || b.Name is null)
        {
            CompareShapes(a, b, before, after, sent, location, findings, depth);
            return;
        }

        // Whether null is allowed belongs to the place that uses the schema, not to the schema.
        CompareNull(a, b, sent, location, findings);
        var key = (a.Name, b.Name, sent);
        if (!_named.TryGetValue(key, out var shared))
        {
            _named[key] = shared = new OpenApiFindings();
            CompareShapes(a, b, before, after, sent, a.Name, shared, depth, skipNull: true);
        }

        findings.Uses.Add(shared);
    }

    private void CompareShapes(OpenApiShape a, OpenApiShape b, IOpenApiSchema? before, IOpenApiSchema? after, bool sent, string location,
        OpenApiFindings findings, int depth, bool skipNull = false)
    {
        if (!skipNull)
        {
            CompareNull(a, b, sent, location, findings);
        }

        if (a.Choices.Count > 0 || b.Choices.Count > 0)
        {
            CompareChoices(a, b, before, after, sent, location, findings, depth);
            return;
        }

        if (!CompareType(a, a.Type, b, b.Type, sent, location, findings))
        {
            return;
        }

        if (a.Name != b.Name && (a.IsNamedInCode || b.IsNamedInCode))
        {
            findings.Add(OpenApiImpact.MayBreak, location, "Schema has another name", a.Name ?? "no name", b.Name ?? "no name",
                "What travels is the same, but generators name the class after it: code that uses the class stops compiling once the client is generated again");
        }

        CompareValues(a, b, sent, location, findings);
        if (a.Values is null && b.Values is null)
        {
            CompareFormat(a, b, sent, location, findings);
        }

        if (sent)
        {
            CompareLimits(a, b, location, findings);
        }

        CompareProperties(a, b, sent, location, findings, depth);
        if (a.Items is not null || b.Items is not null)
        {
            Compare(a.Items, b.Items, sent, location + "[]", findings, depth + 1);
        }

        CompareMap(a, b, sent, location, findings, depth);
    }

    private static void CompareNull(OpenApiShape a, OpenApiShape b, bool sent, string location, OpenApiFindings findings)
    {
        if (a.IsNullable == b.IsNullable || (a.IsNullable ? b.Type == 0 && b.Choices.Count == 0 : a.Type == 0 && a.Choices.Count == 0))
        {
            // "Anything" already includes null.
            return;
        }

        if (sent)
        {
            findings.Add(b.IsNullable ? OpenApiImpact.Safe : OpenApiImpact.Breaks, location, b.IsNullable ? "Accepts null" : "No longer accepts null", a.Describe(), b.Describe(),
                b.IsNullable ? "Clients don't have to change" : "A client that sends null here is refused");
        }
        else
        {
            findings.Add(b.IsNullable ? OpenApiImpact.MayBreak : OpenApiImpact.Safe, location, b.IsNullable ? "Can now be null" : "Is never null now", a.Describe(), b.Describe(),
                b.IsNullable ? "Code that uses the value without checking it can fail" : "Clients don't have to change");
        }
    }

    /// <summary>False when the types are too different for the rest to be compared.</summary>
    private static bool CompareType(OpenApiShape a, JsonSchemaType typeA, OpenApiShape b, JsonSchemaType typeB, bool sent, string location, OpenApiFindings findings)
    {
        if (typeA == typeB)
        {
            return true;
        }

        var (from, to) = (a.Describe(), b.Describe());
        const JsonSchemaType Numbers = JsonSchemaType.Integer | JsonSchemaType.Number;
        var (numberA, numberB) = (typeA & ~JsonSchemaType.String, typeB & ~JsonSchemaType.String);
        if (numberA == numberB && numberA != 0 && (numberA & ~Numbers) == 0 && (typeA.HasFlag(JsonSchemaType.String) ? a : b).Parts.Exists(p => p.Pattern is not null))
        {
            findings.Add(OpenApiImpact.MayBreak, location, "Number that can also be text", from, to,
                "ASP.NET Core describes numbers like this when it also reads them from text, and still answers with a number. The type in the generated code can change");
            return false;
        }

        var (wide, narrow) = sent ? (typeB, typeA) : (typeA, typeB);
        if (Covers(wide, narrow))
        {
            findings.Add(OpenApiImpact.MayBreak, location, "Type changed", from, to,
                (sent ? "What clients send today is still accepted" : "Clients can still read what comes")
                + ", but the type in the generated code changes");
        }
        else
        {
            findings.Add(OpenApiImpact.Breaks, location, "Type changed", from, to,
                sent ? "What clients send today is no longer valid" : "Clients can't read the new type into the old one");
        }

        return false;
    }

    private static bool Covers(JsonSchemaType wide, JsonSchemaType narrow)
    {
        if (wide.HasFlag(JsonSchemaType.Number))
        {
            wide |= JsonSchemaType.Integer;
        }

        return wide == 0 || (narrow != 0 && (narrow & ~wide) == 0);
    }

    private static void CompareValues(OpenApiShape a, OpenApiShape b, bool sent, string location, OpenApiFindings findings)
    {
        if (a.Values is null && b.Values is null)
        {
            return;
        }

        if (a.Values is null || b.Values is null)
        {
            var closed = b.Values is not null;
            findings.Add(closed && sent ? OpenApiImpact.Breaks : OpenApiImpact.MayBreak, location, closed ? "Only some values now" : "Any value now",
                a.Values is null ? a.Describe() : List(a.Values), b.Values is null ? b.Describe() : List(b.Values),
                closed && sent ? "A value outside the list is refused" : "The type in the generated code changes between an enum and a plain value");
            return;
        }

        var removed = a.Values.Except(b.Values, StringComparer.Ordinal).ToList();
        var added = b.Values.Except(a.Values, StringComparer.Ordinal).ToList();
        if (removed.Count > 0)
        {
            findings.Add(sent ? OpenApiImpact.Breaks : OpenApiImpact.MayBreak, location, removed.Count == 1 ? "Value removed" : "Values removed", List(removed), null,
                sent ? "A client that sends it is refused" : "It no longer comes, and code that uses it stops compiling once the client is generated again");
        }

        if (added.Count > 0)
        {
            findings.Add(sent ? OpenApiImpact.Safe : OpenApiImpact.MayBreak, location, added.Count == 1 ? "New value" : "New values", null, List(added),
                sent ? "Clients don't have to change" : "Clients don't know it: a C# client from Kiota reads it as null, and others can throw");
        }
    }

    private static string List(IReadOnlyList<string> values) => string.Join(", ", values);

    private static void CompareFormat(OpenApiShape a, OpenApiShape b, bool sent, string location, OpenApiFindings findings)
    {
        var (from, to) = (a.Format ?? string.Empty, b.Format ?? string.Empty);
        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var (sizeA, sizeB) = (Array.IndexOf(s_integerSizes, from.ToLowerInvariant()), Array.IndexOf(s_integerSizes, to.ToLowerInvariant()));
        var (strictA, strictB) = (s_strictFormats.Contains(from), s_strictFormats.Contains(to));
        if (sizeA >= 0 && sizeB >= 0)
        {
            // The client's type is fixed: bigger numbers don't fit it, and the API refuses the ones that don't fit its own.
            var breaks = sent ? sizeB < sizeA : sizeB > sizeA;
            findings.Add(breaks ? OpenApiImpact.Breaks : OpenApiImpact.MayBreak, location, "Number size changed", from, to,
                breaks ? sent ? "Numbers that don't fit the new size are refused" : "Clients fail on a number that doesn't fit the old size"
                    : "The numbers still fit, but the type in the generated code changes");
        }
        else if (strictA || strictB)
        {
            var breaks = sent ? strictB : strictA;
            findings.Add(breaks ? OpenApiImpact.Breaks : OpenApiImpact.MayBreak, location, "Format changed", a.Describe(), b.Describe(),
                breaks ? sent ? "Text in the old format is refused" : "Clients can't read the new format into the old type"
                    : "The text still goes through, but the type in the generated code can change");
        }
        else if (s_numberFormats.Contains(from) || s_numberFormats.Contains(to))
        {
            findings.Add(OpenApiImpact.MayBreak, location, "Number format changed", a.Describe(), b.Describe(), "The type in the generated code can change");
        }
        else if (sent && to.Length > 0)
        {
            // email, uri, hostname: no type of their own, but the API may check them.
            findings.Add(OpenApiImpact.MayBreak, location, "Format changed", a.Describe(), b.Describe(), "The API may refuse text that isn't in the new format");
        }
    }

    private static void CompareLimits(OpenApiShape a, OpenApiShape b, string location, OpenApiFindings findings)
    {
        Limit("Minimum", Lowest(a), Lowest(b), lower: true);
        Limit("Maximum", Highest(a), Highest(b), lower: false);
        Limit("Minimum length", Of(a, p => p.MinLength, max: true), Of(b, p => p.MinLength, max: true), lower: true);
        Limit("Maximum length", Of(a, p => p.MaxLength, max: false), Of(b, p => p.MaxLength, max: false), lower: false);
        Limit("Minimum of items", Of(a, p => p.MinItems, max: true), Of(b, p => p.MinItems, max: true), lower: true);
        Limit("Maximum of items", Of(a, p => p.MaxItems, max: false), Of(b, p => p.MaxItems, max: false), lower: false);

        var (patternA, patternB) = (Patterns(a), Patterns(b));
        if (patternA != patternB)
        {
            var impact = patternB is null ? OpenApiImpact.Safe : patternA is null ? OpenApiImpact.Breaks : OpenApiImpact.MayBreak;
            findings.Add(impact, location, "Pattern changed", patternA, patternB,
                patternB is null ? "Clients don't have to change" : "Text that was accepted can be refused");
        }

        if (!a.Parts.Exists(p => p.UniqueItems == true) && b.Parts.Exists(p => p.UniqueItems == true))
        {
            findings.Add(OpenApiImpact.Breaks, location, "No repeated items", null, null, "A list with the same item twice is refused");
        }

        void Limit(string name, (decimal Value, bool Open)? from, (decimal Value, bool Open)? to, bool lower)
        {
            // A minimum length of 0 is no minimum.
            from = lower && from is { Value: 0, Open: false } && !name.EndsWith("um", StringComparison.Ordinal) ? null : from;
            to = lower && to is { Value: 0, Open: false } && !name.EndsWith("um", StringComparison.Ordinal) ? null : to;
            if (from == to)
            {
                return;
            }

            var tighter = to is { } t && (from is not { } f || (lower ? t.Value > f.Value : t.Value < f.Value) || (t.Value == f.Value && t.Open));
            findings.Add(tighter ? OpenApiImpact.Breaks : OpenApiImpact.Safe, location, $"{name} changed", Text(from), Text(to),
                tighter ? "Values that were accepted are refused" : "Everything that was accepted still is");
        }

        static string? Text((decimal Value, bool Open)? limit) =>
            limit is { } l ? l.Value.ToString(CultureInfo.InvariantCulture) + (l.Open ? " (not included)" : string.Empty) : null;

        static (decimal, bool)? Of(OpenApiShape shape, Func<IOpenApiSchema, int?> read, bool max)
        {
            var all = shape.Parts.Select(read).OfType<int>().ToList();
            return all.Count == 0 ? null : (max ? all.Max() : all.Min(), false);
        }

        static string? Patterns(OpenApiShape shape)
        {
            var all = shape.Parts.Select(p => p.Pattern).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
            return all.Count == 0 ? null : string.Join(" and ", all);
        }

        static (decimal, bool)? Lowest(OpenApiShape shape) => Limits(shape, p => p.Minimum, p => p.ExclusiveMinimum, 1).OrderByDescending(l => l.Value).ThenByDescending(l => l.Open).Cast<(decimal, bool)?>().FirstOrDefault();

        static (decimal, bool)? Highest(OpenApiShape shape) => Limits(shape, p => p.Maximum, p => p.ExclusiveMaximum, -1).OrderBy(l => l.Value).ThenByDescending(l => l.Open).Cast<(decimal, bool)?>().FirstOrDefault();

        static IEnumerable<(decimal Value, bool Open)> Limits(OpenApiShape shape, Func<IOpenApiSchema, string?> closed, Func<IOpenApiSchema, string?> open, int step)
        {
            foreach (var part in shape.Parts)
            {
                if (decimal.TryParse(closed(part), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                {
                    yield return (value, false);
                }

                if (decimal.TryParse(open(part), NumberStyles.Float, CultureInfo.InvariantCulture, out var edge))
                {
                    // For whole numbers "more than 0" and "1 or more" are the same.
                    yield return shape.Type == JsonSchemaType.Integer && edge == decimal.Truncate(edge) && Math.Abs(edge) < long.MaxValue ? (edge + step, false) : (edge, true);
                }
            }
        }
    }

    private void CompareProperties(OpenApiShape a, OpenApiShape b, bool sent, string location, OpenApiFindings findings, int depth)
    {
        // The client never sends what is read-only, and never receives what is write-only.
        bool Travels(IOpenApiSchema property) => sent ? !property.ReadOnly : !property.WriteOnly;
        var matched = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, before) in a.Properties.Where(p => Travels(p.Value)))
        {
            var at = $"{location}.{name}";
            var newName = b.Properties.ContainsKey(name) ? name
                : b.Properties.Keys.FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase) && !a.Properties.ContainsKey(n));
            if (newName is null || !Travels(b.Properties[newName]))
            {
                var why = newName is null ? string.Empty : sent ? "It is read-only now. " : "It is write-only now. ";
                findings.Add(OpenApiImpact.Breaks, at, sent ? "Property no longer accepted" : "Property no longer returned", OpenApiShape.Read(before).Describe(), null,
                    why + (sent ? "What clients send in it is lost or refused" : "Clients that use it get nothing") + ", and code that uses it stops compiling once the client is generated again");
                if (newName is not null)
                {
                    matched.Add(newName);
                }

                continue;
            }

            matched.Add(newName);
            var after = b.Properties[newName];
            if (newName != name)
            {
                findings.Add(OpenApiImpact.Breaks, at, "Capital letters changed", name, newName, "Many clients match names exactly, and then the value is lost");
            }

            var (requiredA, requiredB) = (a.Required.Contains(name), b.Required.Contains(newName));
            if (requiredA != requiredB)
            {
                var impact = requiredB == sent ? sent ? OpenApiImpact.Breaks : OpenApiImpact.MayBreak : OpenApiImpact.Safe;
                findings.Add(impact, at, requiredB ? sent ? "Now required" : "Always comes now" : sent ? "No longer required" : "Can now be missing",
                    requiredA ? "required" : "optional", requiredB ? "required" : "optional",
                    impact == OpenApiImpact.Safe ? "Clients don't have to change"
                        : sent ? "A client that leaves it out is refused" : "Code that counts on the value can fail");
            }

            if (sent && !requiredB)
            {
                CompareDefault(before, after, at, findings);
            }

            CompareDeprecated(before.Deprecated, after.Deprecated, at, findings);
            Compare(before, after, sent, at, findings, depth + 1);
        }

        foreach (var (name, added) in b.Properties.Where(p => Travels(p.Value) && !matched.Contains(p.Key)))
        {
            var required = sent && b.Required.Contains(name);
            findings.Add(required ? OpenApiImpact.Breaks : OpenApiImpact.Safe, $"{location}.{name}", required ? "New required property" : "New property", null, OpenApiShape.Read(added).Describe(),
                required ? "Clients don't send it, so they are refused" : sent ? "Clients can leave it out" : "Clients that don't know it ignore it");
        }
    }

    public static void CompareDefault(IOpenApiSchema? before, IOpenApiSchema? after, string location, OpenApiFindings findings)
    {
        var (from, to) = (DefaultOf(before), DefaultOf(after));
        if (from is not null && from != to)
        {
            findings.Add(OpenApiImpact.MayBreak, location, "Default changed", from, to, "A client that leaves it out gets a different result");
        }

        static string? DefaultOf(IOpenApiSchema? schema) =>
            OpenApiShape.Read(schema).Parts.Select(p => p.Default).LastOrDefault(d => d is not null) is { } value ? OpenApiShape.Json(value) : null;
    }

    public static void CompareDeprecated(bool before, bool after, string location, OpenApiFindings findings)
    {
        if (after && !before)
        {
            findings.Add(OpenApiImpact.MayBreak, location, "Deprecated", null, null,
                "It still works, but will go away. Generated code can mark it [Obsolete], which fails a build that treats warnings as errors");
        }
    }

    private void CompareMap(OpenApiShape a, OpenApiShape b, bool sent, string location, OpenApiFindings findings, int depth)
    {
        if (a.MapValues is not null && b.MapValues is not null)
        {
            Compare(a.MapValues, b.MapValues, sent, location + "[key]", findings, depth + 1);
        }
        else if (a.MapValues is not null || b.MapValues is not null)
        {
            findings.Add(OpenApiImpact.MayBreak, location, a.MapValues is null ? "Is a dictionary now" : "No longer a dictionary", a.Describe(), b.Describe(),
                "The type in the generated code changes");
        }
        else if (sent && a.AllowsOtherProperties && !b.AllowsOtherProperties)
        {
            findings.Add(OpenApiImpact.MayBreak, location, "Refuses unknown properties", null, null, "A client that sends anything else is refused");
        }
    }

    private void CompareChoices(OpenApiShape a, OpenApiShape b, IOpenApiSchema? before, IOpenApiSchema? after, bool sent, string location, OpenApiFindings findings, int depth)
    {
        // 3.1 writes "text or a number" as a list of types, and 3.0 as choices.
        if (a.Choices.Count == 0 != (b.Choices.Count == 0) && a.PlainTypes() is var plainA and not 0 && b.PlainTypes() is var plainB and not 0)
        {
            CompareType(a, plainA, b, plainB, sent, location, findings);
            return;
        }

        // A schema without choices is a choice of one: Book -> Book or Magazine only adds Magazine.
        var old = (a.Choices.Count > 0 ? a.Choices : before is null ? [] : [before]).ToList();
        var now = (b.Choices.Count > 0 ? b.Choices : after is null ? [] : [after]).ToList();
        var pairs = new List<(IOpenApiSchema Old, IOpenApiSchema New)>();
        Match((x, y) => x.Name is not null && x.Name == y.Name);
        Match((x, y) => x.Name is null && y.Name is null && x.Describe() == y.Describe());
        Match((x, y) => (x.Name is null || y.Name is null) && x.Type == y.Type && x.Type != 0);
        if (old.Count == 1 && now.Count == 1)
        {
            pairs.Add((old[0], now[0]));
            old.Clear();
            now.Clear();
        }

        foreach (var (x, y) in pairs)
        {
            Compare(x, y, sent, location, findings, depth + 1);
        }

        foreach (var gone in old)
        {
            findings.Add(sent ? OpenApiImpact.Breaks : OpenApiImpact.MayBreak, location, "Choice removed", OpenApiShape.Read(gone).Describe(), null,
                sent ? "A client that sends this kind is refused" : "It no longer comes, and code that uses it can stop compiling once the client is generated again");
        }

        foreach (var added in now)
        {
            findings.Add(sent ? OpenApiImpact.Safe : OpenApiImpact.MayBreak, location, "New choice", null, OpenApiShape.Read(added).Describe(),
                sent ? "Clients don't have to change" : "Clients don't know this kind and may not be able to read it");
        }

        if (a.Choices.Count == 0 != (b.Choices.Count == 0))
        {
            findings.Add(OpenApiImpact.MayBreak, location, b.Choices.Count > 0 ? "One of several kinds now" : "Only one kind now", a.Describe(), b.Describe(), "The type in the generated code changes");
        }

        if (a.Discriminator?.PropertyName is { Length: > 0 } from && b.Discriminator?.PropertyName is { Length: > 0 } to && from != to)
        {
            findings.Add(OpenApiImpact.Breaks, location, "Another property tells the kind", from, to, "Clients look at the old property and can't tell which kind it is");
        }

        void Match(Func<OpenApiShape, OpenApiShape, bool> same)
        {
            foreach (var x in old.ToList())
            {
                if (now.Find(y => same(OpenApiShape.Read(x), OpenApiShape.Read(y))) is { } y)
                {
                    pairs.Add((x, y));
                    old.Remove(x);
                    now.Remove(y);
                }
            }
        }
    }
}
