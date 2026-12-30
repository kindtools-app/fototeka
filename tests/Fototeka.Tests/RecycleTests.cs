using Xunit;

namespace Fototeka.Tests;

/// <summary>One file that can't go to the Recycle Bin must not keep the others (FileOps.RecycleEach, 25.12.2026).</summary>
public class RecycleTests
{
    static string Long(string name) => @"D:\" + new string('a', 270) + @"\" + name;

    [Fact]
    public void Path_too_long_is_reported_and_never_sent()
    {
        var sent = new List<string>();
        var failed = FileOps.RecycleEach([@"D:\1.jpg", Long("2.jpg"), @"D:\3.jpg"], sent.AddRange);
        Assert.Equal([@"D:\1.jpg", @"D:\3.jpg"], sent);
        Assert.Equal([Long("2.jpg")], failed.Keys);
        Assert.Contains("259", failed.Values.Single());
    }

    [Fact]
    public void Longest_allowed_path_is_sent()
    {
        var sent = new List<string>();
        var path = @"D:\" + new string('a', FileOps.MaxBinPath - 3);
        Assert.Empty(FileOps.RecycleEach([path], sent.AddRange));
        Assert.Equal([path], sent);
        Assert.Single(FileOps.RecycleEach([path + "a"], sent.AddRange));
        Assert.Single(sent);
    }

    [Fact]
    public void After_a_failed_list_the_files_go_one_by_one()
    {
        var dir = Directory.CreateTempSubdirectory("fototeka-kosz").FullName;
        try
        {
            var files = new[] { "a.jpg", "zajety.jpg", "c.jpg" }.Select(n => Path.Combine(dir, n)).ToList();
            foreach (var f in files) File.WriteAllText(f, "x");
            var failed = FileOps.RecycleEach(files, list =>
            {
                if (list.Any(f => f.EndsWith("zajety.jpg"))) throw new IOException("zajęty");
                foreach (var f in list) File.Delete(f);
            });
            Assert.Equal([files[1]], failed.Keys);
            Assert.Equal("zajęty", failed[files[1]]);
            Assert.Equal([files[1]], Directory.GetFiles(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void After_the_users_no_nothing_is_asked_again()
    {
        int asked = 0;
        var failed = FileOps.RecycleEach([@"D:\1.jpg", @"D:\2.jpg"], _ => { asked++; throw new FileOps.RecycleAbortedException("nie"); });
        Assert.Equal(1, asked);
        Assert.Equal(2, failed.Count);
    }

    static List<string> Names(int n, string root = @"C:\") => [.. Enumerable.Range(0, n).Select(i => $"{root}{i}.jpg")];

    [Fact]
    public void Many_files_go_in_parts_and_every_one_is_told_about()
    {
        var sent = new List<int>();
        var told = new List<string>();
        var files = Names(1000);
        FileOps.RecycleInParts(files, _ => { }, (part, why) => { Assert.Empty(why); told.AddRange(part); }, default, l => sent.Add(l.Count), _ => true);
        Assert.Equal(files, told);
        Assert.Equal(1000, sent.Sum());
        Assert.True(sent.Count > 4, $"{sent.Count} parts");  // progress, not one long silence
        Assert.True(sent.Max() <= 200);
    }

    [Fact]
    public void Without_a_recycle_bin_windows_asks_once()
    {
        var sent = new List<int>();
        FileOps.RecycleInParts([.. Names(500, @"N:\"), .. Names(30)], _ => { }, (_, _) => { }, default, l => sent.Add(l.Count), root => root == @"C:\");
        Assert.Equal(500, sent[^1]);                         // the drive without it: last and as one list
        Assert.Equal(530, sent.Sum());
    }

    [Fact]
    public void Stopping_leaves_the_rest_untouched()
    {
        using var stop = new CancellationTokenSource();
        var sent = new List<string>();
        FileOps.RecycleInParts([.. Names(500), .. Names(5, @"N:\")], _ => { }, (_, _) => stop.Cancel(), stop.Token, sent.AddRange, root => root == @"C:\");
        Assert.Equal(20, sent.Count);
    }

    [Fact]
    public void After_the_users_no_the_other_parts_are_not_sent()
    {
        int asked = 0;
        var failed = new List<string>();
        var files = Names(500).Concat(Names(5, @"N:\")).ToList();
        FileOps.RecycleInParts(files, _ => { }, (_, why) => failed.AddRange(why.Keys), default,
            _ => { asked++; throw new FileOps.RecycleAbortedException("nie"); }, root => root == @"C:\");
        Assert.Equal(1, asked);
        Assert.Equal(files, failed);
    }
}
