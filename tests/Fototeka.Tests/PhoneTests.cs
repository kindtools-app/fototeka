using System.Diagnostics;
using Xunit.Abstractions;

namespace Fototeka.Tests;

/// <summary>
/// The connected phone read both ways — WPD (WpdSource, used for copy backups) and the Shell (MtpSource, used before
/// and still for move backups) — gives the same files, paths, sizes, dates (so the backup index keys match) and bytes.
/// Read only: the phone is listed and a few files are read into a temp folder. Runs only with FOTOTEKA_PHONE_TEST=1
/// and a phone connected in "File transfer" mode (unlocked).
/// </summary>
public class PhoneTests(ITestOutputHelper output)
{
    [Fact]
    public void Wpd_lists_and_reads_the_same_files_as_the_shell()
    {
        if (Environment.GetEnvironmentVariable("FOTOTEKA_PHONE_TEST") != "1") return;
        var phone = Sta.Run(MtpSource.ListDevices).FirstOrDefault() ?? throw new Exception("Brak telefonu w trybie przesyłania plików");
        var ct = CancellationToken.None;
        using var tmp = new TempDir();
        Sta.Run(() =>
        {
            using var wpd = new WpdSource(phone.Root);
            using var shell = new MtpSource(phone.Root);
            var sw = Stopwatch.StartNew();
            var a = wpd.Enumerate(BackupScope.All, ct).ToList();
            var tWpd = sw.Elapsed;
            sw.Restart();
            var b = shell.Enumerate(BackupScope.All, ct).ToList();
            output.WriteLine($"{phone.Name}: WPD {a.Count} plików w {tWpd.TotalSeconds:0.0} s, Shell {b.Count} w {sw.Elapsed.TotalSeconds:0.0} s");

            Assert.NotEmpty(a);
            Assert.Equal(b.Select(Backup.Key).Order(), a.Select(Backup.Key).Order());
            Assert.Equal(b.Select(f => (f.Rel, f.Name, f.Modified)).Order(), a.Select(f => (f.Rel, f.Name, f.Modified)).Order());

            // a few files read both ways: the same bytes
            foreach (var f in a.Where(f => f.Size is > 0 and < 20 << 20).Take(3))
            {
                var s = b.First(x => x.Rel == f.Rel);
                var p1 = Path.Combine(tmp.Path, "wpd-" + f.Name);
                var p2 = Path.Combine(tmp.Path, "shell-" + f.Name);
                wpd.CopyTo(f, p1, ct);
                shell.CopyTo(s, p2, ct);
                Assert.Equal(f.Size, new FileInfo(p1).Length);
                Assert.True(FileOps.SameContent(p1, p2), f.Rel);
            }

            // reading speed on one bigger video, both ways
            var big = a.Where(f => f.Size > 50 << 20).OrderBy(f => f.Size).FirstOrDefault();
            if (big == null) return;
            var mb = big.Size / 1048576.0;
            sw.Restart();
            wpd.CopyTo(big, Path.Combine(tmp.Path, "big-wpd"), ct);
            var w = sw.Elapsed.TotalSeconds;
            sw.Restart();
            shell.CopyTo(b.First(x => x.Rel == big.Rel), Path.Combine(tmp.Path, "big-shell"), ct);
            var s2 = sw.Elapsed.TotalSeconds;
            output.WriteLine($"odczyt {big.Name} ({mb:0} MB): WPD {mb / w:0.0} MB/s, Shell {mb / s2:0.0} MB/s");
            Assert.True(FileOps.SameContent(Path.Combine(tmp.Path, "big-wpd"), Path.Combine(tmp.Path, "big-shell")));
        });
    }
}
