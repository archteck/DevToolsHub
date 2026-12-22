using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DevToolsHub.Toolbox.Core;

public enum FakeField
{
    Id,
    Uuid,
    FirstName,
    LastName,
    FullName,
    Email,
    Phone,
    Company,
    Street,
    City,
    PostalCode,
    Country,
    Date,
    DateTime,
    Number,
    Amount,
    Boolean,
    Iban,
    TaxNumber,
    Sentence,
    Words,
    Url,
}

public enum FakeLocale
{
    English,
    Portuguese,
}

public enum FakeFormat
{
    Json,
    Csv,
    SqlInsert,
    CSharp,
}

public enum LoremUnit
{
    Paragraphs,
    Sentences,
    Words,
}

/// <summary>Someone made up: the names and the email of one row or object go together.</summary>
internal sealed record FakePerson(string First, string Last);

/// <summary>A column of fake data: what it holds and its name in the output.</summary>
public sealed record FakeColumn(FakeField Field, string Name);

/// <summary>
/// Placeholder text and made-up test data (people, addresses, IBANs, tax numbers with valid check digits).
/// Every name, address and number is invented: nothing here is anybody's real data.
/// </summary>
public static class FakeData
{
    private static readonly string[] s_lorem =
    [
        "lorem", "ipsum", "dolor", "sit", "amet", "consectetur", "adipiscing", "elit", "sed", "do", "eiusmod", "tempor",
        "incididunt", "ut", "labore", "et", "dolore", "magna", "aliqua", "enim", "ad", "minim", "veniam", "quis", "nostrud",
        "exercitation", "ullamco", "laboris", "nisi", "aliquip", "ex", "ea", "commodo", "consequat", "duis", "aute", "irure",
        "in", "reprehenderit", "voluptate", "velit", "esse", "cillum", "eu", "fugiat", "nulla", "pariatur", "excepteur", "sint",
        "occaecat", "cupidatat", "non", "proident", "sunt", "culpa", "qui", "officia", "deserunt", "mollit", "anim", "id", "est",
        "laborum", "praesent", "viverra", "mauris", "vitae", "porta", "pellentesque", "habitant", "morbi", "tristique",
        "senectus", "netus", "fames", "turpis", "egestas", "integer", "feugiat", "scelerisque", "varius", "faucibus", "nunc",
    ];

    private static readonly Dictionary<FakeLocale, Names> s_names = new()
    {
        [FakeLocale.English] = new(
            ["James", "Olivia", "Liam", "Emma", "Noah", "Ava", "Oliver", "Sophia", "Elijah", "Isabella", "Lucas", "Mia", "Henry", "Amelia", "Jack", "Harper", "Leo", "Ella", "Grace", "Samuel"],
            ["Smith", "Johnson", "Brown", "Taylor", "Wilson", "Davies", "Evans", "Thomas", "Walker", "Wright", "Robinson", "Hughes", "Green", "Hall", "Wood", "Clarke", "Turner", "Hill", "Moore", "Cooper"],
            ["Maple Street", "Oak Avenue", "Pine Road", "Cedar Lane", "Elm Drive", "Harbour View", "Station Road", "Church Lane", "Mill Way", "King's Road"],
            ["Springfield", "Riverton", "Lakeside", "Fairview", "Brookfield", "Ashford", "Kingsbridge", "Westhaven", "Northwood", "Eastport"],
            ["United Kingdom", "Ireland", "United States", "Canada", "Australia", "New Zealand"],
            ["Acme", "Globex", "Initech", "Umbrella", "Hooli", "Vandelay", "Stark", "Wayne", "Wonka", "Tyrell"],
            ["Ltd", "Inc", "Group", "Labs", "Systems", "Industries"],
            "example.com"),
        [FakeLocale.Portuguese] = new(
            ["João", "Maria", "Tiago", "Ana", "Rodrigo", "Beatriz", "Francisco", "Inês", "Martim", "Leonor", "Santiago", "Matilde", "Duarte", "Carolina", "Gonçalo", "Mariana", "Afonso", "Sofia", "Tomás", "Rita"],
            ["Silva", "Santos", "Ferreira", "Pereira", "Oliveira", "Costa", "Rodrigues", "Martins", "Jesus", "Sousa", "Fernandes", "Gonçalves", "Gomes", "Lopes", "Marques", "Alves", "Almeida", "Ribeiro", "Pinto", "Carvalho"],
            ["Rua das Flores", "Avenida da Liberdade", "Rua Direita", "Travessa do Carmo", "Largo do Rossio", "Rua do Comércio", "Avenida Central", "Rua de São Bento", "Rua Nova", "Praça da República"],
            ["Vila Nova", "Ribeira Alta", "Monte Claro", "Vale Verde", "Porto Novo", "Serra Branca", "Santa Luzia", "Campo Belo", "Fonte Velha", "Quinta do Lago"],
            ["Portugal"],
            ["Exemplo", "Modelo", "Teste", "Fictícia", "Imaginária", "Demo", "Protótipo", "Ensaio", "Amostra", "Simulada"],
            ["Lda", "SA", "Unipessoal Lda", "& Filhos", "Soluções", "Serviços"],
            "example.com"),
    };

