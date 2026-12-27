using System.Globalization;
using System.Text.RegularExpressions;

namespace DevToolsHub.Toolbox.Core;

public enum LogLevel
{
    Trace,
    Debug,
    Information,
    Warning,
    Error,
    Fatal,
    Unknown,
}

/// <summary>
/// One log event: a JSON line, or a line of a text log and the ones that go with it. A month of logs is over a million
/// of these, so its texts are kept as bytes in a <see cref="LogPack"/> and only become strings when they are asked for.
/// </summary>
public sealed record LogEntry
{
    private const long NoTime = long.MinValue;

    private const int RawText = 0;
    private const int MessageText = 1;
    private const int ExceptionText = 2;
    private const int FirstProperty = 3;

    private readonly PackedText _text;
    private readonly long _ticks;
    private readonly short _offsetMinutes;

    public LogEntry(
        int line,
        DateTimeOffset? timestamp,
        LogLevel level,
        string message,
        string? exception,
        string? category,
        IReadOnlyList<KeyValuePair<string, string>> properties,
        string raw,
        LogPack? pack = null)
    {
        Line = line;
        Timestamp = timestamp;
        Level = level;
        Category = category is null || pack is null ? category : pack.Once(category);
        _text = LogPack.Write(pack, raw, message, exception, properties);
    }

    public int Line { get; init; }

    public LogLevel Level { get; init; }

    public string? Category { get; init; }

    /// <summary>The name of its file, when several are read together.</summary>
    public string? File { get; init; }

    /// <summary>Read from a plain text log: <see cref="Raw"/> is its lines, not JSON.</summary>
    public bool IsText { get; init; }

    /// <summary>The log has the time of day and no date (Serilog's console format).</summary>
    public bool IsTimeOnly { get; init; }

    public DateTimeOffset? Timestamp
    {
        get => _ticks == NoTime ? null : new DateTimeOffset(_ticks, TimeSpan.FromMinutes(_offsetMinutes));
        init => (_ticks, _offsetMinutes) = value is { } time ? (time.Ticks, (short)time.Offset.TotalMinutes) : (NoTime, (short)0);
    }

    /// <summary>The event as the log has it.</summary>
    public string Raw => _text.Read(RawText);

    public string Message => _text.Read(MessageText);

    public string? Exception => HasException ? _text.Read(ExceptionText) : null;

    public bool HasException => _text.Bytes(ExceptionText).Length > 0;

    /// <summary>What else the event says; read once and keep it, it is put together at each call.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Properties
    {
        get
        {
            var names = _text.Names;
            var all = names.Length == 0 ? [] : new KeyValuePair<string, string>[names.Length];
            for (var i = 0; i < all.Length; i++)
            {
                all[i] = new(names[i], _text.Read(FirstProperty + i));
            }

            return all;
        }
    }

