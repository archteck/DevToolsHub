namespace DevToolsHub.Toolbox.Core;

/// <summary>The text after an undo or a redo, and where the caret goes in it: the end of what came back.</summary>
public sealed record RestoredText(string Text, int Caret);

/// <summary>
/// Undo and redo of a text that is both typed and changed as a whole by commands. Only what changed is kept, and what
/// is typed goes back a word at a time.
/// </summary>
public sealed class TextHistory
{
    private const int MaxSteps = 500;

    /// <summary>In characters. The last step is always kept, however long it is.</summary>
    private const int MaxSize = 20_000_000;

    private readonly LinkedList<Step> _undo = new();
    private readonly Stack<Step> _redo = new();
    private string _text = string.Empty;
    private long _size;
    private bool _typing;

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    /// <summary>The text was typed in, or a piece of it deleted or pasted.</summary>
    public void Type(string text) => Add(text, typed: true);

    /// <summary>A command changed the text: always a step of its own.</summary>
    public void Replace(string text) => Add(text, typed: false);

    public RestoredText? Undo()
    {
        if (_undo.Last is not { } last)
        {
            return null;
        }

        var step = last.Value;
        _undo.RemoveLast();
        _size -= step.Size;
        _redo.Push(step);
        return Put(step.Start, step.Inserted, step.Removed);
    }

    public RestoredText? Redo()
    {
        if (!_redo.TryPop(out var step))
        {
            return null;
        }

        _undo.AddLast(step);
        _size += step.Size;
        return Put(step.Start, step.Removed, step.Inserted);
    }

    private RestoredText Put(int start, string old, string text)
    {
        _typing = false;
        _text = string.Concat(_text.AsSpan(0, start), text, _text.AsSpan(start + old.Length));
        return new RestoredText(_text, start + text.Length);
    }

    private void Add(string text, bool typed)
    {
        if (text == _text)
        {
            return;
        }

        var step = Difference(_text, text);
        _text = text;
        _redo.Clear();
        if (typed && _typing && _undo.Last is { } last && Join(last.Value, step) is { } joined)
        {
            _size += joined.Size - last.Value.Size;
            last.Value = joined;
        }
        else
        {
            _undo.AddLast(step);
            _size += step.Size;
        }

        _typing = typed;
        while (_undo.Count > 1 && (_undo.Count > MaxSteps || _size > MaxSize))
        {
            _size -= _undo.First!.Value.Size;
            _undo.RemoveFirst();
        }
    }

    private static Step Difference(string before, string after)
    {
        var shortest = Math.Min(before.Length, after.Length);
        var start = before.AsSpan().CommonPrefixLength(after);
        if (start > 0 && char.IsHighSurrogate(before[start - 1]))
        {
            start--;
        }

        var end = 0;
        while (end < shortest - start && before[^(end + 1)] == after[^(end + 1)])
        {
            end++;
        }

        if (end > 0 && char.IsLowSurrogate(before[^end]))
        {
            end--;
        }

        return new Step(start, before[start..^end], after[start..^end]);
    }

    /// <summary>One step for two keys pressed one after the other, or null where the second begins another step.</summary>
    private static Step? Join(Step last, Step next)
    {
        if (next.Removed.Length == 0 && IsOneKey(next.Inserted) && last.Inserted.Length > 0 && next.Start == last.Start + last.Inserted.Length)
        {
            var newWord = char.IsWhiteSpace(last.Inserted[^1]) && !char.IsWhiteSpace(next.Inserted[0]);
            return newWord ? null : last with { Inserted = last.Inserted + next.Inserted };
        }

        if (next.Inserted.Length == 0 && last.Inserted.Length == 0 && IsOneKey(next.Removed))
        {
            // Backspace takes what is before the last one, Delete what is after it.
            if (next.Start + next.Removed.Length == last.Start)
            {
                return new Step(next.Start, next.Removed + last.Removed, string.Empty);
            }

            if (next.Start == last.Start)
            {
                return last with { Removed = last.Removed + next.Removed };
            }
        }

        return null;
    }

    private static bool IsOneKey(string text) => text.Length == 1 || text == "\r\n";

    private sealed record Step(int Start, string Removed, string Inserted)
    {
        public int Size => Removed.Length + Inserted.Length;
    }
}
