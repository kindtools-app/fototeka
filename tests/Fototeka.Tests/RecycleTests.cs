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
}
