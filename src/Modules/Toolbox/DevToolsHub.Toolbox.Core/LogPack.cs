using System.Runtime.InteropServices;
using System.Text;

namespace DevToolsHub.Toolbox.Core;

/// <summary>
/// The texts of many events in a few large blocks of UTF-8, instead of several strings for each: a log then takes about
/// the memory it takes on disk. A text that is part of another one (the message is in the line it was read from) is
/// only a place in it. For one reader at a time; what was written can be read from any thread.
/// </summary>
public sealed class LogPack
{
    private const int SmallestBlock = 1024;
    private const int LargestBlock = 1024 * 1024;

    private readonly Dictionary<string, string> _once = new(StringComparer.Ordinal);
    private readonly Dictionary<int, string[]> _names = [];
    private byte[] _block = [];
    private int _used;
    private int _last = -1;
    private int _next;

    /// <param name="expected">About how much text will come: what is short gets a small block.</param>
    public LogPack(int expected = 0) => _next = Math.Clamp(expected, SmallestBlock, LargestBlock);

    /// <summary>The same text for every event that has it, and not a copy in each.</summary>
    internal string Once(string text)
    {
        if (_once.TryGetValue(text, out var same))
        {
            return same;
        }

        if (_once.Count < 10_000)
        {
            _once.Add(text, text);
        }

        return text;
    }

    /// <summary>The last event written is about to be written again, longer: its place is free. Nothing may still read it.</summary>
    internal void TakeBack(PackedText text)
    {
        if (_last >= 0 && text.IsAt(_block, _last))
        {
            _used = _last;
            _last = -1;
        }
    }

    /// <summary>What was written is being read: it stays as it is, also the last event.</summary>
    internal void Seal() => _last = -1;

    /// <summary>Puts the texts of an event in the pack, or in a block of their own.</summary>
    internal static PackedText Write(LogPack? pack, string raw, string message, string? exception, IReadOnlyList<KeyValuePair<string, string>> properties)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(properties);
        var writer = PackWriter.Mine;
        writer.Start();
        writer.Add(raw);
        writer.Add(message);
        writer.Add(exception ?? string.Empty);
        for (var i = 0; i < properties.Count; i++)
        {
            writer.Add(properties[i].Value);
        }

        var length = writer.Finish();
        if (pack is null)
        {
            var own = new byte[length];
            writer.CopyTo(own);
            return new(own, 0, NamesOf(properties));
        }

        if (pack._block.Length - pack._used < length)
        {
            pack._block = new byte[Math.Max(pack._next, length)];
            pack._next = Math.Min(pack._next * 2, LargestBlock);
            pack._used = 0;
        }

        writer.CopyTo(pack._block.AsSpan(pack._used));
        pack._last = pack._used;
        pack._used += length;
        return new(pack._block, pack._last, pack.SameNames(properties));
    }

    /// <summary>Events of the same kind have properties with the same names: one list for all of them.</summary>
    private string[] SameNames(IReadOnlyList<KeyValuePair<string, string>> properties)
    {
        if (properties.Count == 0)
        {
            return [];
        }

        var hash = default(HashCode);
        for (var i = 0; i < properties.Count; i++)
        {
            hash.Add(properties[i].Key, StringComparer.Ordinal);
        }

        ref var names = ref CollectionsMarshal.GetValueRefOrAddDefault(_names, hash.ToHashCode(), out _);
        if (names is null || !IsSame(names, properties))
        {
            names = NamesOf(properties);
            for (var i = 0; i < names.Length; i++)
            {
                names[i] = Once(names[i]);
            }
        }

        var same = names;
        if (_names.Count > 10_000)
        {
            _names.Clear(); // A log whose events have names of their own.
        }

        return same;
    }

    private static bool IsSame(string[] names, IReadOnlyList<KeyValuePair<string, string>> properties)
    {
        if (names.Length != properties.Count)
        {
            return false;
        }

        for (var i = 0; i < names.Length; i++)
        {
            if (names[i] != properties[i].Key)
            {
                return false;
            }
        }

        return true;
    }

    private static string[] NamesOf(IReadOnlyList<KeyValuePair<string, string>> properties) => properties.Count == 0 ? [] : [.. properties.Select(p => p.Key)];
}

