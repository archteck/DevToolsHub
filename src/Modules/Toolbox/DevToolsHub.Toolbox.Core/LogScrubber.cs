using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DevToolsHub.Toolbox.Core;

/// <summary>What a value that was replaced was, to say how many of each there were.</summary>
public enum PrivateKind
{
    None,
    Secret,
    Email,
    IpAddress,
    Id,
    Person,
    Machine,
    Number,
    QueryValue,
    Word,
}

/// <summary>What was replaced in one event or in many: each different value counts once.</summary>
public sealed class ScrubReport
{
    private readonly Dictionary<PrivateKind, HashSet<string>> _found = [];

    public bool IsEmpty => _found.Count == 0;

    internal void Add(PrivateKind kind, string fake)
    {
        if (!_found.TryGetValue(kind, out var fakes))
        {
            _found[kind] = fakes = new(StringComparer.Ordinal);
        }

        fakes.Add(fake);
    }

    public int Count(PrivateKind kind) => _found.TryGetValue(kind, out var fakes) ? fakes.Count : 0;

    /// <summary>"1 secret, 2 emails, 3 ids"; empty when nothing was replaced.</summary>
    public override string ToString() => string.Join(", ", _found.OrderBy(f => f.Key).Select(f => $"{f.Value.Count:N0} {Name(f.Key, f.Value.Count)}"));

    private static string Name(PrivateKind kind, int count) => (kind, count) switch
    {
        (PrivateKind.IpAddress, 1) => "IP address",
        (PrivateKind.IpAddress, _) => "IP addresses",
        (PrivateKind.Person, 1) => "person",
        (PrivateKind.Person, _) => "people",
        (PrivateKind.Machine, 1) => "server",
        (PrivateKind.Machine, _) => "servers",
        (PrivateKind.Number, 1) => "phone, card or account",
        (PrivateKind.Number, _) => "phones, cards or accounts",
        (PrivateKind.QueryValue, 1) => "query value",
        (PrivateKind.QueryValue, _) => "query values",
        (PrivateKind.Word, 1) => "word of yours",
        (PrivateKind.Word, _) => "words of yours",
        _ => kind.ToString().ToLowerInvariant() + (count == 1 ? string.Empty : "s"),
    };
}

/// <summary>
/// Puts made-up names in the place of what is private in a log: passwords and tokens, emails, IP addresses, ids, people
/// and servers. The same value always gets the same name, so the events can still be followed. It goes by the names of the
/// properties and the shape of the values, so it is a guess: when in doubt, it replaces.
/// </summary>
public sealed partial class LogScrubber
{
    private const int ShortestId = 3;
    private const int ShortestLearned = 4;
    private const int FirstNumber = 9_000_000;

