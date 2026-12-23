using System.Globalization;

namespace DevToolsHub.Controls;

/// <summary>
/// The widths of a table's columns, shared by its <see cref="TableHeader"/> and its <see cref="TableRow"/>s. A column is
/// <c>84</c> (pixels), <c>*</c> or <c>2*</c> (a share of what is left), or <c>auto</c> (as wide as its longest text), and
/// may have limits after a colon: <c>*:180</c> is never narrower than 180, <c>auto:60-320</c> starts between 60 and 320.
/// A width the user set wins over all of them. What doesn't fit scrolls: no column is squeezed below its text.
/// </summary>
public sealed class TableLayout
{
    /// <summary>The room between the text of a column and the next one.</summary>
    internal const double Gap = 12;

    internal const double SmallestColumn = 36;
    internal const double WidestColumn = 1600;

    private readonly List<Column> _columns = [];
    private readonly List<double?> _saved = [];
    private double _available;

    public event EventHandler? Changed;

    public int Count => _columns.Count;

    public double Total { get; private set; }

    /// <summary>The room for the columns in the part of the list that is in view.</summary>
    public double Available
    {
        get => _available;
        set
        {
            if (Math.Abs(_available - value) > 0.5)
            {
                _available = value;
                Resolve();
            }
        }
    }

    /// <summary>Raised when the table moved sideways.</summary>
    public event EventHandler? Scrolled;

    /// <summary>How far the table is scrolled sideways.</summary>
    public double ScrollX { get; private set; }

    /// <summary>The first columns that stay in view when the table scrolls sideways.</summary>
    public int Pinned { get; set; }

    /// <summary>The width that stays in view: none when it would leave too little room for the rest.</summary>
    public double PinnedWidth => Left(Pinned) is var width && width <= _available * 0.7 ? width : 0;

