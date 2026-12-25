using System.ComponentModel;

namespace DevToolsHub.Controls;

/// <summary>
/// Which column orders a table, and which way: the <see cref="SortTitle"/>s of its header change it. Without a column the
/// rows stay as they come, in the order that the tool finds best.
/// </summary>
/// <param name="changed">Fills the list again.</param>
public sealed class TableSort(Action changed) : INotifyPropertyChanged
{
    private const string Descending = " desc";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string? Column { get; private set; }

    public bool IsDescending { get; private set; }

    /// <summary>"opened desc", to keep it in the settings; null without a column.</summary>
    public string? Text => Column is null ? null : Column + (IsDescending ? Descending : string.Empty);

    /// <summary>Puts back what <see cref="Text"/> said, without filling the list.</summary>
    public void Restore(string? text)
    {
        IsDescending = text?.EndsWith(Descending, StringComparison.Ordinal) == true;
        Column = string.IsNullOrWhiteSpace(text) ? null : IsDescending ? text[..^Descending.Length] : text;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
    }

    /// <summary>A click on a title: ordered by it, then the other way round, then as it was before.</summary>
    public void Toggle(string column, bool descendsFirst)
    {
        (Column, IsDescending) = Column != column ? (column, descendsFirst)
            : IsDescending == descendsFirst ? (column, !descendsFirst) : (null, false);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
        changed();
    }

    /// <param name="key">What a row has in a column. Null for a column that isn't there any more: the rows stay as they come.</param>
    public IEnumerable<T> Order<T>(IEnumerable<T> rows, Func<T, string, IComparable?> key)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(key);
        return Column is not { } column ? rows
            : IsDescending ? rows.OrderByDescending(r => key(r, column), Comparer.Instance) : rows.OrderBy(r => key(r, column), Comparer.Instance);
    }

    private sealed class Comparer : IComparer<IComparable?>
    {
        public static readonly Comparer Instance = new();

        public int Compare(IComparable? x, IComparable? y) =>
            x is string a && y is string b ? string.Compare(a, b, StringComparison.OrdinalIgnoreCase) : Comparer<object?>.Default.Compare(x, y);
    }
}