    public string Time => Timestamp?.ToLocalTime().ToString(IsTimeOnly ? "HH:mm:ss.fff" : "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? string.Empty;

    public string LevelText => Level switch
    {
        LogLevel.Trace => "TRC",
        LogLevel.Debug => "DBG",
        LogLevel.Information => "INF",
        LogLevel.Warning => "WRN",
        LogLevel.Error => "ERR",
        LogLevel.Fatal => "FTL",
        _ => "???",
    };

    public string ShortCategory => Category is null ? string.Empty : Category[(Category.LastIndexOf('.') + 1)..];

    public bool IsBad => Level is LogLevel.Error or LogLevel.Fatal;

    public bool IsWarning => Level == LogLevel.Warning;

    /// <summary>The first line of the message, for the list.</summary>
    public string Summary
    {
        get
        {
            var message = Message;
            var newLine = message.IndexOf('\n', StringComparison.Ordinal);
            return newLine < 0 ? message : message[..newLine].TrimEnd('\r') + " …";
        }
    }

    /// <summary>The message is about a query that EF Core ran.</summary>
    internal bool IsAboutCommand => _text.Bytes(MessageText).IndexOf("DbCommand"u8) >= 0;

    /// <summary>The message is the one of the .NET host when an app has started.</summary>
    internal bool IsAboutStart => _text.Bytes(MessageText).StartsWith("Application started"u8);

    /// <summary>The message is the one of the .NET host when an app is told to stop.</summary>
    internal bool IsAboutStop => _text.Bytes(MessageText).StartsWith("Application is shutting down"u8);

    /// <summary>The message is one short line with this in it: worth a closer look.</summary>
    internal bool IsShort(ReadOnlySpan<byte> with) => _text.Bytes(MessageText) is { Length: <= 120 } message && message.IndexOf(with) >= 0;

    /// <summary>The event may be the one that says how a request ended: worth a closer look.</summary>
    internal bool MayEndRequest =>
        _text.Bytes(MessageText) is var message && (message.StartsWith("Request finished"u8) || message.IndexOf(" responded "u8) >= 0
            || (Array.IndexOf(_text.Names, "StatusCode") >= 0 && (Array.IndexOf(_text.Names, "Elapsed") >= 0 || Array.IndexOf(_text.Names, "ElapsedMilliseconds") >= 0)));

    /// <summary>The same event with its texts on their own: it no longer keeps those of the rest of its log in memory.</summary>
    public LogEntry Alone() => new(this, LogPack.Write(null, Raw, Message, Exception, Properties));

    /// <summary>The event has one of these ids of a request (see <see cref="LogRequests.IdsOf"/>).</summary>
    internal bool IsOfRequest(IReadOnlySet<string> ids)
    {
        var names = _text.Names;
        for (var i = 0; i < names.Length; i++)
        {
            if (LogRequests.IsName(names[i]))
            {
                var value = LogRequests.IdIn(_text.Chars(FirstProperty + i));
                foreach (var id in ids)
                {
                    if (value.SequenceEqual(id))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    /// <summary>The ids of a request that the event has, with the names of their properties; only these are read.</summary>
    internal IEnumerable<KeyValuePair<string, string>> RequestIds()
    {
        var names = _text.Names;
        for (var i = 0; i < names.Length; i++)
        {
            if (LogRequests.IsName(names[i]) && _text.Read(FirstProperty + i) is var value && LogRequests.IsId(value))
            {
                yield return new(names[i], LogRequests.IdIn(value).ToString());
            }
        }
    }

    /// <summary>The properties with these names; only these are read.</summary>
    internal IEnumerable<KeyValuePair<string, string>> PropertiesNamed(Func<string, bool> fits)
    {
        var names = _text.Names;
        for (var i = 0; i < names.Length; i++)
        {
            if (fits(names[i]))
            {
                yield return new(names[i], _text.Read(FirstProperty + i));
            }
        }
    }

    /// <summary>The value of a property, by its exact name.</summary>
    public string? Property(string name)
    {
        var at = Array.IndexOf(_text.Names, name);
        return at < 0 ? null : _text.Read(FirstProperty + at);
    }

    /// <summary>The event with more lines: its other texts and what it is stay.</summary>
    internal LogEntry Extend(string message, string? exception, string raw, LogPack pack)
    {
        var properties = Properties;
        pack.TakeBack(_text);
        return new(this, LogPack.Write(pack, raw, message, exception, properties));
    }

    private LogEntry(LogEntry other, PackedText text)
        : this(other) => _text = text;

    /// <summary>Is the text anywhere in the message, the exception, the source or the value of a property?</summary>
    internal bool Contains(string text)
    {
        if (Category?.Contains(text, StringComparison.OrdinalIgnoreCase) == true)
        {
            return true;
        }

        for (var i = MessageText; i < FirstProperty + _text.Names.Length; i++)
        {
            if (_text.Chars(i).Contains(text, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Does a property of that name, in any case, have the text in its value (or as all of it)?</summary>
    internal bool HasProperty(string name, string text, bool whole)
    {
        var names = _text.Names;
        for (var i = 0; i < names.Length; i++)
        {
            if (names[i].Equals(name, StringComparison.OrdinalIgnoreCase)
                && _text.Chars(FirstProperty + i) is var value
                && (whole ? value.Equals(text, StringComparison.OrdinalIgnoreCase) : value.Contains(text, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Is the pattern in the message, the exception, the source or a "Property=value"?</summary>
    internal bool Matches(Regex pattern)
    {
        if (pattern.IsMatch(_text.Chars(MessageText)) || (HasException && pattern.IsMatch(_text.Chars(ExceptionText))) || (Category is not null && pattern.IsMatch(Category)))
        {
            return true;
        }

        var names = _text.Names;
        for (var i = 0; i < names.Length; i++)
        {
            if (pattern.IsMatch(names[i] + "=" + _text.Read(FirstProperty + i)))
            {
                return true;
            }
        }

        return false;
    }
}
