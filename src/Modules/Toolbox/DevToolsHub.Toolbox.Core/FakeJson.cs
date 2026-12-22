using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DevToolsHub.Toolbox.Core;

public enum FakeRuleKind
{
    /// <summary>Made-up data of a kind: a name, a date, an IBAN...</summary>
    Field,

    /// <summary>One of the values the sample has.</summary>
    Sample,

    /// <summary>The sample's value with other digits and letters: ORD-0042 becomes ORD-7315.</summary>
    Pattern,

    /// <summary>The property isn't written.</summary>
    Omit,
}

/// <summary>What goes in a property.</summary>
public readonly record struct FakeRule(FakeRuleKind Kind, FakeField Field = default);

public enum FakeShape
{
    Value,
    Group,
    List,
}

/// <summary>A property of the sample (or the item of a list), with what to put in it.</summary>
public sealed class FakeJsonNode
{
    /// <summary>The property's name; empty for the root and for the items of a list.</summary>
    public required string Name { get; init; }

    /// <summary>Where it is: <c>customer.address.city</c>, <c>orders[].sku</c>.</summary>
    public required string Path { get; init; }

    public required FakeShape Shape { get; init; }

    public FakeJsonNode? Parent { get; init; }

    /// <summary>The properties of an object, or the one node that every item of a list follows.</summary>
    public List<FakeJsonNode> Children { get; } = [];

    /// <summary>The values the sample has here, without nulls (for <see cref="FakeShape.Value"/>).</summary>
    public IReadOnlyList<JsonNode> Samples { get; init; } = [];

    public FakeRule Rule { get; set; }

    /// <summary>How many items a list gets.</summary>
    public int Count { get; set; }

    /// <summary>The item of a list; null when the sample's lists are all empty.</summary>
    public FakeJsonNode? Item => Shape == FakeShape.List && Children.Count > 0 ? Children[0] : null;
}

/// <summary>
/// Test data in the shape of a sample JSON: an object or a list, with objects and lists inside. What each property
/// holds is guessed from its name and value, and can be changed.
/// </summary>
public static class FakeJson
{
    /// <summary>The most values one result can have.</summary>
    public const int MaxValues = 200_000;

    private static readonly JsonDocumentOptions s_read = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static readonly JsonSerializerOptions s_write = new(JsonPath.Compact) { WriteIndented = true };

    private static readonly string[] s_dateFormats =
    [
        "yyyy-MM-dd", "yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'",
        "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.fff", "yyyy-MM-dd'T'HH:mm:ss.fffffff", "yyyy-MM-dd'T'HH:mm",
        "yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss.fffzzz", "yyyy-MM-dd'T'HH:mm:ss.fffffffzzz",
        "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy/MM/dd",
        "dd/MM/yyyy", "dd/MM/yyyy HH:mm", "dd/MM/yyyy HH:mm:ss", "dd-MM-yyyy", "dd-MM-yyyy HH:mm", "dd-MM-yyyy HH:mm:ss", "dd.MM.yyyy",
        "MM/dd/yyyy", "MM/dd/yyyy HH:mm:ss", "HH:mm", "HH:mm:ss",
    ];

    private static readonly HashSet<string> s_people =
    [
        "person", "people", "customer", "client", "user", "author", "employee", "contact", "owner", "member", "patient", "student", "teacher", "manager",
        "seller", "buyer", "recipient", "sender", "driver", "guest", "child", "parent", "profile", "beneficiary",
        "pessoa", "cliente", "utilizador", "autor", "funcionario", "colaborador", "contacto", "titular", "membro", "paciente", "aluno", "professor",
        "vendedor", "comprador", "destinatario", "remetente", "condutor", "filho", "beneficiario",
    ];

    private static readonly HashSet<string> s_companies =
        ["company", "supplier", "vendor", "organization", "organisation", "employer", "publisher", "empresa", "fornecedor", "organizacao", "entidade", "editora"];

    /// <summary>Reads a sample and guesses what each property holds.</summary>
    public static (FakeJsonNode? Root, string? Error) Analyze(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return (null, null);
        }