    public static string Lorem(LoremUnit unit, int count, bool startWithLorem, Random? random = null)
    {
        random ??= Random.Shared;
        count = Math.Clamp(count, 1, 10_000);
        var sb = new StringBuilder();
        switch (unit)
        {
            case LoremUnit.Words:
            {
                var words = string.Join(' ', Words(random, count, startWithLorem));
                sb.Append(char.ToUpperInvariant(words[0])).Append(words.AsSpan(1));
                break;
            }

            case LoremUnit.Sentences:
                for (var i = 0; i < count; i++)
                {
                    sb.Append(i > 0 ? " " : string.Empty).Append(Sentence(random, startWithLorem && i == 0));
                }

                break;
            default:
                for (var p = 0; p < count; p++)
                {
                    if (p > 0)
                    {
                        sb.Append("\n\n");
                    }

                    var sentences = random.Next(4, 8);
                    for (var i = 0; i < sentences; i++)
                    {
                        sb.Append(i > 0 ? " " : string.Empty).Append(Sentence(random, startWithLorem && p == 0 && i == 0));
                    }
                }

                break;
        }

        return sb.ToString();
    }

    private static List<string> Words(Random random, int count, bool startWithLorem)
    {
        var words = new List<string>(count);
        if (startWithLorem)
        {
            words.AddRange(s_lorem.Take(Math.Min(count, 5)));
        }

        while (words.Count < count)
        {
            words.Add(s_lorem[random.Next(s_lorem.Length)]);
        }

        return words;
    }

