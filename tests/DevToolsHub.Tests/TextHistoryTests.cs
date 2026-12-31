using DevToolsHub.Toolbox.Core;
using DevToolsHub.Toolbox.UI.ViewModels;

namespace DevToolsHub.Tests;

/// <summary>Undo and redo in Text and lists, of what is typed and of what the buttons do.</summary>
public sealed class TextHistoryTests
{
    private static void TypeKeys(TextHistory history, string text, string before = "")
    {
        for (var i = 1; i <= text.Length; i++)
        {
            history.Type(before + text[..i]);
        }
    }

    [Fact]
    public void Typing_goes_back_a_word_at_a_time()
    {
        var history = new TextHistory();
        TypeKeys(history, "one two\nthree");
        Assert.Equal(new RestoredText("one two\n", 8), history.Undo());
        Assert.Equal(new RestoredText("one ", 4), history.Undo());
        Assert.Equal(new RestoredText(string.Empty, 0), history.Undo());
        Assert.Null(history.Undo());
        Assert.Equal("one ", history.Redo()?.Text);
        Assert.Equal("one two\n", history.Redo()?.Text);
        Assert.Equal("one two\nthree", history.Redo()?.Text);
        Assert.Null(history.Redo());
    }

    [Fact]
    public void Deleting_with_either_key_is_one_step()
    {
        var history = new TextHistory();
        history.Replace("abcdef");
        history.Type("abcde");
        history.Type("abcd");
        history.Type("bcd");
        history.Type("cd");
        Assert.Equal(new RestoredText("abcd", 2), history.Undo());
        Assert.Equal(new RestoredText("abcdef", 6), history.Undo());
    }

    [Fact]
    public void Typing_after_an_undo_forgets_the_redo_and_is_its_own_step()
    {
        var history = new TextHistory();
        TypeKeys(history, "one two");
        history.Undo();
        history.Type("one x");
        Assert.False(history.CanRedo);
        Assert.Equal("one ", history.Undo()?.Text);
    }

    [Fact]
    public void An_emoji_is_never_cut_in_half()
    {
        var history = new TextHistory();
        history.Type("😀");
        history.Type("😁");
        Assert.Equal(new RestoredText("😀", 2), history.Undo());
        Assert.Equal(new RestoredText("😁", 2), history.Redo());
    }

    [Fact]
    public void Old_steps_are_forgotten_when_there_are_too_many()
    {
        var history = new TextHistory();
        for (var i = 1; i <= 600; i++)
        {
            history.Replace($"text {i}");
        }

        var steps = 0;
        while (history.Undo() is not null)
        {
            steps++;
        }

        Assert.Equal(500, steps);

        var big = new TextHistory();
        big.Replace(new string('a', 15_000_000));
        big.Replace(new string('b', 15_000_000));
        Assert.StartsWith("a", big.Undo()?.Text, StringComparison.Ordinal);
        Assert.False(big.CanUndo);
    }

    [Fact]
    public void Each_button_is_a_step_and_so_is_what_was_typed_before()
    {
        var tool = new TextToolsViewModel(TestHost.Memory());
        Assert.False(tool.UndoCommand.CanExecute(null));
        tool.Text = "beta one\nalpha two";
        tool.ToCaseCommand.Execute(tool.Cases.Single(c => c.Case is TextCase.Upper));
        tool.LinesCommand.Execute("SortAscending");
        Assert.Equal("ALPHA TWO\nBETA ONE", tool.Text);

        tool.UndoCommand.Execute(null);
        Assert.Equal("BETA ONE\nALPHA TWO", tool.Text);
        tool.UndoCommand.Execute(null);
        Assert.Equal(("beta one\nalpha two", 18), (tool.Text, tool.Caret));
        Assert.StartsWith("18 characters", tool.Stats, StringComparison.Ordinal);
        tool.RedoCommand.Execute(null);
        tool.RedoCommand.Execute(null);
        Assert.Equal("ALPHA TWO\nBETA ONE", tool.Text);
        Assert.False(tool.RedoCommand.CanExecute(null));

        tool.LoadExample();
        tool.UndoCommand.Execute(null);
        Assert.Equal("ALPHA TWO\nBETA ONE", tool.Text);
    }

    [Fact]
    public void A_button_that_changes_nothing_to_see_is_not_a_step()
    {
        var tool = new TextToolsViewModel(TestHost.Memory());
        tool.Text = "a\r\nb";
        tool.LinesCommand.Execute("Trim");
        tool.LinesCommand.Execute("SortAscending");
        Assert.Equal("a\r\nb", tool.Text);
        tool.UndoCommand.Execute(null);
        Assert.Equal(string.Empty, tool.Text);
        Assert.False(tool.UndoCommand.CanExecute(null));
    }
}
