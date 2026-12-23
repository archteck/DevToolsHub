using DevToolsHub.Controls;

namespace DevToolsHub.Tests;

/// <summary>1.37: columns that can be dragged, and long texts that can always be read whole.</summary>
public sealed class HubV137Tests
{
    [Fact]
    public void Columns_follow_their_text_and_share_what_is_left()
    {
        var layout = New("36,*:200,auto:70-340", 600);
        Assert.Equal([36, 494, 70], Widths(layout));

        layout.Report(2, 181.4);
        Assert.Equal([36, 382, 182], Widths(layout));

        // Only grows, up to its limit, and what the others need stays.
        layout.Report(2, 90);
        Assert.Equal(182, layout.Width(2));
        layout.Report(2, 900);
        Assert.Equal([36, 224, 340], Widths(layout));

        layout.ForgetText();
        Assert.Equal([36, 494, 70], Widths(layout));
    }

    [Fact]
    public void A_table_wider_than_its_pane_scrolls_instead_of_squeezing_the_text()
    {
        var layout = New("*:220,2*:200,auto:90-300", 400);
        layout.Report(2, 260);
        Assert.Equal([220, 200, 260], Widths(layout));
        Assert.Equal(680, layout.Total);

        layout.Available = 1000;
        Assert.Equal([246, 493, 260], Widths(layout).Select(Math.Floor));
        Assert.True(layout.Total <= 1000);
    }

    [Fact]
    public void The_border_follows_the_pointer_and_the_widths_come_back()
    {
        var layout = New("*:150,auto:70-340,*:150", 800);
        layout.Report(1, 100);
        Assert.Equal([350, 100, 350], Widths(layout));

        // The one before stays where it is: only what comes after gives room.
        layout.SetWidth(1, 300);
        Assert.Equal([350, 300, 150], Widths(layout));
        layout.SetWidth(1, 2);
        Assert.Equal(TableLayout.SmallestColumn, layout.Width(1));
        layout.SetWidth(1, 210.6);
        layout.SetWidth(9, 100);
        Assert.Equal("350,211,", layout.Write());

        var next = New("*:150,auto:70-340,*:150", 800);
        next.Read(layout.Write());
        Assert.Equal([350, 211, 239], Widths(next));
        Assert.False(next.FollowsText(1));

        next.Reset();
        Assert.Equal(string.Empty, next.Write());
        Assert.True(next.FollowsText(1));
    }

    [Fact]
    public void A_table_with_fewer_columns_keeps_the_widths_of_the_others()
    {
        var layout = New("auto:200-440", 900, "auto:110-300", 3);
        layout.SetWidth(3, 250);
        layout.Define("auto:200-440", "auto:110-300", 1);
        Assert.Equal(2, layout.Count);
        layout.Read(layout.Write());
        layout.Define("auto:200-440", "auto:110-300", 3);
        Assert.Equal(4, layout.Count);

        var other = New("auto:200-440", 900, "auto:110-300", 1);
        other.Read(",,,250");
        other.SetWidth(1, 130);
        Assert.Equal(",130,,250", other.Write());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("wide,NaN,-4")]
    [InlineData("0,Infinity,")]
    public void Widths_that_make_no_sense_are_left_out(string? saved)
    {
        var layout = New("*:150,auto:70-340", 500);
        layout.Read(saved);
        Assert.Equal([430, 70], Widths(layout));
        Assert.Equal(string.Empty, layout.Write());
    }

    [Fact]
    public void The_name_stays_in_view_unless_it_takes_the_whole_pane()
    {
        var layout = New("36,*:200,auto:300-400,auto:300-400", 500);
        layout.Pinned = 2;
        Assert.Equal(236, layout.PinnedWidth);

        var moves = 0;
        layout.Scrolled += (_, _) => moves++;
        layout.ScrollTo(40);
        layout.ScrollTo(40);
        Assert.Equal(1, moves);

        layout.Available = 300;
        Assert.Equal(0, layout.PinnedWidth);
    }

    [Theory]
    [InlineData("Orders:Retry:Max", false, "Orders:|Retry:|Max")]
    [InlineData("/api/v3/{id}", false, "/api/|v3/{id}")]
    [InlineData("feature/12-fix", false, "feature/|12-|fix")]
    [InlineData("AddTrackingEvents", false, "AddTrackingEvents")]
    [InlineData("AddTrackingEvents", true, "Add|Tracking|Events")]
    [InlineData("API_KEY", true, "API_|KEY")]
    [InlineData("", true, "")]
    [InlineData(null, true, null)]
    public void Long_names_break_where_they_read_well(string? text, bool words, string? expected) =>
        Assert.Equal(expected, Breaks.Insert(text, words)?.Replace('\u200B', '|'));

    [Fact]
    public void A_cut_text_shows_whole_without_hiding_what_the_control_says()
    {
        Assert.Equal("a long text", FullText.TipFor("a long text", null));
        Assert.Equal("a long text\nOpens it", FullText.TipFor("a long text", "Opens it"));
        Assert.Null(FullText.TipFor("a long text", "It is a long text."));
        Assert.Null(FullText.TipFor("a long text", new object()));
    }

    [Fact]
    public void Widths_are_kept_with_the_ones_of_the_panes()
    {
        const string key = "table:HubV137Tests";
        var changes = 0;
        void Count(object? sender, EventArgs e) => changes++;
        PaneSplitter.SizesChanged += Count;
        try
        {
            PaneSplitter.Remember(key, string.Empty);
            Assert.Equal(0, changes);
            PaneSplitter.Remember(key, "120,");
            PaneSplitter.Remember(key, "120,");
            Assert.Equal(1, changes);
            Assert.Equal("120,", PaneSplitter.Sizes[key]);
            PaneSplitter.Remember(key, string.Empty);
            Assert.Equal(2, changes);
            Assert.False(PaneSplitter.Sizes.ContainsKey(key));
        }
        finally
        {
            PaneSplitter.SizesChanged -= Count;
        }
    }

    private static TableLayout New(string columns, double available, string? repeated = null, int repeat = 0)
    {
        var layout = new TableLayout();
        layout.Define(columns, repeated, repeat);
        layout.Available = available;
        return layout;
    }

    private static IEnumerable<double> Widths(TableLayout layout) => Enumerable.Range(0, layout.Count).Select(layout.Width);
}
