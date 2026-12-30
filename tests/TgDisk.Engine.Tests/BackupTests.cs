using System.Security.Cryptography;
using TgDisk.Core.Models;

namespace TgDisk.Engine.Tests;

public class BackupTests : IDisposable
{
    private readonly string _src = Path.Combine(Path.GetTempPath(), "bk-src-" + Guid.NewGuid().ToString("N"));
    private readonly string _state = Path.Combine(Path.GetTempPath(), "bk-st-" + Guid.NewGuid().ToString("N"));
    public BackupTests() { Directory.CreateDirectory(_src); Directory.CreateDirectory(_state); }
    public void Dispose() { try { Directory.Delete(_src, true); Directory.Delete(_state, true); } catch (IOException) { } }

    private static async Task WaitUploaded(Env e) { for (int i = 0; i < 500 && e.Engine.PendingUploads > 0; i++) await Task.Delay(20); Assert.Equal(0, e.Engine.PendingUploads); }

    [Fact]
    public async Task CopiesTree_ThenSecondRunIsNoop_AndChangedFileIsCopiedAgain()
    {
        await using var e = await Env.CreateAsync();
        var a = RandomNumberGenerator.GetBytes(3 * 1024 * 1024 + 5);
        File.WriteAllBytes(Path.Combine(_src, "a.bin"), a);
        Directory.CreateDirectory(Path.Combine(_src, "sub", "deep")); File.WriteAllText(Path.Combine(_src, "sub", "deep", "b.txt"), "salom");
        File.WriteAllBytes(Path.Combine(_src, "empty.dat"), []);
        File.WriteAllText(Path.Combine(_src, "~$lock.docx"), "x");              // chiqarish shabloni: zaxiralanmaydi
        e.Engine.Exclude = new ExcludeMatcher(["~$*"]);
        var job = new BackupJob(Guid.NewGuid(), _src, "Docs");
        var r = new BackupRunner(e.Engine, _state);

        var rep = await r.RunAsync(job);
        Assert.Equal(3, rep.Copied); Assert.Equal(1, rep.Skipped); Assert.Empty(rep.Errors);
        await WaitUploaded(e);
        var na = e.Engine.Stat(@"\Backup\Docs\a.bin")!;
        Assert.Equal(a, await e.ReadAllAsync(na.Id, a.Length));
        Assert.Equal(5, e.Engine.Stat(@"\Backup\Docs\sub\deep\b.txt")!.Size);
        Assert.NotNull(e.Engine.Stat(@"\Backup\Docs\empty.dat"));
        Assert.Null(e.Engine.Stat(@"\Backup\Docs\~$lock.docx"));

        var rep2 = await r.RunAsync(job);
        Assert.Equal(0, rep2.Copied); Assert.Equal(3, rep2.Unchanged);

        File.WriteAllText(Path.Combine(_src, "sub", "deep", "b.txt"), "yangi matn");
        var rep3 = await r.RunAsync(job);
        Assert.Equal(1, rep3.Copied);
        await WaitUploaded(e);
        var nb = e.Engine.Stat(@"\Backup\Docs\sub\deep\b.txt")!;
        Assert.Equal("yangi matn"u8.ToArray(), await e.ReadAllAsync(nb.Id, nb.Size));
        Assert.True(File.Exists(Path.Combine(_src, "a.bin")));                  // manba tegilmaydi
    }

    [Fact]
    public async Task Deletes_AreOnlyMirrored_WhenEnabled_AndGoToTrash()
    {
        await using var e = await Env.CreateAsync(retentionDays: 30);
        File.WriteAllText(Path.Combine(_src, "keep.txt"), "1"); File.WriteAllText(Path.Combine(_src, "gone.txt"), "2");
        Directory.CreateDirectory(Path.Combine(_src, "d")); File.WriteAllText(Path.Combine(_src, "d", "x.txt"), "3");
        var r = new BackupRunner(e.Engine, _state);
        var noMirror = new BackupJob(Guid.NewGuid(), _src, "B1", MirrorDeletes: false);
        await r.RunAsync(noMirror);
        File.Delete(Path.Combine(_src, "gone.txt"));
        await r.RunAsync(noMirror);
        Assert.NotNull(e.Engine.Stat(@"\Backup\B1\gone.txt"));                   // aks ettirish o'chiq — qoladi

        File.WriteAllText(Path.Combine(_src, "gone.txt"), "2");
        var mirror = new BackupJob(Guid.NewGuid(), _src, "B2", MirrorDeletes: true);
        await r.RunAsync(mirror);
        await WaitUploaded(e);
        File.Delete(Path.Combine(_src, "gone.txt")); File.Delete(Path.Combine(_src, "d", "x.txt")); Directory.Delete(Path.Combine(_src, "d"));
        var rep = await r.RunAsync(mirror);
        Assert.Equal(0, rep.Copied);
        Assert.Null(e.Engine.Stat(@"\Backup\B2\d"));                            // bo'sh papka ham ketdi
        Assert.NotNull(e.Engine.Stat(@"\Backup\B2\keep.txt"));
        Assert.Equal(2, rep.Deleted);
        Assert.Contains(e.Engine.GetTrash(), t => t.Name == "x.txt");           // savatda — tiklash mumkin
    }

    [Fact]
    public async Task MissingOrEmptySource_NeverDeletesBackup()
    {
        await using var e = await Env.CreateAsync();
        File.WriteAllText(Path.Combine(_src, "a.txt"), "1");
        var job = new BackupJob(Guid.NewGuid(), _src, "Safe", MirrorDeletes: true);
        var r = new BackupRunner(e.Engine, _state);
        await r.RunAsync(job);
        File.Delete(Path.Combine(_src, "a.txt"));                                // manba bo'sh qoldi (masalan, noto'g'ri papka/uzilgan disk)
        var rep = await r.RunAsync(job);
        Assert.True(rep.DeletesSkipped); Assert.Equal(0, rep.Deleted);
        Assert.NotNull(e.Engine.Stat(@"\Backup\Safe\a.txt"));
        Directory.Delete(_src, true);
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => r.RunAsync(job));
        Assert.NotNull(e.Engine.Stat(@"\Backup\Safe\a.txt"));
    }

    [Fact]
    public async Task LockedSource_IsSkippedWithError_AndNotMirroredAsDeleted()
    {
        await using var e = await Env.CreateAsync();
        var p = Path.Combine(_src, "busy.bin"); File.WriteAllText(p, "1"); File.WriteAllText(Path.Combine(_src, "ok.txt"), "2");
        var job = new BackupJob(Guid.NewGuid(), _src, "L", MirrorDeletes: true);
        var r = new BackupRunner(e.Engine, _state);
        await r.RunAsync(job);
        File.WriteAllText(p, "yangi");
        using (new FileStream(p, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var rep = await r.RunAsync(job);
            if (OperatingSystem.IsWindows()) { Assert.Single(rep.Errors); Assert.Equal(1, rep.Skipped); }
            Assert.Equal(0, rep.Deleted);
            Assert.NotNull(e.Engine.Stat(@"\Backup\L\busy.bin"));
        }
    }
}
