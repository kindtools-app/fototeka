using Xunit;

namespace Fototeka.Tests;

/// <summary>SaveWatch is one for the whole program: no other test may fail to save meanwhile.</summary>
[CollectionDefinition("SaveWatch", DisableParallelization = true)]
public class SaveWatchCollection;

/// <summary>Changes that could not be saved are kept, reported and saved later (SaveWatch.cs, 25.12.2026).</summary>
[Collection("SaveWatch")]
public class SaveWatchTests
{
    [Fact]
    public void Failed_save_is_reported_and_the_change_is_saved_later()
    {
        var dir = Directory.CreateTempSubdirectory("fototeka-zapis").FullName;
        var place = Path.Combine(dir, "dane");
        var seen = new List<string?>();
        void Note(SaveWatch.Problem? p) => seen.Add(p?.Reason);
        SaveWatch.Reset();
        SaveWatch.Changed += Note;
        try
        {
            var store = JsonStore.PathSet(Path.Combine(place, "favs.json"));
            File.WriteAllText(place, "plik w miejscu folderu"); // the folder can't be made: every save fails
            store.Update(s => s.Add("a.jpg"));
            store.Update(s => s.Add("b.jpg"));
            Assert.NotNull(SaveWatch.Now);
            Assert.Single(seen); // told once, not after every change
            Assert.NotNull(SaveWatch.RetryNow());

            File.Delete(place);
            Assert.Null(SaveWatch.RetryNow());
            Assert.Equal(2, seen.Count);
            Assert.Null(seen[1]);
            Assert.Equal(["a.jpg", "b.jpg"], JsonStore.PathSet(Path.Combine(place, "favs.json")).Read(s => s.Order().ToList()));
        }
        finally { SaveWatch.Changed -= Note; SaveWatch.Reset(); Directory.Delete(dir, true); }
    }

    [Fact]
    public void One_file_that_still_fails_does_not_keep_the_others_unsaved()
    {
        var dir = Directory.CreateTempSubdirectory("fototeka-zapis").FullName;
        string first = Path.Combine(dir, "pierwszy"), second = Path.Combine(dir, "drugi");
        SaveWatch.Reset();
        try
        {
            JsonStore<HashSet<string>> a = JsonStore.PathSet(Path.Combine(first, "favs.json")), b = JsonStore.PathSet(Path.Combine(second, "other.json"));
            File.WriteAllText(first, "");
            File.WriteAllText(second, "");
            a.Update(s => s.Add("a.jpg"));
            b.Update(s => s.Add("b.jpg"));
            File.Delete(second); // only the second one can be saved now

            Assert.NotNull(SaveWatch.RetryNow());
            Assert.True(File.Exists(Path.Combine(second, "other.json")));
        }
        finally { SaveWatch.Reset(); Directory.Delete(dir, true); }
    }

    [Fact]
    public void Reasons()
    {
        Assert.Equal("full", SaveWatch.ReasonOf(new IOException("", unchecked((int)0x80070070))));
        Assert.Equal("denied", SaveWatch.ReasonOf(new UnauthorizedAccessException()));
        Assert.Equal("other", SaveWatch.ReasonOf(new IOException("held")));
    }
}