    private static readonly JsonWriterOptions s_json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, SkipValidation = true };

    private static readonly SearchValues<char> s_noPlaceholder = SearchValues.Create("*?•xX.-_ ");

    /// <summary>Said of nobody in particular, or by every app: replacing them would only spoil the text.</summary>
    private static readonly HashSet<string> s_common = new(StringComparer.OrdinalIgnoreCase)
    {
        "null", "(null)", "none", "true", "false", "unknown", "anonymous", "system", "admin", "administrator", "root", "guest", "user", "users", "service",
        "localhost", "kestrel", ".", "(local)", "public", "default", "undefined", "empty",
    };

    /// <summary>Ids of the program and not of what it works with.</summary>
    private static readonly HashSet<string> s_plainIds = new(StringComparer.OrdinalIgnoreCase) { "eventid", "threadid", "managedthreadid", "processid", "pid" };

    /// <summary>When and how bad it was stays as it is.</summary>
    private static readonly HashSet<string> s_plainNames = new(StringComparer.OrdinalIgnoreCase) { "@t", "@l", "@i", "@r", "timestamp", "time", "level", "loglevel", "eventid" };

    private static readonly string[] s_secretEndings =
    [
        "password", "passwd", "pwd", "passphrase", "secret", "token", "apikey", "accesskey", "accountkey", "privatekey", "subscriptionkey", "signingkey", "encryptionkey",
        "authorization", "cookie", "credential", "credentials", "passwordhash", "instrumentationkey",
    ];

    private static readonly string[] s_personEndings =
    [
        "username", "user", "login", "loginname", "firstname", "lastname", "fullname", "surname", "customername", "employeename", "email", "emailaddress", "mail",
        "userprincipalname", "upn", "nameidentifier",
    ];

    private static readonly string[] s_numberEndings =
        ["phone", "phonenumber", "mobile", "telephone", "iban", "nif", "taxnumber", "vatnumber", "ssn", "cardnumber", "creditcard", "postalcode", "zipcode", "birthdate", "dateofbirth"];

    private static readonly string[] s_machineEndings = ["machinename", "hostname", "servername", "computername", "remotehost"];

    /// <summary>Addresses that everybody's logs have: documentation, schemas, packages.</summary>
    private static readonly string[] s_publicHosts =
        ["localhost", "example.com", "microsoft.com", "aka.ms", "w3.org", "ietf.org", "rfc-editor.org", "xmlsoap.org", "json-schema.org", "nuget.org", "github.com"];

    private readonly Lock _lock = new();
    private readonly string[] _words;

    /// <summary>What was already replaced, by what it was: numbers and hexadecimal ids by their digits, whatever they are written with.</summary>
    private readonly Dictionary<string, (string Fake, PrivateKind Kind)> _fakes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _counters = new(StringComparer.Ordinal);

    /// <summary>Names found in a property, to replace wherever else they are.</summary>
    private readonly Dictionary<string, (string Fake, PrivateKind Kind)> _learned = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="words">Words that are private too, wherever they are: the name of a company, of a project.</param>
    public LogScrubber(IEnumerable<string>? words = null) =>
        _words = [.. (words ?? []).Select(w => w.Trim()).Where(w => w.Length > 1).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(w => w.Length)];

    /// <summary>With other words, and everything that <paramref name="known"/> learned: its logs may no longer be open.</summary>
    public LogScrubber(IEnumerable<string>? words, LogScrubber known)
        : this(words)
    {
        ArgumentNullException.ThrowIfNull(known);
        lock (known._lock)
        {
            // The name of a property may be in a made-up one, and be one of the words now.
            _fakes = new(known._fakes.Where(f => !Array.Exists(_words, w => f.Value.Fake.Contains(w, StringComparison.OrdinalIgnoreCase))), known._fakes.Comparer);
            _counters = new(known._counters, known._counters.Comparer);
            _learned = new(known._learned, known._learned.Comparer);
        }
    }

    /// <summary>"Contoso, Project X" typed in one line.</summary>
    public static IReadOnlyList<string> SplitWords(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <summary>
    /// Learns who the people and the servers of a log are, by its properties: an event may say them only in its message.
    /// Not the ids, which are too many to keep.
    /// </summary>
    public void LearnNames(IEnumerable<LogEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var kinds = new Dictionary<string, PrivateKind>(StringComparer.Ordinal);
        lock (_lock)
        {
            foreach (var entry in entries)
            {
                foreach (var (name, value) in entry.PropertiesNamed(IsOfNames))
                {
                    if (CanLearn(value) && !_learned.ContainsKey(value) && Whole(kinds[name], name, value) is { } found)
                    {
                        _learned.Add(value, found);
                    }
                }
            }
        }

        bool IsOfNames(string name)
        {
            if (!kinds.TryGetValue(name, out var kind))
            {
                kinds[name] = kind = KindOf(name);
            }

            return kind is PrivateKind.Person or PrivateKind.Machine;
        }
    }

    /// <summary>A number may be anything in another event, and a text with spaces is looked for only in its own.</summary>
    private static bool CanLearn(string value) => value.Length >= ShortestLearned && !value.All(char.IsAsciiDigit) && !value.Any(char.IsWhiteSpace);

    /// <summary>The event with every text of it scrubbed.</summary>
    public LogEntry Scrub(LogEntry entry, ScrubReport? report = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_lock)
        {
            using var json = Parse(entry);
            var own = Learn(entry, json);
            return new(
                entry.Line,
                entry.Timestamp,
                entry.Level,
                Text(entry.Message, own, report),
                entry.Exception is { } exception ? Text(exception, own, report) : null,
                entry.Category is { } category ? Text(category, [], report) : null,
                [.. entry.Properties.Select(p => new KeyValuePair<string, string>(Text(p.Key, [], report), Property(p.Key, p.Value, own, report)))],
                Raw(entry, json, own, report))
            {
                File = entry.File is { } file ? Text(file, [], report) : null,
                IsText = entry.IsText,
                IsTimeOnly = entry.IsTimeOnly,
            };
        }
    }

    /// <summary>The events as the log has them, scrubbed. A name that only one of them has in a property is replaced in all.</summary>
    public IReadOnlyList<string> ScrubRaw(IReadOnlyList<LogEntry> entries, ScrubReport? report = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        foreach (var entry in entries)
        {
            cancel.ThrowIfCancellationRequested();
            lock (_lock)
            {
                using var json = Parse(entry);
                Learn(entry, json);
            }
        }

        var lines = new string[entries.Count];
        for (var i = 0; i < lines.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            lock (_lock)
            {
                using var json = Parse(entries[i]);
                lines[i] = Raw(entries[i], json, Learn(entries[i], json), report);
            }
        }

        return lines;
    }

    private static JsonDocument? Parse(LogEntry entry)
    {
        if (entry.IsText)
        {
            return null;
        }

        try
        {
            return JsonDocument.Parse(entry.Raw);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private string Raw(LogEntry entry, JsonDocument? json, List<Learned> own, ScrubReport? report)
    {
        if (json is null)
        {
            return Text(entry.Raw, own, report);
        }

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, s_json))
        {
            Write(writer, json.RootElement, string.Empty, isSecret: false, own, report);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    // ------------------------------------------------------------ JSON

    private void Write(Utf8JsonWriter writer, JsonElement element, string name, bool isSecret, List<Learned> own, ScrubReport? report)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject())
                {
                    writer.WritePropertyName(Text(property.Name, [], report));
                    if (s_plainNames.Contains(property.Name))
                    {
                        property.Value.WriteTo(writer);
                    }
                    else
                    {
                        Write(writer, property.Value, property.Name, isSecret || KindOf(property.Name) == PrivateKind.Secret, own, report);
                    }
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    Write(writer, item, name, isSecret, own, report);
                }

                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(Property(isSecret ? "secret" : name, element.GetString()!, own, report));
                break;
            case JsonValueKind.Number:
                var number = element.GetRawText();
                var fake = Property(isSecret ? "secret" : name, number, [], report);
                if (fake.All(char.IsAsciiDigit) || fake == number)
                {
                    writer.WriteRawValue(fake, skipInputValidation: true);
                }
                else
                {
                    writer.WriteStringValue(fake);
                }

                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }

    // ------------------------------------------------------------ what the names of the properties say

    private readonly record struct Learned(string Value, string Fake, PrivateKind Kind);

    /// <summary>The private values of the event's own properties: its message says them too, and there they have no name.</summary>
    private List<Learned> Learn(LogEntry entry, JsonDocument? json)
    {
        var own = new List<Learned>();
        if (json is not null)
        {
            Walk(json.RootElement, string.Empty);
        }

        foreach (var (name, value) in entry.Properties)
        {
            Take(name, value);
        }

        if (entry.IsText)
        {
            foreach (var (_, _, value, kind, name) in NamedValues(entry.Raw))
            {
                Take(name, value, kind);
            }
        }

        // The longest first: "ana.silva" before "ana".
        own.Sort((a, b) => b.Value.Length.CompareTo(a.Value.Length));
        return own;

        void Walk(JsonElement element, string name)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject())
                    {
                        if (!s_plainNames.Contains(property.Name))
                        {
                            Walk(property.Value, property.Name);
                        }
                    }

                    break;
                case JsonValueKind.Array:
                    foreach (var item in element.EnumerateArray())
                    {
                        Walk(item, name);
                    }

                    break;
                case JsonValueKind.String:
                    Take(name, element.GetString()!);
                    break;
                case JsonValueKind.Number:
                    Take(name, element.GetRawText());
                    break;
            }
        }

        void Take(string name, string value, PrivateKind kind = PrivateKind.None)
        {
            kind = kind == PrivateKind.None ? KindOf(name) : kind;
            if (kind == PrivateKind.None || Whole(kind, name, value) is not { } found || own.Exists(o => o.Value == value))
            {
                return;
            }

            own.Add(new(value, found.Fake, found.Kind));
            if (CanLearn(value))
            {
                _learned.TryAdd(value, found);
            }
        }
    }

    private string Property(string name, string value, List<Learned> own, ScrubReport? report)
    {
        if (s_plainNames.Contains(name))
        {
            return value;
        }

        if (KindOf(name) is not PrivateKind.None and var kind && !IsStructure(value) && Whole(kind, name, value) is { } found)
        {
            report?.Add(found.Kind, found.Fake);
            return found.Fake;
        }

        return Text(value, own, report);
    }

    private static bool IsStructure(string value) => value.Length > 1 && value[0] is '{' or '[' && value[^1] is '}' or ']';

    /// <summary>What a property holds, by its name.</summary>
    internal static PrivateKind KindOf(string name)
    {
        var last = name[(name.LastIndexOfAny(['.', ':', '/']) + 1)..];
        var compact = new string([.. last.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);
        if (compact.Length == 0)
        {
            return PrivateKind.None;
        }

        if (Ends(s_secretEndings) && !compact.EndsWith("publickeytoken", StringComparison.Ordinal) && !compact.EndsWith("cancellationtoken", StringComparison.Ordinal))
        {
            return PrivateKind.Secret;
        }

        if (last is "@tr" or "@sp")
        {
            return PrivateKind.Id;
        }

        if (Ends(s_personEndings) || compact == "sub")
        {
            return PrivateKind.Person;
        }

        if (Ends(s_machineEndings) || compact is "host" or "server")
        {
            return PrivateKind.Machine;
        }

        if (Ends(s_numberEndings))
        {
            return PrivateKind.Number;
        }

        var isId = compact is "id" or "traceidentifier" || last.EndsWith("Id", StringComparison.Ordinal) || last.EndsWith("ID", StringComparison.Ordinal) || last.EndsWith("_id", StringComparison.OrdinalIgnoreCase)
            || last.EndsWith("-id", StringComparison.OrdinalIgnoreCase);
        return isId && !s_plainIds.Contains(compact) ? PrivateKind.Id : PrivateKind.None;

        bool Ends(string[] endings) => Array.Exists(endings, e => compact.EndsWith(e, StringComparison.Ordinal));
    }

    /// <summary>The made-up name for all of a value; null when it says nothing private, or is a text to look into.</summary>
    private (string Fake, PrivateKind Kind)? Whole(PrivateKind kind, string name, string value)
    {
        value = value.Trim();
        if (value.Length == 0 || s_common.Contains(value) || !value.AsSpan().ContainsAnyExcept(s_noPlaceholder) || value[0] == '{')
        {
            return null;
        }

        if (kind == PrivateKind.Secret)
        {
            return value.Contains(' ', StringComparison.Ordinal) && Scheme().IsMatch(value) ? null : Fake(PrivateKind.Secret, "secret", value);
        }

        if (WholeEmail().IsMatch(value))
        {
            return Email(value);
        }

        if (Hex(value) is { } hex)
        {
            return hex;
        }

        if (value.Contains("://", StringComparison.Ordinal) || IPAddress.TryParse(value, out _) && value.AsSpan().ContainsAny('.', ':') || TraceParent().IsMatch(value))
        {
            return null;
        }

        switch (kind)
        {
            case PrivateKind.Id:
                // "0" and "12" name nothing by themselves, and are in every line.
                return value.Length < ShortestId || !LogRequests.IsId(value) ? null
                    : value.All(char.IsAsciiDigit) ? Number(value)
                    : Fake(PrivateKind.Id, PrefixOf(name), value);
            case PrivateKind.Machine:
                var port = value.LastIndexOf(':');
                var host = port > 0 && value[(port + 1)..].All(char.IsAsciiDigit) ? value[..port] : value;
                return host.StartsWith("(localdb)", StringComparison.OrdinalIgnoreCase) || IsPublicHost(host) || IPAddress.TryParse(host, out _) ? null : Fake(PrivateKind.Machine, "server", host);
            case PrivateKind.Number:
                return Fake(PrivateKind.Number, "number", value);
            default:
                return Fake(PrivateKind.Person, "user", value);
        }
    }

    /// <summary>"OrderId" gives "order": the made-up name says what it is of.</summary>
    private string PrefixOf(string name)
    {
        var last = name[(name.LastIndexOfAny(['.', ':', '/']) + 1)..];
        var end = last.EndsWith("Id", StringComparison.OrdinalIgnoreCase) ? last[..^2] : string.Empty;
        end = end.Trim('_', '-', '@');
        return end.Length is 0 or > 24 || !end.All(char.IsAsciiLetterOrDigit) || Array.Exists(_words, w => end.Contains(w, StringComparison.OrdinalIgnoreCase)) ? "id" : end.ToLowerInvariant();
    }

    // ------------------------------------------------------------ the made-up names

    private (string Fake, PrivateKind Kind) Fake(PrivateKind kind, string prefix, string value, Func<int, string>? write = null)
    {
        if (!_fakes.TryGetValue(value, out var fake))
        {
            var number = _counters[prefix] = _counters.GetValueOrDefault(prefix) + 1;
            _fakes[value] = fake = (write is null ? $"{prefix}-{number}" : write(number), kind);
        }

        return fake;
    }

    private (string Fake, PrivateKind Kind) Email(string value) =>
        Fake(PrivateKind.Email, "email", value.Replace("%40", "@", StringComparison.OrdinalIgnoreCase), n => $"user{n}@example.com");

    /// <summary>Still a number, as JSON and SQL need it.</summary>
    private (string Fake, PrivateKind Kind) Number(string value) =>
        Fake(PrivateKind.Id, "#number", value, n => (FirstNumber + n).ToString(CultureInfo.InvariantCulture));

    /// <summary>A GUID, a trace id or a hash, with the same length and dashes; null for anything else.</summary>
    private (string Fake, PrivateKind Kind)? Hex(string value)
    {
        if (!WholeHex().IsMatch(value) || value.Length < 32 && !(value.Any(char.IsAsciiDigit) && value.Any(char.IsAsciiLetter)) || !LogRequests.IsId(value))
        {
            return null;
        }

        var digits = value.Replace("-", string.Empty, StringComparison.Ordinal);

        // By number and not by text: the same id may be in the log with dashes and without.
        var number = int.Parse(Fake(PrivateKind.Id, "#hex", "#" + digits, n => n.ToString(CultureInfo.InvariantCulture)).Fake, CultureInfo.InvariantCulture);
        var fake = number.ToString(CultureInfo.InvariantCulture).PadLeft(digits.Length, '0');
        return (digits.Length == value.Length ? fake : $"{fake[..8]}-{fake[8..12]}-{fake[12..16]}-{fake[16..20]}-{fake[20..]}", PrivateKind.Id);
    }

    /// <summary>From the ranges that no real machine has: 198.18.0.0/15 and 2001:db8::/32.</summary>
    private (string Fake, PrivateKind Kind)? Address(string text)
    {
        if (!IPAddress.TryParse(text, out var address))
        {
            return null;
        }

        address = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.Broadcast))
        {
            return null;
        }

        return address.AddressFamily == AddressFamily.InterNetworkV6
            ? Fake(PrivateKind.IpAddress, "#ip6", address.ToString(), n => "2001:db8::" + n.ToString("x", CultureInfo.InvariantCulture))
            : Fake(PrivateKind.IpAddress, "#ip4", address.ToString(), n => n < 1 << 17 ? $"198.{18 + (n >> 16)}.{(n >> 8) & 255}.{n & 255}" : $"ip-{n}");
    }

    private static bool IsPublicHost(string host) =>
        Array.Exists(s_publicHosts, h => host.Equals(h, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));

    // ------------------------------------------------------------ text

    /// <summary>The pieces of one text to replace. Where two meet, the first one found takes the room of both.</summary>
    private sealed class Pieces(ScrubReport? report)
    {
        private readonly List<(int Start, int End, string Fake, PrivateKind Kind)> _all = [];

        public void Add(int start, int length, (string Fake, PrivateKind Kind)? fake)
        {
            if (fake is not { } found || length <= 0)
            {
                return;
            }

            var end = start + length;
            var at = _all.FindIndex(p => p.Start < end && start < p.End);
            if (at < 0)
            {
                _all.Add((start, end, found.Fake, found.Kind));
                return;
            }

            // What is left over of either must not stay in the text.
            var (from, to, name, kind) = _all[at];
            _all.RemoveAt(at);
            (from, to) = (Math.Min(from, start), Math.Max(to, end));
            for (var i = _all.Count - 1; i >= 0; i--)
            {
                if (_all[i].Start < to && from < _all[i].End)
                {
                    (from, to) = (Math.Min(from, _all[i].Start), Math.Max(to, _all[i].End));
                    _all.RemoveAt(i);
                    i = _all.Count;
                }
            }

            _all.Add((from, to, name, kind));
        }

        public string Apply(string text)
        {
            if (_all.Count == 0)
            {
                return text;
            }

            _all.Sort((a, b) => a.Start.CompareTo(b.Start));
            var sb = new StringBuilder(text.Length);
            var at = 0;
            foreach (var (start, end, fake, kind) in _all)
            {
                sb.Append(text, at, start - at).Append(fake);
                at = end;
                report?.Add(kind, fake);
            }

            return sb.Append(text, at, text.Length - at).ToString();
        }
    }

    private string Text(string text, List<Learned> own, ScrubReport? report)
    {
        if (text.Length == 0)
        {
            return text;
        }

        // All is looked for in the text as it was, so nothing made up here is taken for something to replace.
        var pieces = new Pieces(report);
        foreach (Match m in KnownSecret().Matches(text))
        {
            pieces.Add(m.Index, m.Length, Fake(PrivateKind.Secret, "secret", m.Value));
        }

        foreach (Match m in SchemeValue().Matches(text))
        {
            var value = m.Groups["value"];
            if (m.Groups["header"].Success || value.ValueSpan.ContainsAnyInRange('0', '9') || value.ValueSpan.ContainsAnyInRange('A', 'Z') || value.ValueSpan.Contains('='))
            {
                pieces.Add(value.Index, value.Length, Fake(PrivateKind.Secret, "secret", value.Value));
            }
        }

        foreach (var (start, length, value, kind, name) in NamedValues(text))
        {
            if (Whole(kind, name, value) is { } found)
            {
                // The port of a server says nothing private.
                var end = kind == PrivateKind.Machine && PortAtEnd().Match(value) is { Success: true } port ? port.Length : 0;
                pieces.Add(start, length - end, found);
            }
        }

        var logins = new List<Group>();
        foreach (Match m in Url().Matches(text))
        {
            var (login, host) = (m.Groups["login"], m.Groups["host"]);
            if (login.Success)
            {
                logins.Add(login);
            }

            pieces.Add(login.Index, login.Length, login.Success ? Fake(PrivateKind.Secret, "secret", login.Value) : null);
            if (!IsPublicHost(host.Value) && !s_common.Contains(host.Value) && !IPAddress.TryParse(host.Value, out _))
            {
                var found = Fake(PrivateKind.Machine, "server", host.Value);
                pieces.Add(host.Index, host.Length, found);
                if (host.Length >= ShortestLearned)
                {
                    _learned.TryAdd(host.Value, found);
                }
            }
        }

        foreach (Match m in QueryParameter().Matches(text))
        {
            var value = m.Groups["value"];
            pieces.Add(value.Index, value.Length, QueryValue(value.Value));
        }

        foreach (Match m in EmailPattern().Matches(text))
        {
            // "https://ana:password@host" isn't of an email.
            if (!logins.Exists(l => m.Index >= l.Index && m.Index < l.Index + l.Length))
            {
                pieces.Add(m.Index, m.Length, Email(m.Value));
            }
        }

        foreach (Match m in HexPattern().Matches(text))
        {
            pieces.Add(m.Index, m.Length, Hex(m.Value));
        }

        foreach (Match m in IPv4().Matches(text))
        {
            pieces.Add(m.Index, m.Length, Address(m.Value));
        }

        foreach (Match m in IPv6().Matches(text))
        {
            var value = m.Value.TrimEnd('.');
            value = value.EndsWith(':') && !value.EndsWith("::", StringComparison.Ordinal) ? value[..^1] : value;
            pieces.Add(m.Index, value.Length, Address(value));
        }

        foreach (Match m in PersonPattern().Matches(text))
        {
            var value = m.Groups["value"];
            pieces.Add(value.Index, value.Length, Whole(PrivateKind.Person, "User", value.Value));
        }

        foreach (Match m in NumberPattern().Matches(text))
        {
            if (m.Groups["phone"].Success || (m.Groups["card"].Success ? IsCard(m.Value) : IsAccount(m.Value)))
            {
                pieces.Add(m.Index, m.Length, Fake(PrivateKind.Number, "number", m.Value));
            }
        }

        foreach (Match m in PathNumber().Matches(text))
        {
            pieces.Add(m.Index, m.Length, Number(m.Value));
        }

        foreach (Match m in Opaque().Matches(text))
        {
            if (m.Value.Count(char.IsAsciiDigit) > 3 && m.Value.Any(char.IsAsciiLetterUpper) && m.Value.Any(char.IsAsciiLetterLower))
            {
                pieces.Add(m.Index, m.Length, Fake(PrivateKind.Secret, "secret", m.Value));
            }
        }

        foreach (var learned in own)
        {
            for (var at = text.IndexOf(learned.Value, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(learned.Value, at + learned.Value.Length, StringComparison.OrdinalIgnoreCase))
            {
                if (StandsAlone(text, at, learned.Value))
                {
                    pieces.Add(at, learned.Value.Length, (learned.Fake, learned.Kind));
                }
            }
        }

        AddLearned(text, pieces);
        foreach (var word in _words)
        {
            for (var at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(word, at + word.Length, StringComparison.OrdinalIgnoreCase))
            {
                pieces.Add(at, word.Length, Fake(PrivateKind.Word, "#word", "#word " + word, n => $"Name{n}"));
            }
        }

        return pieces.Apply(text);
    }

    /// <summary>The names found in other events. Looked up word by word: there may be one for each request of the log.</summary>
    private void AddLearned(string text, Pieces pieces)
    {
        if (_learned.Count == 0)
        {
            return;
        }

        var lookup = _learned.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (var match in Token().EnumerateMatches(text))
        {
            var (start, end) = (match.Index, match.Index + match.Length);
            while (end > start && text[end - 1] is '.' or ':' or '-' or '\\')
            {
                end--;
            }

            if (lookup.TryGetValue(text.AsSpan(start, end - start), out var found) && StandsAlone(text, start, text[start..end]))
            {
                pieces.Add(start, end - start, found);
                continue;
            }

            for (var from = start; from < end;)
            {
                var length = text.AsSpan(from, end - from).IndexOfAny(':', '\\');
                length = length < 0 ? end - from : length;
                if (length < end - start && lookup.TryGetValue(text.AsSpan(from, length), out found) && StandsAlone(text, from, text.Substring(from, length)))
                {
                    pieces.Add(from, length, found);
                }

                from += length + 1;
            }
        }
    }

    /// <summary>Not a part of a longer word, of a date, or (a name of only letters) of a namespace such as Orders.Api.</summary>
    private static bool StandsAlone(string text, int at, string value)
    {
        var end = at + value.Length;
        var (before, after) = (at > 0 ? text[at - 1] : ' ', end < text.Length ? text[end] : ' ');
        if (IsWord(before) && IsWord(value[0]) || IsWord(after) && IsWord(value[^1]))
        {
            return false;
        }

        var (before2, after2) = (at > 1 ? text[at - 2] : ' ', end + 1 < text.Length ? text[end + 1] : ' ');
        if (value.All(char.IsAsciiDigit))
        {
            return !(before is '.' or ':' or '-' && char.IsAsciiDigit(before2)) && !(after is '.' or ':' or '-' && char.IsAsciiDigit(after2));
        }

        return !value.All(char.IsLetter) || !(before == '.' && IsWord(before2)) && !(after == '.' && IsWord(after2));

        static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';
    }

    /// <summary>Every "name=value", "name: value" and "name": "value" whose name says that the value is private.</summary>
    private static IEnumerable<(int Start, int Length, string Value, PrivateKind Kind, string Name)> NamedValues(string text)
    {
        // From the end of each name on: the value of "Connection: password=abc" has a name in it too.
        for (var m = NameAndSign().Match(text); m.Success; m = NameAndSign().Match(text, m.Index + m.Length))
        {
            var name = m.Groups["name"].Value;
            var before = text.AsSpan(0, m.Index).TrimEnd(' ');
            var kind = KindOf(name);
            if (name.Equals("id", StringComparison.OrdinalIgnoreCase) && before.EndsWith("user", StringComparison.OrdinalIgnoreCase) || name.Equals("uid", StringComparison.OrdinalIgnoreCase))
            {
                kind = PrivateKind.Person;
            }
            else if (name.Equals("source", StringComparison.OrdinalIgnoreCase) && before.EndsWith("data", StringComparison.OrdinalIgnoreCase))
            {
                kind = PrivateKind.Machine;
            }
            else if (IsKeyInContext(name, before, m.Index > 0 ? text[m.Index - 1] : ' '))
            {
                kind = PrivateKind.Secret;
            }

            if (kind == PrivateKind.None || s_plainNames.Contains(name))
            {
                continue;
            }

            var found = (kind == PrivateKind.Secret ? SecretValue() : PlainValue()).Match(text, m.Index + m.Length);
            var value = found.Groups["value"];
            if (!found.Success || value.Length == 0 || value.Value[0] is '{' or '[' or '@' || kind == PrivateKind.Secret && SchemeName().IsMatch(value.Value))
            {
                continue;
            }

            // "Id: not found" and "o.OrderId = c.Id" of a query aren't ids; those have digits, or quotes.
            var isQuoted = value.Index > m.Index + m.Length;
            var trimmed = isQuoted ? value.Value : value.Value.TrimEnd('.', ':');
            if (trimmed.Length == 0 || kind == PrivateKind.Id && !isQuoted && (!trimmed.Any(char.IsAsciiDigit) || trimmed.EndsWith("Id", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            yield return (value.Index, trimmed.Length, trimmed, kind, name);
        }
    }

    /// <summary>"?sig=", "&amp;code=" and "Api key:" are secrets, and any other "code" or "key" isn't.</summary>
    private static bool IsKeyInContext(string name, ReadOnlySpan<char> before, char previous) =>
        previous is '?' or '&' or ';' && (name.Equals("sig", StringComparison.OrdinalIgnoreCase) || name.Equals("code", StringComparison.OrdinalIgnoreCase) || name.Equals("key", StringComparison.OrdinalIgnoreCase))
        || name.Equals("key", StringComparison.OrdinalIgnoreCase) && (before.EndsWith("api", StringComparison.OrdinalIgnoreCase) || before.EndsWith("access", StringComparison.OrdinalIgnoreCase));

    /// <summary>With EnableSensitiveDataLogging, EF Core writes what the queries were run with: anything can be there.</summary>
    private (string Fake, PrivateKind Kind)? QueryValue(string value) =>
        value.Length == 0 || s_common.Contains(value) || !value.AsSpan().ContainsAnyExcept(s_noPlaceholder) ? null
        : value.All(char.IsAsciiDigit) ? (value.Length < ShortestId ? null : Number(value))
        : WholeEmail().IsMatch(value) ? Email(value)
        : Hex(value) ?? Fake(PrivateKind.QueryValue, "value", value);

    /// <summary>The check digit of a card. A time written with only digits isn't one.</summary>
    private static bool IsCard(string text)
    {
        if (text.StartsWith("20", StringComparison.Ordinal))
        {
            return false;
        }

        var sum = 0;
        var twice = false;
        foreach (var c in text.Reverse().Where(char.IsAsciiDigit))
        {
            var digit = (c - '0') * (twice ? 2 : 1);
            sum += digit > 9 ? digit - 9 : digit;
            twice = !twice;
        }

        return sum > 0 && sum % 10 == 0;
    }

    /// <summary>The check digits of an IBAN.</summary>
    private static bool IsAccount(string text)
    {
        var compact = text.Replace(" ", string.Empty, StringComparison.Ordinal);
        var rest = 0;
        foreach (var c in compact[4..] + compact[..4])
        {
            rest = char.IsAsciiDigit(c) ? ((rest * 10) + c - '0') % 97 : ((rest * 100) + c - 'A' + 10) % 97;
        }

        return rest == 1;
    }

    // Keys with a shape of their own: private keys, JWT, GitHub, AWS, Google, Slack, SendGrid.
    [GeneratedRegex("""
        -----BEGIN[ A-Z]*PRIVATE\ KEY-----[\s\S]*?(?:-----END[ A-Z]*-----|\z)
        | \beyJ[\w-]{5,}\.[\w-]+(?:\.[\w-]*)*
        | \bgh[pousr]_[A-Za-z0-9]{20,} | \bgithub_pat_\w{20,}
        | \b(?:AKIA|ASIA)[0-9A-Z]{16}\b
        | \bAIza[\w-]{35}
        | \bxox[abeprs]-[\w-]{10,}
        | \bSG\.[\w-]{16,}\.[\w-]{16,}
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex KnownSecret();

    // Authorization: Bearer abc
    [GeneratedRegex("""(?<header>authorization\\*["']?\s*[:=]\s*\\*["']?)?\b(?:bearer|basic|negotiate|ntlm|apikey|sharedaccesssignature)\s+(?<value>[\w+/=.~%&-]{6,})""", RegexOptions.IgnoreCase)]
    private static partial Regex SchemeValue();

    [GeneratedRegex("""^(?:bearer|basic|negotiate|ntlm|apikey|sharedaccesssignature)$""", RegexOptions.IgnoreCase)]
    private static partial Regex SchemeName();

    [GeneratedRegex("""^(?:bearer|basic|negotiate|ntlm|apikey|sharedaccesssignature)\s""", RegexOptions.IgnoreCase)]
    private static partial Regex Scheme();

    [GeneratedRegex("""(?<![\w.@-])(?<name>[A-Za-z_@][\w.@-]*)\\*["'\]]?\s*[=:](?![=>])\s*""")]
    private static partial Regex NameAndSign();

    // In quotes, in quotes of a JSON inside another, in quotes that the log cut short, or up to the next space.
    [GeneratedRegex("""\G(?:\\+"(?<value>.*?)\\+"|"(?<value>(?:[^"\\]|\\.)*)"|'(?<value>[^']*)'|\\*["'](?<value>[^"'\r\n]+)|(?<value>[^\s"'\\,;&<>()}\]]+(?:\\[^\s"'\\,;&<>()}\]]+)*))""")]
    private static partial Regex PlainValue();

    // The same, and in a connection string up to the ";", with the spaces and signs a password may have.
    [GeneratedRegex("""\G(?:\\+"(?<value>.*?)\\+"|"(?<value>(?:[^"\\]|\\.)*)"|'(?<value>[^']*)'|\\*["'](?<value>[^"'\r\n]+)|(?<value>[^;"'\r\n]+)(?=;)|(?<value>[^\s;&"',]+))""")]
    private static partial Regex SecretValue();

    [GeneratedRegex(""":\d+$""")]
    private static partial Regex PortAtEnd();

    [GeneratedRegex("""(?<![A-Za-z0-9])[a-z][a-z0-9+.-]*://(?:(?<login>[^\s/@"'<>?#]+)@)?(?<host>[\w-]+(?:\.[\w-]+)*)""", RegexOptions.IgnoreCase)]
    private static partial Regex Url();

    // [Parameters=[@p0='Ana' (Size = 50)], and @p0=N'Ana' of sp_executesql.
    [GeneratedRegex("""(?<=@\w{1,128}\s?=\s?N?)'(?<value>(?:[^']|'')*)'""")]
    private static partial Regex QueryParameter();

    [GeneratedRegex("""(?<![\w.+-])[\w+-][\w.+-]*(?:@|%40)[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+""", RegexOptions.IgnoreCase)]
    private static partial Regex EmailPattern();

    [GeneratedRegex("""^[\w.+-]+(?:@|%40)[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+$""", RegexOptions.IgnoreCase)]
    private static partial Regex WholeEmail();

    [GeneratedRegex("""(?<![A-Za-z0-9]|PublicKeyToken=)(?:[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}|[0-9a-f]{16,})(?![A-Za-z0-9])""", RegexOptions.IgnoreCase)]
    private static partial Regex HexPattern();

    [GeneratedRegex("""^(?:[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}|[0-9a-f]{16,})$""", RegexOptions.IgnoreCase)]
    private static partial Regex WholeHex();

    [GeneratedRegex("""^[0-9a-f]{2}-[0-9a-f]{32}-[0-9a-f]{16}-[0-9a-f]{2}$""")]
    private static partial Regex TraceParent();

    // Four numbers that aren't the version of an assembly or of a browser.
    [GeneratedRegex("""(?<![\w.]|version\W{1,4}|(?:Chrome|Chromium|Safari|Edg|EdgA|Firefox|OPR|Mobile)/)(?:\d{1,3}\.){3}\d{1,3}(?!\w|\.\d)""", RegexOptions.IgnoreCase)]
    private static partial Regex IPv4();

    [GeneratedRegex("""(?<![\w:.])(?=[0-9a-f.]*:[0-9a-f.]*:)[0-9a-f:.]{3,45}(?!\w)""", RegexOptions.IgnoreCase)]
    private static partial Regex IPv6();

    // C:\Users\ana\, /home/ana/, and the "Login failed for user 'ana'" of SQL Server.
    [GeneratedRegex("""(?:\b[A-Za-z]:[\\/]+Users[\\/]+|(?<![\w.])/(?:home|Users)/(?=[^/\s]+/))(?<value>[^\\/\s"':;,]+)|\b(?:[Uu]ser|[Ll]ogin)\s+(?:'(?<value>[^'\r\n]+)'|"(?<value>[^"\r\n]+)")""")]
    private static partial Regex PersonPattern();

    [GeneratedRegex("""(?<![\w+])(?<phone>\+\d(?:[ ()-]{0,2}\d){8,14})(?![\d:])|(?<![\w.-])(?<card>\d(?:[ -]?\d){13,18})(?![\w.-]*\d)|\b[A-Z]{2}\d{2}(?:[ ]?[A-Z0-9]{4}){2,7}(?:[ ]?[A-Z0-9]{1,3})?\b""")]
    private static partial Regex NumberPattern();

    // /api/orders/1017
    [GeneratedRegex("""(?<=/[A-Za-z][\w-]*/)\d{3,}(?![\w.:-])""")]
    private static partial Regex PathNumber();

    [GeneratedRegex("""(?<![\w+-])[\w+-]{32,}={0,2}""")]
    private static partial Regex Opaque();

    [GeneratedRegex("""\w[\w.:@+\\-]*""")]
    private static partial Regex Token();
}
