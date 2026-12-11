namespace Fototeka.Tests;

/// <summary>The user's own "Inne" category (Others.cs).</summary>
public class OtherTests
{
    static Photo P(string path) =>
        new(0, path, Path.GetFileName(path), Path.GetDirectoryName(path)!, false, new Meta(1, 1, null, null, null, "Canon", 1, 0, 0));

    [Fact]
    public void Inne_is_kept_across_restarts_and_follows_moved_files()
    {
        using var data = new TempDir();
        var receipt = P(@"C:\x\rachunek.jpg");
        var lib = new Library(data.Path);
        Assert.False(lib.IsOther(receipt));
        lib.SetOther([receipt], true);
        Assert.True(new Library(data.Path).IsOther(receipt)); // saved

        lib.MovedFile(receipt.Path, @"C:\y\rachunek.jpg");    // moved by the app: stays in "Inne"
        var again = new Library(data.Path);
        Assert.False(again.IsOther(receipt));
        Assert.True(again.IsOther(P(@"C:\y\rachunek.jpg")));

        again.SetOther([P(@"C:\y\rachunek.jpg")], false);
        Assert.False(new Library(data.Path).IsOther(P(@"C:\y\rachunek.jpg")));
    }
}
