using System.Text.Json;
using TgDisk.Engine;
using TgDisk.Presentation;

namespace TgDisk.Presentation.Tests;

public class BackupSupportTests
{
    [Fact]
    public void Normalize_FixesNames_DropsEmpty_AndKeepsNamesUnique()
    {
        var a = Guid.NewGuid();
        var res = BackupJobsNormalizer.Normalize([
            new BackupJob(a, @"D:\Docs", "My:Docs?"),
            new BackupJob(Guid.Empty, @"E:\Docs", @"My_Docs_"),     // normallashgach to'qnashadi → (2)
            new BackupJob(Guid.NewGuid(), "  ", "Bo'sh"),            // manba yo'q — tashlanadi
            new BackupJob(Guid.NewGuid(), @"F:\Rasmlar\", ""),       // nom bo'sh → papka nomidan
        ]);
        Assert.Equal(3, res.Length);
        Assert.Equal("My_Docs_", res[0].Target); Assert.Equal(a, res[0].Id);
        Assert.Equal("My_Docs_ (2)", res[1].Target); Assert.NotEqual(Guid.Empty, res[1].Id);
        Assert.Equal("Rasmlar", res[2].Target);
        Assert.Empty(BackupJobsNormalizer.Normalize(null));
    }

    [Fact]
    public void Config_RoundTrips_BackupJobs_ThroughJson()
    {
        var cfg = new AppConfig { BackupJobs = [new BackupJob(Guid.NewGuid(), @"D:\Docs", "Docs", MirrorDeletes: true)] }.Normalize();
        var back = JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(cfg))!.Normalize();
        Assert.Single(back.BackupJobs);
        Assert.Equal(cfg.BackupJobs[0], back.BackupJobs[0]);
        Assert.Empty(new AppConfig().Normalize().BackupJobs);
    }

    [Fact]
    public async Task Watcher_DebouncesManyPokes_IntoOneRun()
    {
        var id = Guid.NewGuid(); int runs = 0;
        using var w = new BackupWatcher([], _ => Interlocked.Increment(ref runs), TimeSpan.FromMilliseconds(400));
        for (int i = 0; i < 50; i++) w.Poke(id);               // tez ketma-ket (kutishsiz): taymer har safar qayta boshlanadi
        await Task.Delay(1500);
        Assert.Equal(1, runs);
        w.Poke(id); await Task.Delay(1500);
        Assert.Equal(2, runs);
    }

    [Fact]
    public void Watcher_SeesRealFileChanges()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bw-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        try
        {
            var id = Guid.NewGuid(); using var got = new ManualResetEventSlim();
            using var w = new BackupWatcher([new BackupJob(id, dir, "X")], i => { if (i == id) got.Set(); }, TimeSpan.FromMilliseconds(100));
            File.WriteAllText(Path.Combine(dir, "a.txt"), "1");
            Assert.True(got.Wait(TimeSpan.FromSeconds(5)));
        }
        finally { Directory.Delete(dir, true); }
    }
}