    public void ScrollTo(double x)
    {
        if (x != ScrollX)
        {
            ScrollX = x;
            Scrolled?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Reads the columns; the last <paramref name="repeat"/> ones are all like <paramref name="repeated"/>.</summary>
    public void Define(string columns, string? repeated = null, int repeat = 0)
    {
        ArgumentNullException.ThrowIfNull(columns);
        _columns.Clear();
        foreach (var part in columns.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            _columns.Add(Parse(part));
        }

        for (var i = 0; i < repeat && repeated is not null; i++)
        {
            _columns.Add(Parse(repeated));
        }

        ApplySaved();
        Resolve();
    }

    public double Width(int column) => column >= 0 && column < _columns.Count ? _columns[column].Width : 0;

    /// <summary>Where a column starts, from the start of the first one.</summary>
    public double Left(int column)
    {
        double left = 0;
        for (var i = 0; i < column && i < _columns.Count; i++)
        {
            left += _columns[i].Width;
        }

        return left;
    }

    /// <summary>True when the width of the column comes from its text.</summary>
    public bool FollowsText(int column) =>
        column >= 0 && column < _columns.Count && _columns[column] is { Kind: ColumnKind.Auto, User: null };

    /// <summary>A cell says how wide its text is; the column only grows, so scrolling doesn't make it jump back and forth.</summary>
    public void Report(int column, double text)
    {
        if (column < 0 || column >= _columns.Count || text <= _columns[column].Text + 0.5)
        {
            return;
        }

        _columns[column].Text = text;
        Resolve();
    }

    /// <summary>Forgets how wide the texts were: the list shows something else.</summary>
    public void ForgetText()
    {
        foreach (var column in _columns)
        {
            column.Text = 0;
        }

        Resolve();
    }

    /// <summary>
    /// The user sets a width. The columns before it that share what is left stay as they are, so the border follows the
    /// pointer; the ones after it still take what is left.
    /// </summary>
    public void SetWidth(int column, double width)
    {
        if (column < 0 || column >= _columns.Count)
        {
            return;
        }

        for (var i = 0; i < column; i++)
        {
            if (_columns[i] is { Kind: ColumnKind.Star, User: null } star)
            {
                star.User = star.Width;
            }
        }

        _columns[column].User = Math.Clamp(width, SmallestColumn, WidestColumn);
        Resolve();
    }

    /// <summary>Back to the first widths.</summary>
    public void Reset()
    {
        _saved.Clear();
        foreach (var column in _columns)
        {
            column.User = null;
        }

        Resolve();
    }

    /// <summary>The widths the user set, by position: "260,,84". Empty when there is none.</summary>
    public string Write()
    {
        // A table with fewer columns than last time (one environment less) keeps the widths of the others.
        for (var i = 0; i < _columns.Count; i++)
        {
            if (i < _saved.Count)
            {
                _saved[i] = _columns[i].User;
            }
            else
            {
                _saved.Add(_columns[i].User);
            }
        }

        return _saved.TrueForAll(w => w is null)
            ? string.Empty
            : string.Join(',', _saved.Select(w => w is { } width ? Math.Round(width).ToString(CultureInfo.InvariantCulture) : string.Empty));
    }

    /// <summary>Takes the widths of <see cref="Write"/>; what isn't a width (a file edited by hand) is left out.</summary>
    public void Read(string? widths)
    {
        _saved.Clear();
        if (!string.IsNullOrEmpty(widths))
        {
            _saved.AddRange(widths.Split(',').Select(w =>
                double.TryParse(w, NumberStyles.Float, CultureInfo.InvariantCulture, out var width) && double.IsFinite(width) && width > 0
                    ? Math.Clamp(width, SmallestColumn, WidestColumn)
                    : (double?)null));
        }

        ApplySaved();
        Resolve();
    }

    private void ApplySaved()
    {
        for (var i = 0; i < _columns.Count; i++)
        {
            _columns[i].User = i < _saved.Count ? _saved[i] : null;
        }
    }

    private void Resolve()
    {
        double used = 0, shares = 0;
        foreach (var column in _columns)
        {
            column.Next = column.User ?? column.Kind switch
            {
                ColumnKind.Auto => Math.Clamp(Math.Ceiling(column.Text), column.Min, column.Max),
                ColumnKind.Pixel => column.Value,
                _ => -1,
            };
            if (column.Next >= 0)
            {
                used += column.Next;
            }
            else
            {
                shares += column.Value;
            }
        }

        // The shares: one that would be under its minimum takes the minimum, and the others share the rest.
        var left = _available - used;
        for (var again = true; again && shares > 0;)
        {
            again = false;
            foreach (var column in _columns)
            {
                if (column.Next < 0 && left * column.Value / shares < column.Min)
                {
                    column.Next = column.Min;
                    left -= column.Min;
                    shares -= column.Value;
                    again = true;
                    break;
                }
            }
        }

        var changed = false;
        double total = 0;
        foreach (var column in _columns)
        {
            var width = column.Next < 0 ? Math.Floor(left * column.Value / shares) : column.Next;
            changed |= Math.Abs(width - column.Width) > 0.1;
            column.Width = width;
            total += width;
        }

        if (changed || Math.Abs(total - Total) > 0.1)
        {
            Total = total;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private static Column Parse(string text)
    {
        var parts = text.Split(':', 2);
        var size = parts[0].Trim();
        double min = 0, max = WidestColumn;
        if (parts.Length == 2)
        {
            var limits = parts[1].Split('-', 2);
            min = Number(limits[0]);
            max = limits.Length == 2 ? Number(limits[1]) : max;
        }

        if (size.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            return new Column { Kind = ColumnKind.Auto, Min = Math.Max(min, SmallestColumn), Max = max };
        }

        return size.EndsWith('*')
            ? new Column { Kind = ColumnKind.Star, Value = size.Length == 1 ? 1 : Number(size[..^1]), Min = Math.Max(min, 120), Max = max }
            : new Column { Kind = ColumnKind.Pixel, Value = Number(size), Max = max };
    }

    private static double Number(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    private enum ColumnKind
    {
        Pixel,
        Auto,
        Star,
    }

    private sealed class Column
    {
        public ColumnKind Kind { get; init; }

        public double Value { get; init; }

        public double Min { get; init; }

        public double Max { get; init; }

        public double? User { get; set; }

        public double Text { get; set; }

        public double Next { get; set; }

        public double Width { get; set; }
    }
}
