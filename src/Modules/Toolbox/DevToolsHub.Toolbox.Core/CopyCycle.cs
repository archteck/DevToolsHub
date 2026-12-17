namespace DevToolsHub.Toolbox.Core;

public enum CopyPart
{
    Key,
    Value,
}

/// <summary>One thing to put on the clipboard: the key or the value of the setting at <see cref="Index"/>.</summary>
public sealed record CopyStep(int Index, CopyPart Part, string Text);

/// <summary>
/// Walks a list of settings key, value, key, value... so they can be pasted one by one into a grid
/// such as an Azure DevOps variable group. <see cref="Next"/> and <see cref="Previous"/> return what to copy.
/// </summary>
public sealed class CopyCycle
{
    private readonly IReadOnlyList<SettingEntry> _items;

    public CopyCycle(IReadOnlyList<SettingEntry> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items = items;
    }

    public int Count => _items.Count;

    /// <summary>-1 before the first copy, then 0 (first key), 1 (first value), 2 (second key)...</summary>
    public int Position { get; private set; } = -1;

    public CopyStep? Current => StepAt(Position);

    /// <summary>What <see cref="Next"/> will copy, or null when everything was copied.</summary>
    public CopyStep? Upcoming => StepAt(Position + 1);

    public bool IsDone => Count > 0 && Position >= (Count * 2) - 1;

    /// <summary>Moves on and returns the step to copy; null (and no move) after the last value.</summary>
    public CopyStep? Next()
    {
        var step = StepAt(Position + 1);
        if (step is not null)
        {
            Position++;
        }

        return step;
    }

    /// <summary>Goes back one step and returns it; the first key stays the first key.</summary>
    public CopyStep? Previous()
    {
        if (Count == 0)
        {
            return null;
        }

        Position = Math.Max(0, Position - 1);
        return StepAt(Position);
    }

    /// <summary>Jumps to the key or value of one setting and returns it.</summary>
    public CopyStep? MoveTo(int index, CopyPart part)
    {
        if (index < 0 || index >= Count)
        {
            return null;
        }

        Position = (index * 2) + (part == CopyPart.Value ? 1 : 0);
        return StepAt(Position);
    }

    public void Reset() => Position = -1;

    private CopyStep? StepAt(int position)
    {
        if (position < 0 || position >= Count * 2)
        {
            return null;
        }

        var item = _items[position / 2];
        return position % 2 == 0
            ? new CopyStep(position / 2, CopyPart.Key, item.Key)
            : new CopyStep(position / 2, CopyPart.Value, item.Value);
    }
}