    private static string ShortText(Random random)
    {
        var text = string.Join(' ', Words(random, random.Next(2, 4), false));
        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    private static string Sentence(Random random, bool lorem)
    {
        var words = Words(random, random.Next(6, 15), lorem);
        if (words.Count > 8)
        {
            words[random.Next(3, words.Count - 3)] += ",";
        }

        var text = string.Join(' ', words);
        return char.ToUpperInvariant(text[0]) + text[1..] + ".";
    }

    /// <summary>The default column name of a field.</summary>
    public static string DefaultName(FakeField field) => field switch
    {
        FakeField.Id => "Id",
        FakeField.Uuid => "ExternalId",
        FakeField.FullName => "Name",
        FakeField.Street => "Address",
        FakeField.Date => "BirthDate",
        FakeField.DateTime => "CreatedAt",
        FakeField.Number => "Quantity",
        FakeField.Boolean => "IsActive",
        FakeField.TaxNumber => "TaxNumber",
        FakeField.Sentence => "Notes",
        FakeField.Words => "Title",
        _ => field.ToString(),
    };

    /// <summary>Rows of fake values, one dictionary per row, in column order.</summary>
    public static List<List<JsonNode?>> Rows(IReadOnlyList<FakeColumn> columns, int count, FakeLocale locale, Random? random = null)
    {
        random ??= Random.Shared;
        var rows = new List<List<JsonNode?>>();
        for (var r = 0; r < Math.Clamp(count, 1, 100_000); r++)
        {
            var person = NewPerson(locale, random);
            var row = new List<JsonNode?>();
            foreach (var column in columns)
            {
                row.Add(Value(column.Field, r, person, locale, random));
            }

            rows.Add(row);
        }

        return rows;
    }

    internal static FakePerson NewPerson(FakeLocale locale, Random random)
    {
        var names = s_names[locale];
        var first = names.First[random.Next(names.First.Length)];
        var last = names.Last[random.Next(names.Last.Length)];
        if (locale == FakeLocale.Portuguese && random.Next(2) == 0)
        {
            last = names.Last[random.Next(names.Last.Length)] + " " + last;
        }

        return new FakePerson(first, last);
    }

    /// <summary>One value; <paramref name="person"/> is whose names and email it is about.</summary>
    internal static JsonNode? Value(FakeField field, int index, FakePerson person, FakeLocale locale, Random random) =>
        Value(field, index, person.First, person.Last, locale, s_names[locale], random);

    private static JsonNode? Value(FakeField field, int index, string first, string last, FakeLocale locale, Names names, Random random) => field switch
    {
        FakeField.Id => index + 1,
        FakeField.Uuid => Guid.CreateVersion7().ToString(),
        FakeField.FirstName => first,
        FakeField.LastName => last,
        FakeField.FullName => first + " " + last,
        FakeField.Email => Ascii(first).ToLowerInvariant() + "." + Ascii(last.Split(' ')[^1]).ToLowerInvariant() + (random.Next(3) == 0 ? random.Next(1, 99).ToString(CultureInfo.InvariantCulture) : string.Empty) + "@" + names.Domain,
        FakeField.Phone => locale == FakeLocale.Portuguese
            ? "+351 9" + "1236"[random.Next(4)] + random.Next(0, 10) + " " + random.Next(100, 1000).ToString(CultureInfo.InvariantCulture) + " " + random.Next(100, 1000).ToString(CultureInfo.InvariantCulture)
            : "+44 7700 900" + random.Next(0, 1000).ToString("000", CultureInfo.InvariantCulture),
        FakeField.Company => names.Companies[random.Next(names.Companies.Length)] + " " + names.Suffixes[random.Next(names.Suffixes.Length)],
        FakeField.Street => locale == FakeLocale.Portuguese
            ? names.Streets[random.Next(names.Streets.Length)] + ", " + random.Next(1, 250).ToString(CultureInfo.InvariantCulture)
            : random.Next(1, 250).ToString(CultureInfo.InvariantCulture) + " " + names.Streets[random.Next(names.Streets.Length)],
        FakeField.City => names.Cities[random.Next(names.Cities.Length)],
        FakeField.PostalCode => locale == FakeLocale.Portuguese
            ? random.Next(1000, 9999).ToString(CultureInfo.InvariantCulture) + "-" + random.Next(0, 999).ToString("000", CultureInfo.InvariantCulture)
            : ((char)('A' + random.Next(26))).ToString() + (char)('A' + random.Next(26)) + random.Next(1, 20).ToString(CultureInfo.InvariantCulture) + " " + random.Next(1, 9).ToString(CultureInfo.InvariantCulture) + (char)('A' + random.Next(26)) + (char)('A' + random.Next(26)),
        FakeField.Country => names.Countries[random.Next(names.Countries.Length)],
        FakeField.Date => new DateOnly(1950, 1, 1).AddDays(random.Next(0, 365 * 55)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        FakeField.DateTime => new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(random.NextInt64(0, 7L * 365 * 24 * 3600)).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
        FakeField.Number => random.Next(0, 1000),
        FakeField.Amount => Math.Round((decimal)random.NextDouble() * 1000m, 2),
        FakeField.Boolean => random.Next(4) != 0,
        FakeField.Iban => Iban(random, locale),
        FakeField.TaxNumber => locale == FakeLocale.Portuguese ? Nif(random) : "QQ" + random.Next(100000, 999999).ToString(CultureInfo.InvariantCulture) + "C",
        FakeField.Sentence => Sentence(random, false),
        FakeField.Words => ShortText(random),
        FakeField.Url => "https://" + names.Domain + "/" + s_lorem[random.Next(s_lorem.Length)] + "/" + random.Next(1, 10_000).ToString(CultureInfo.InvariantCulture),
        _ => null,
    };

    private static string Ascii(string text)
    {
        var normalized = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in normalized)
        {
            if (c < 128 && char.IsLetter(c))
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    /// <summary>A Portuguese tax number (NIF) with a valid check digit, starting with 2 (people) or 5 (companies).</summary>
    public static string Nif(Random random)
    {
        var digits = new int[9];
        digits[0] = random.Next(2) == 0 ? 2 : 5;
        for (var i = 1; i < 8; i++)
        {
            digits[i] = random.Next(10);
        }

        var sum = 0;
        for (var i = 0; i < 8; i++)
        {
            sum += digits[i] * (9 - i);
        }

        var check = 11 - (sum % 11);
        digits[8] = check >= 10 ? 0 : check;
        return string.Concat(digits);
    }

    public static bool IsValidNif(string nif)
    {
        if (nif.Length != 9 || !nif.All(char.IsAsciiDigit))
        {
            return false;
        }

        var sum = 0;
        for (var i = 0; i < 8; i++)
        {
            sum += (nif[i] - '0') * (9 - i);
        }

        var check = 11 - (sum % 11);
        return (check >= 10 ? 0 : check) == nif[8] - '0';
    }

    /// <summary>An IBAN with valid check digits (PT50 for Portugal, GB for English).</summary>
    public static string Iban(Random random, FakeLocale locale)
    {
        string country;
        string bban;
        if (locale == FakeLocale.Portuguese)
        {
            country = "PT";
            var account = new StringBuilder();
            for (var i = 0; i < 19; i++)
            {
                account.Append(random.Next(10));
            }

            // The Portuguese BBAN (NIB) ends with its own two check digits: 98 - (number * 100 mod 97).
            var nib = account.ToString();
            var nibCheck = 98 - (int)Mod97(nib + "00");
            bban = nib + nibCheck.ToString("00", CultureInfo.InvariantCulture);
        }
        else
        {
            country = "GB";
            bban = "TEST" + random.Next(100000, 999999).ToString(CultureInfo.InvariantCulture) + random.Next(10000000, 99999999).ToString(CultureInfo.InvariantCulture);
        }

        var check = 98 - (int)Mod97(Numeric(bban + country + "00"));
        var iban = country + check.ToString("00", CultureInfo.InvariantCulture) + bban;
        return string.Join(' ', iban.Chunk(4).Select(c => new string(c)));
    }

    public static bool IsValidIban(string iban)
    {
        var compact = iban.Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        return compact.Length > 4 && Mod97(Numeric(compact[4..] + compact[..4])) == 1;
    }

    private static string Numeric(string text)
    {
        var sb = new StringBuilder();
        foreach (var c in text)
        {
            sb.Append(char.IsAsciiLetter(c) ? (c - 'A' + 10).ToString(CultureInfo.InvariantCulture) : c.ToString());
        }

        return sb.ToString();
    }

    private static long Mod97(string digits)
    {
        long remainder = 0;
        foreach (var c in digits)
        {
            remainder = ((remainder * 10) + (c - '0')) % 97;
        }

        return remainder;
    }

    public static string Format(IReadOnlyList<FakeColumn> columns, List<List<JsonNode?>> rows, FakeFormat format, string table = "People")
    {
        var sb = new StringBuilder();
        switch (format)
        {
            case FakeFormat.Csv:
                sb.AppendLine(string.Join(',', columns.Select(c => Csv(c.Name))));
                foreach (var row in rows)
                {
                    sb.AppendLine(string.Join(',', row.Select(v => Csv(Plain(v)))));
                }

                break;
            case FakeFormat.SqlInsert:
            {
                var name = string.IsNullOrWhiteSpace(table) ? "People" : table.Trim();
                var quoted = name.Contains('[', StringComparison.Ordinal) || name.Contains('.', StringComparison.Ordinal) ? name : "[" + name + "]";
                var columnList = string.Join(", ", columns.Select(c => "[" + c.Name + "]"));

                // SQL Server takes at most 1000 rows per VALUES list.
                foreach (var chunk in rows.Chunk(1000))
                {
                    sb.Append("INSERT INTO ").Append(quoted).Append(" (").Append(columnList).AppendLine(") VALUES");
                    for (var r = 0; r < chunk.Length; r++)
                    {
                        sb.Append("    (").Append(string.Join(", ", chunk[r].Select(Sql))).Append(')').AppendLine(r == chunk.Length - 1 ? ";" : ",");
                    }
                }

                break;
            }

            case FakeFormat.CSharp:
            {
                var type = string.IsNullOrWhiteSpace(table) ? "Person" : SqlTableToCSharp.ClassName(table.Trim(), singular: true);
                sb.Append("var items = new List<").Append(type).AppendLine(">").AppendLine("{");
                foreach (var row in rows)
                {
                    sb.Append("    new() { ");
                    sb.Append(string.Join(", ", columns.Select((c, i) => SqlTableToCSharp.Pascal(c.Name) + " = " + CSharpLiteral(columns[i].Field, row[i]))));
                    sb.AppendLine(" },");
                }

                sb.AppendLine("};");
                break;
            }

            default:
            {
                var array = new JsonArray();
                foreach (var row in rows)
                {
                    var obj = new JsonObject();
                    for (var i = 0; i < columns.Count; i++)
                    {
                        obj[UniqueKey(obj, columns[i].Name)] = row[i]?.DeepClone();
                    }

                    array.Add(obj);
                }

                sb.Append(array.ToJsonString(new JsonSerializerOptions(JsonPath.Compact) { WriteIndented = true }));
                break;
            }
        }

        return sb.ToString();
    }

    private static string UniqueKey(JsonObject obj, string name)
    {
        var key = name;
        for (var n = 2; obj.ContainsKey(key); n++)
        {
            key = name + n.ToString(CultureInfo.InvariantCulture);
        }

        return key;
    }

    private static string Plain(JsonNode? value) => value switch
    {
        null => string.Empty,
        JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
        _ => value.ToJsonString(),
    };

    private static string Csv(string text) =>
        text.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : text;

    private static string Sql(JsonNode? value) => value switch
    {
        null => "NULL",
        JsonValue v when v.GetValueKind() == JsonValueKind.String => "N'" + v.GetValue<string>().Replace("'", "''", StringComparison.Ordinal) + "'",
        JsonValue v when v.GetValueKind() == JsonValueKind.True => "1",
        JsonValue v when v.GetValueKind() == JsonValueKind.False => "0",
        _ => value.ToJsonString(),
    };

    private static string CSharpLiteral(FakeField field, JsonNode? value)
    {
        var text = Plain(value);
        return field switch
        {
            FakeField.Id or FakeField.Number => text,
            FakeField.Amount => text + "m",
            FakeField.Boolean => text,
            FakeField.Uuid => "Guid.Parse(\"" + text + "\")",
            FakeField.Date => "new DateOnly(" + text.Replace("-0", "-", StringComparison.Ordinal).Replace('-', ',').Replace(",", ", ", StringComparison.Ordinal) + ")",
            FakeField.DateTime => "DateTime.Parse(\"" + text + "\", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal)",
            _ => "\"" + StringEscaper.Escape(EscapeLanguage.CSharp, text).Text + "\"",
        };
    }

    private sealed record Names(string[] First, string[] Last, string[] Streets, string[] Cities, string[] Countries, string[] Companies, string[] Suffixes, string Domain);
}