        try
        {
            var node = JsonNode.Parse(json, documentOptions: s_read);
            if (node is not (JsonObject or JsonArray))
            {
                return (null, "The sample has to be a JSON object or a list.");
            }

            var root = Build(string.Empty, string.Empty, null, [node]);
            return root is { Shape: FakeShape.List, Item: null }
                ? (null, "The list is empty: it needs at least one item to copy the shape of.")
                : (root, null);
        }
        catch (JsonException)
        {
            return (null, JsonTool.Format(json).Error ?? "The JSON isn't valid.");
        }
        catch (ArgumentException)
        {
            return (null, "An object in the sample has the same property twice.");
        }
    }

    /// <summary>All the values seen at one place of the sample (every item of a list counts) make one node.</summary>
    private static FakeJsonNode Build(string name, string path, FakeJsonNode? parent, List<JsonNode?> values)
    {
        var known = values.OfType<JsonNode>().ToList();
        switch (known.FirstOrDefault())
        {
            case JsonObject:
            {
                var node = new FakeJsonNode { Name = name, Path = path, Parent = parent, Shape = FakeShape.Group };
                var byName = new Dictionary<string, List<JsonNode?>>(StringComparer.Ordinal);
                var names = new List<string>();
                foreach (var (key, value) in known.OfType<JsonObject>().SelectMany(o => o))
                {
                    if (!byName.TryGetValue(key, out var list))
                    {
                        byName[key] = list = [];
                        names.Add(key);
                    }

                    list.Add(value);
                }

                foreach (var key in names)
                {
                    node.Children.Add(Build(key, path.Length == 0 ? key : path + "." + key, node, byName[key]));
                }

                // After all the names are known: what "name" is depends on the ones next to it.
                foreach (var child in node.Children.Where(c => c.Shape == FakeShape.Value))
                {
                    child.Rule = Guess(child);
                }

                return node;
            }

            case JsonArray:
            {
                var arrays = known.OfType<JsonArray>().ToList();
                var node = new FakeJsonNode { Name = name, Path = path, Parent = parent, Shape = FakeShape.List, Count = arrays.Max(a => a.Count) };
                var items = arrays.SelectMany(a => a).ToList();
                if (items.Count > 0)
                {
                    var item = Build(string.Empty, path + "[]", node, items);
                    if (item.Shape == FakeShape.Value)
                    {
                        item.Rule = Guess(item);
                    }

                    node.Children.Add(item);
                }

                return node;
            }

            default:
                return new FakeJsonNode
                {
                    Name = name,
                    Path = path,
                    Parent = parent,
                    Shape = FakeShape.Value,
                    Samples = [.. known.OfType<JsonValue>().DistinctBy(v => v.ToJsonString()).Take(100)],
                };
        }
    }

    /// <summary>Gives <paramref name="root"/> the rules and list sizes of <paramref name="old"/>, where they have the same properties.</summary>
    public static void CopyChoices(FakeJsonNode old, FakeJsonNode root)
    {
        ArgumentNullException.ThrowIfNull(old);
        ArgumentNullException.ThrowIfNull(root);
        if (old.Shape != root.Shape)
        {
            return;
        }

        root.Rule = old.Rule;
        root.Count = old.Count;
        foreach (var child in root.Children)
        {
            if (old.Children.Find(c => c.Name == child.Name) is { } same)
            {
                CopyChoices(same, child);
            }
        }
    }

    /// <summary>How many values a result would have.</summary>
    public static long CountValues(FakeJsonNode root, int count) => Math.Max(1, count) * Size(root.Item is { } item ? item : root);

    private static long Size(FakeJsonNode node)
    {
        var inside = node.Shape switch
        {
            FakeShape.Group => node.Children.Sum(Size),
            FakeShape.List => node.Item is { } item ? node.Count * Size(item) : 0,
            _ => 0,
        };
        return Math.Min(1 + inside, int.MaxValue); // Lists in lists in lists: enough to know it is too many.
    }

    /// <summary>
    /// Makes data in the shape of <paramref name="root"/>: one object, or a list of <paramref name="count"/> when it isn't null.
    /// </summary>
    public static TextResult Generate(FakeJsonNode root, int? count, FakeLocale locale, Random? random = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        var total = CountValues(root, count ?? 1);
        if (total > MaxValues)
        {
            return TextResult.Fail($"That makes more than {MaxValues:N0} values. Ask for fewer objects, or fewer items in the lists inside.");
        }

        // A sample that is a list says what its items are like; the count says how many of them.
        var template = root.Item is { } item ? item : root;
        var maker = new Maker(locale, random ?? Random.Shared);
        JsonNode? result;
        if (count is { } n)
        {
            var array = new JsonArray();
            for (var i = 0; i < n; i++)
            {
                array.Add(maker.Make(template, null));
            }

            result = array;
        }
        else
        {
            result = maker.Make(template, null);
        }

        return new(result?.ToJsonString(s_write) ?? "null");
    }

    private sealed class Maker(FakeLocale locale, Random random)
    {
        private readonly Dictionary<FakeJsonNode, int> _ids = [];

        /// <param name="node">What to make.</param>
        /// <param name="owner">The person the object around it is about, if it is about one.</param>
        public JsonNode? Make(FakeJsonNode node, FakePerson? owner)
        {
            switch (node.Shape)
            {
                case FakeShape.Group:
                {
                    // customer.contact.email belongs to customer.name; order.customer and order.seller are two people.
                    var person = owner ?? FakeData.NewPerson(locale, random);
                    var isPerson = node.Children.Exists(c => c is { Shape: FakeShape.Value, Rule: { Kind: FakeRuleKind.Field, Field: FakeField.FirstName or FakeField.LastName or FakeField.FullName } });
                    var obj = new JsonObject();
                    foreach (var child in node.Children)
                    {
                        if (child.Shape == FakeShape.Value)
                        {
                            if (child.Rule.Kind != FakeRuleKind.Omit)
                            {
                                obj[child.Name] = Value(child, person);
                            }
                        }
                        else
                        {
                            obj[child.Name] = Make(child, isPerson && child.Shape == FakeShape.Group ? person : null);
                        }
                    }

                    return obj;
                }

                case FakeShape.List:
                {
                    var array = new JsonArray();
                    for (var i = 0; node.Item is { } item && i < node.Count; i++)
                    {
                        if (item.Shape == FakeShape.Value && item.Rule.Kind == FakeRuleKind.Omit)
                        {
                            break;
                        }

                        array.Add(Make(item, null));
                    }

                    return array;
                }

                default:
                    return Value(node, owner ?? FakeData.NewPerson(locale, random));
            }
        }

        private JsonNode? Value(FakeJsonNode node, FakePerson person)
        {
            var sample = node.Samples.Count > 0 ? node.Samples[random.Next(node.Samples.Count)] : null;
            switch (node.Rule.Kind)
            {
                case FakeRuleKind.Sample:
                    return sample?.DeepClone();
                case FakeRuleKind.Pattern:
                    return sample is null ? null
                        : sample.GetValueKind() == JsonValueKind.String ? LikeText(sample.GetValue<string>())
                        : sample.GetValueKind() == JsonValueKind.Number ? LikeNumber(sample, null)
                        : random.Next(2) == 0;
            }

            var field = node.Rule.Field;
            if (field is FakeField.Number or FakeField.Amount && sample?.GetValueKind() == JsonValueKind.Number)
            {
                return LikeNumber(sample, field);
            }

            var index = 0;
            if (field == FakeField.Id)
            {
                index = _ids.GetValueOrDefault(node);
                _ids[node] = index + 1;
            }

            return LikeSample(FakeData.Value(field, index, person, locale, random), sample, field);
        }

        /// <summary>Keeps a value the type of the sample's, and a date in its format: "12.50" stays text, 1766224800 stays a number.</summary>
        private static JsonNode? LikeSample(JsonNode? value, JsonNode? sample, FakeField field)
        {
            if (value is null || sample is null)
            {
                return value;
            }

            var kind = sample.GetValueKind();
            var isText = value.GetValueKind() == JsonValueKind.String;
            if (field is FakeField.Date or FakeField.DateTime)
            {
                var date = DateTimeOffset.Parse(value.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
                if (kind == JsonValueKind.Number)
                {
                    return IsMilliseconds(sample) ? date.ToUnixTimeMilliseconds() : date.ToUnixTimeSeconds();
                }

                return kind == JsonValueKind.String && DateFormat(sample.GetValue<string>()) is { } format ? date.ToString(format, CultureInfo.InvariantCulture) : value;
            }

            return kind switch
            {
                JsonValueKind.String when !isText => value.ToJsonString(),
                JsonValueKind.Number when isText && value.GetValue<string>() is var digits && digits[0] != '0'
                                          && long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var number) => number,
                _ => value,
            };
        }

        /// <summary>A number as big as the sample's, with as many decimals: 34 gives 10 to 99, 12.50 gives 10.00 to 99.99.</summary>
        private JsonNode LikeNumber(JsonNode sample, FakeField? field)
        {
            var text = sample.ToJsonString();
            var negative = text.StartsWith('-');
            var parts = text.TrimStart('-').Split('.');
            if (text.Contains('e', StringComparison.OrdinalIgnoreCase) || parts[0].Length > 15)
            {
                return sample.DeepClone();
            }

            var decimals = parts.Length > 1 ? parts[1].Length : 0;
            decimals = field switch
            {
                FakeField.Amount => Math.Clamp(decimals, 2, 8), // 12.5 in JSON is 12.50.
                FakeField.Number => 0,
                _ => Math.Min(decimals, 8),
            };
            var low = parts[0] == "0" ? 0 : (long)Math.Pow(10, parts[0].Length - 1);
            var high = parts[0] == "0" ? (decimals > 0 ? 1 : 10) : low * 10;
            var number = (decimal)random.NextInt64(low, high);
            if (decimals > 0)
            {
                var scale = (long)Math.Pow(10, decimals);
                number += (decimal)random.NextInt64(0, scale) / scale;
            }

            number = negative ? -number : number;
            return decimals == 0 ? (long)number : number;
        }

        private string LikeText(string sample)
        {
            // The letters before the first digit are a prefix (ORD-, SKU) and stay.
            var firstDigit = sample.AsSpan().IndexOfAnyInRange('0', '9');
            var hex = sample.Length >= 8 && sample.All(char.IsAsciiHexDigit);
            var letters = hex ? 6 : 26;
            var sb = new StringBuilder(sample.Length);
            for (var i = 0; i < sample.Length; i++)
            {
                var c = sample[i];
                sb.Append(c switch
                {
                    >= '1' and <= '9' when i == firstDigit => (char)('1' + random.Next(9)),
                    >= '0' and <= '9' => (char)('0' + random.Next(10)),
                    >= 'A' and <= 'Z' when hex || i > firstDigit => (char)('A' + random.Next(letters)),
                    >= 'a' and <= 'z' when hex || i > firstDigit => (char)('a' + random.Next(letters)),
                    _ => c,
                });
            }

            return sb.ToString();
        }
    }

    private static bool IsMilliseconds(JsonNode number) => number.AsValue().TryGetValue<long>(out var n) && Math.Abs(n) > 100_000_000_000;

    private static string? DateFormat(string text)
    {
        foreach (var format in s_dateFormats)
        {
            if (DateTimeOffset.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _))
            {
                return format;
            }
        }

        return null;
    }

    /// <summary>What a property holds, by its value where that is clear, then by its name (English or Portuguese), then its type.</summary>
    private static FakeRule Guess(FakeJsonNode node)
    {
        var sample = node.Samples.Count > 0 ? node.Samples[0] : null;
        var kind = sample?.GetValueKind() ?? JsonValueKind.Null;
        var text = kind == JsonValueKind.String ? sample!.GetValue<string>() : null;
        var words = NameWords(node.Name.Length > 0 ? node.Name : node.Parent?.Name ?? string.Empty);
        if (kind is JsonValueKind.True or JsonValueKind.False)
        {
            return Of(FakeField.Boolean);
        }

        if (text is not null && ByValue(text, words) is { } byValue)
        {
            return byValue;
        }

        if (ByName(node, words, kind, text) is { } byName)
        {
            return byName;
        }

        if (kind == JsonValueKind.Number)
        {
            return Of(sample!.ToJsonString().Contains('.', StringComparison.Ordinal) ? FakeField.Amount : FakeField.Number);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return new(FakeRuleKind.Sample);
        }

        if (!text.Contains(' ', StringComparison.Ordinal))
        {
            // Codes change; one word (Paid, EUR, pt) is most likely one of a fixed set.
            return new(text.Any(char.IsAsciiDigit) ? FakeRuleKind.Pattern : FakeRuleKind.Sample);
        }

        return Of(text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 5 ? FakeField.Sentence : FakeField.Words);
    }

    private static FakeRule Of(FakeField field) => new(FakeRuleKind.Field, field);

    private static FakeRule? ByValue(string text, HashSet<string> words)
    {
        if (Guid.TryParse(text, out _))
        {
            return Of(FakeField.Uuid);
        }

        if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return Of(FakeField.Url);
        }

        var at = text.IndexOf('@', StringComparison.Ordinal);
        if (at > 0 && text.IndexOf('.', at) > 0 && !text.Contains(' ', StringComparison.Ordinal))
        {
            return Of(FakeField.Email);
        }

        if (DateFormat(text) is not null)
        {
            return Of(words.Overlaps(["birth", "birthday", "birthdate", "dob", "born", "nascimento", "nasc"]) ? FakeField.Date : FakeField.DateTime);
        }

        return text.Length >= 15 && char.IsAsciiLetterUpper(text[0]) && FakeData.IsValidIban(text) ? Of(FakeField.Iban) : null;
    }

    private static FakeRule? ByName(FakeJsonNode node, HashSet<string> words, JsonValueKind kind, string? text)
    {
        var name = string.Concat(words);
        bool Has(params string[] any) => words.Overlaps(any);

        if (kind == JsonValueKind.Number)
        {
            return name == "id" ? Of(FakeField.Id)
                : Has("nif", "nipc", "vat", "contribuinte") && Digits(node) == 9 ? Of(FakeField.TaxNumber)
                : Has("phone", "mobile", "telefone", "telemovel") ? new(FakeRuleKind.Pattern)
                : (Has("at", "date", "time", "timestamp", "data", "created", "updated") && Digits(node) is 10 or 13) ? Of(FakeField.DateTime)
                : Has("price", "amount", "total", "subtotal", "cost", "balance", "salary", "preco", "valor", "custo", "saldo", "salario", "montante")
                  && node.Samples.Any(s => s.ToJsonString().Contains('.', StringComparison.Ordinal)) ? Of(FakeField.Amount)
                : null;
        }

        // From here on: text, or a property that is always null in the sample.
        if (Has("email", "mail"))
        {
            return Of(FakeField.Email);
        }

        if (name is "id")
        {
            return text is null || text.All(char.IsAsciiDigit) ? Of(FakeField.Id) : null;
        }

        if (name is "firstname" or "givenname" or "forename" or "primeironome" or "nomeproprio")
        {
            return Of(FakeField.FirstName);
        }

        if (name is "lastname" or "surname" or "familyname" or "apelido" or "ultimonome" or "sobrenome")
        {
            return Of(FakeField.LastName);
        }

        if (Has("phone", "telephone", "mobile", "cellphone", "phonenumber", "telefone", "telemovel", "tlm", "tel"))
        {
            return Of(FakeField.Phone);
        }

        if (Has("iban"))
        {
            return Of(FakeField.Iban);
        }

        if (Has("nif", "nipc", "vat") || name is "taxnumber" or "taxid" or "contribuinte" or "numerocontribuinte")
        {
            return Of(FakeField.TaxNumber);
        }

        if (Has("zip", "postcode", "zipcode") || name is "postalcode" or "codigopostal" or "codpostal" or "cp")
        {
            return Of(FakeField.PostalCode);
        }

        if (Has("city", "town", "cidade", "localidade", "concelho"))
        {
            return Of(FakeField.City);
        }

        if (Has("country", "pais"))
        {
            return text is { Length: <= 3 } ? new(FakeRuleKind.Sample) : Of(FakeField.Country); // PT stays a code.
        }

        if (Has("street", "address", "address1", "morada", "rua", "endereco") && !Has("ip", "mac"))
        {
            return Of(FakeField.Street);
        }

        if (Has("company", "employer", "empresa"))
        {
            return Of(FakeField.Company);
        }

        if (Has("birth", "birthday", "birthdate", "dob", "nascimento") && text is null)
        {
            return Of(FakeField.Date);
        }

        if (text is null && (words.Overlaps(["date", "data", "timestamp"]) || node.Name.EndsWith("At", StringComparison.Ordinal)))
        {
            return Of(FakeField.DateTime);
        }

        if (name is "fullname" or "nomecompleto" || (Has("name", "nome") && IsAbout(s_people, words) && text?.Contains(' ', StringComparison.Ordinal) != false))
        {
            return Of(FakeField.FullName);
        }

        if (name is "name" or "nome" or "displayname")
        {
            return NameOf(node);
        }

        if (Has("description", "notes", "note", "comment", "comments", "remarks", "descricao", "notas", "observacoes", "comentario")
            && text?.Any(char.IsWhiteSpace) != false)
        {
            return Of(FakeField.Sentence);
        }

        // "author": "Jane Doe"
        return text is not null && text.Split(' ').Length is 2 or 3 && IsAbout(s_people, words) ? Of(FakeField.FullName) : null;
    }

    /// <summary>"name" is a person's, a company's or a thing's: the object it is in and the properties next to it tell.</summary>
    private static FakeRule NameOf(FakeJsonNode node)
    {
        var owner = node.Parent;
        while (owner is { Name.Length: 0, Parent: not null })
        {
            owner = owner.Parent;
        }

        var ownerWords = NameWords(owner?.Name ?? string.Empty);
        if (IsAbout(s_companies, ownerWords))
        {
            return Of(FakeField.Company);
        }

        var isPerson = IsAbout(s_people, ownerWords)
                       || node.Parent?.Children.Exists(c => NameWords(c.Name).Overlaps(
                           ["email", "mail", "phone", "mobile", "birth", "birthdate", "birthday", "age", "gender", "nif", "telefone", "telemovel", "nascimento", "idade"])) == true;
        return Of(isPerson ? FakeField.FullName : FakeField.Words);
    }

    /// <summary>Is one of the words in the set, also as a plural (customers, companies)?</summary>
    private static bool IsAbout(HashSet<string> set, HashSet<string> words) => words.Any(w =>
        set.Contains(w)
        || (w.EndsWith('s') && set.Contains(w[..^1]))
        || (w.EndsWith("es", StringComparison.Ordinal) && set.Contains(w[..^2]))
        || (w.EndsWith("ies", StringComparison.Ordinal) && set.Contains(w[..^3] + "y")));

    private static int Digits(FakeJsonNode node) => node.Samples.Count == 0 ? 0 : node.Samples[0].ToJsonString().Length;

    /// <summary>The words of a property name, lower case and without accents: "moradaFiscal" → morada, fiscal.</summary>
    private static HashSet<string> NameWords(string name)
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        var word = new StringBuilder();
        var plain = name.Normalize(NormalizationForm.FormD);
        for (var i = 0; i < plain.Length; i++)
        {
            var c = plain[i];
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            var startsWord = char.IsUpper(c) && i > 0 && (!char.IsUpper(plain[i - 1]) || (i + 1 < plain.Length && char.IsLower(plain[i + 1])));
            if (startsWord || !char.IsLetterOrDigit(c))
            {
                End();
            }

            if (char.IsLetterOrDigit(c))
            {
                word.Append(char.ToLowerInvariant(c));
            }
        }

        End();
        return words;

        void End()
        {
            if (word.Length > 0)
            {
                words.Add(word.ToString());
                word.Clear();
            }
        }
    }
}