/// <summary>
/// The texts of one event in a block. First comes a list of numbers: how long the list is, and where each text starts in
/// the bytes after it and its length; then the bytes.
/// </summary>
internal readonly record struct PackedText(byte[] Block, int Start, string[] Names)
{
    // Longer texts than this are rare: the memory to read them isn't kept.
    private const int LargestBuffer = 64 * 1024;

    [ThreadStatic]
    private static char[]? s_buffer;

    public bool IsAt(byte[] block, int start) => ReferenceEquals(Block, block) && Start == start;

    public ReadOnlySpan<byte> Bytes(int index)
    {
        var at = Start;
        var size = Number(ref at);
        var texts = at + size;
        for (; index > 0; index--)
        {
            _ = Number(ref at);
            _ = Number(ref at);
        }

        var start = Number(ref at);
        return Block.AsSpan(texts + start, Number(ref at));
    }

    public string Read(int index) => Encoding.UTF8.GetString(Bytes(index));

    /// <summary>The text without a string for it: only good until the next call on the same thread.</summary>
    public ReadOnlySpan<char> Chars(int index)
    {
        var bytes = Bytes(index);
        if (bytes.Length > LargestBuffer)
        {
            return Encoding.UTF8.GetString(bytes);
        }

        // UTF-8 never has fewer bytes than UTF-16 has characters.
        var buffer = s_buffer;
        if (buffer is null || buffer.Length < bytes.Length)
        {
            s_buffer = buffer = new char[Math.Max(bytes.Length, 1024)];
        }

        return buffer.AsSpan(0, Encoding.UTF8.GetChars(bytes, buffer));
    }

    private int Number(ref int at)
    {
        var value = 0;
        for (var shift = 0; ; shift += 7)
        {
            var b = Block[at++];
            value |= (b & 0x7F) << shift;
            if (b < 0x80)
            {
                return value;
            }
        }
    }
}

/// <summary>Lays out the texts of one event, before they go in a block.</summary>
internal sealed class PackWriter
{
    private const int LargestKept = 1024 * 1024;

    [ThreadStatic]
    private static PackWriter? s_mine;

    private readonly List<(int Start, int Length)> _places = [];
    private byte[] _bytes = new byte[1024];
    private byte[] _numbers = new byte[64];
    private int _length;
    private int _numbersLength;
    private int _list;

    /// <summary>The one of this thread.</summary>
    public static PackWriter Mine => s_mine ??= new();

    public void Start()
    {
        _places.Clear();
        _length = 0;
        if (_bytes.Length > LargestKept)
        {
            _bytes = new byte[1024];
        }
    }

    public void Add(string text)
    {
        var most = Encoding.UTF8.GetMaxByteCount(text.Length);
        if (_bytes.Length - _length < most)
        {
            Array.Resize(ref _bytes, Math.Max(_bytes.Length * 2, _length + most));
        }

        var written = Encoding.UTF8.GetBytes(text, _bytes.AsSpan(_length));
        var found = written == 0 ? 0 : _bytes.AsSpan(0, _length).IndexOf(_bytes.AsSpan(_length, written));
        _places.Add((found < 0 ? _length : found, written));
        _length += found < 0 ? written : 0;
    }

    /// <summary>All the texts were added; returns how many bytes they take.</summary>
    public int Finish()
    {
        _numbersLength = 0;
        if (_numbers.Length < (_places.Count * 10) + 5)
        {
            _numbers = new byte[(_places.Count * 10) + 5];
        }

        foreach (var (start, length) in _places)
        {
            Write(start);
            Write(length);
        }

        _list = _numbersLength;
        Write(_list); // Goes before the others, but is only known now.
        return _numbersLength + _length;

        void Write(int value)
        {
            for (; value >= 0x80; value >>= 7)
            {
                _numbers[_numbersLength++] = (byte)(value | 0x80);
            }

            _numbers[_numbersLength++] = (byte)value;
        }
    }

    public void CopyTo(Span<byte> block)
    {
        var numbers = _numbers.AsSpan(0, _numbersLength);
        numbers[_list..].CopyTo(block);
        numbers[.._list].CopyTo(block[(numbers.Length - _list)..]);
        _bytes.AsSpan(0, _length).CopyTo(block[numbers.Length..]);
    }
}
