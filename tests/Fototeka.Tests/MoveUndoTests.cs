namespace Fototeka.Tests;

/// <summary>What "Cofnij" remembers after duplicates were moved: the newest move, once.</summary>
public class MoveUndoTests
{
    static List<(string From, string To)> Move(string name) => [($@"D:\a\{name}", $@"D:\duplicates\{name}")];

    [Fact]
    public void A_move_can_be_taken_back_once()
    {
        var undo = new MoveUndo();
        var token = undo.Remember(Move("1.jpg"));
        Assert.Equal(Move("1.jpg"), undo.Take(token));
        Assert.Null(undo.Take(token));
    }

    [Fact]
    public void Only_the_newest_move_can_be_taken_back()
    {
        var undo = new MoveUndo();
        var old = undo.Remember(Move("1.jpg"));
        var newest = undo.Remember(Move("2.jpg"));
        Assert.Null(undo.Take(old)); // and it does not use up the newest one
        Assert.Equal(Move("2.jpg"), undo.Take(newest));
    }

    [Fact]
    public void A_missing_or_unknown_token_takes_nothing()
    {
        var undo = new MoveUndo();
        Assert.Null(undo.Take(null)); // nothing was moved yet
        var token = undo.Remember(Move("1.jpg"));
        Assert.Null(undo.Take(null));
        Assert.Null(undo.Take("x"));
        Assert.NotNull(undo.Take(token));
    }

    [Fact]
    public void A_move_of_no_files_leaves_the_previous_one_to_be_undone()
    {
        var undo = new MoveUndo();
        var token = undo.Remember(Move("1.jpg"));
        Assert.Null(undo.Remember([]));
        Assert.NotNull(undo.Take(token));
    }
}
