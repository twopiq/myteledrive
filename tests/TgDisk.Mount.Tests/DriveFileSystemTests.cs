using System.Security.Cryptography;
using TgDisk.Core.Metadata;
using TgDisk.Core.Models;
using TgDisk.Engine;
using TgDisk.Mount;
using TgDisk.Telegram;

namespace TgDisk.Mount.Tests;

public sealed class Fx : IAsyncDisposable
{
    public string Dir = Path.Combine(Path.GetTempPath(), "mnt-" + Guid.NewGuid().ToString("N"));
    public FakeTelegramGateway Tg;
    public MetadataStore Meta;
    public DriveEngine Engine;
    public DriveFileSystem Fs;
    public ChannelRef Ch;

    private Fx(FakeTelegramGateway tg, ChannelRef ch, TimeSpan delay)
    {
        Tg = tg; Ch = ch;
        Meta = new MetadataStore(Path.Combine(Dir, "index"), Guid.NewGuid());
        Engine = new DriveEngine(Meta, tg, ch, new BlockCache(Path.Combine(Dir, "cache"), 64 << 20),
            Path.Combine(Dir, "staging"), Path.Combine(Dir, "outbox.txt"),
            new EngineOptions(2 << 20, 0), new FloodPolicy((_, _) => Task.CompletedTask));
        Fs = new DriveFileSystem(Engine, delay);
    }

    public static async Task<Fx> CreateAsync(TimeSpan? flushDelay = null)
    {
        var tg = new FakeTelegramGateway();
        await tg.BeginLoginAsync("+1", default); await tg.SubmitLoginAsync("12345", default);
        return new Fx(tg, await tg.EnsureChannelAsync("TgDisk", default), flushDelay ?? TimeSpan.Zero);
    }

    public FsHandle MustCreate(string path, bool dir = false)
    {
        Assert.Equal(FsStatus.Success, Fs.Create(path, dir, 0, out var h, out _));
        return h!;
    }

    public async Task<FsHandle> PutAsync(string path, byte[] data)
    {
        var h = MustCreate(path);
        Assert.Equal(FsStatus.Success, Fs.Write(h, 0, data, false, false, out int w, out _));
        Assert.Equal(data.Length, w);
        Fs.Cleanup(h, path, false);
        await Fs.FlushAllAsync();
        return h;
    }

    public async Task<byte[]> ReadAllAsync(string path)
    {
        Assert.Equal(FsStatus.Success, Fs.Open(path, OpenIntent.FileOnly, out var h, out var info));
        var buf = new byte[info.Size];
        long off = 0;
        while (off < buf.Length)
        {
            var (s, n) = await Fs.ReadAsync(h!, off, buf.AsMemory((int)off));
            Assert.Equal(FsStatus.Success, s); off += n;
        }
        return buf;
    }

    public async ValueTask DisposeAsync()
    {
        Fs.Dispose(); await Engine.DisposeAsync(); Meta.Dispose();
        try { Directory.Delete(Dir, true); } catch { }
    }
}

public class DriveFileSystemTests
{
    [Fact]
    public async Task CreateWriteCleanup_UploadsAndReadsBack()
    {
        await using var f = await Fx.CreateAsync();
        var data = RandomNumberGenerator.GetBytes(3 << 20);
        await f.PutAsync(@"\film.bin", data);
        Assert.Equal(data, await f.ReadAllAsync(@"\film.bin"));
        Assert.Equal(2, f.Meta.Resolve(@"\film.bin")!.Current!.Chunks.Count);
    }

    [Fact]
    public async Task Open_StatusCodes()
    {
        await using var f = await Fx.CreateAsync();
        f.MustCreate(@"\d", dir: true); f.MustCreate(@"\a.txt");
        Assert.Equal(FsStatus.NotFound, f.Fs.Open(@"\nope", OpenIntent.Any, out _, out _));
        Assert.Equal(FsStatus.PathNotFound, f.Fs.Open(@"\nodir\x", OpenIntent.Any, out _, out _));
        Assert.Equal(FsStatus.NotADirectory, f.Fs.Open(@"\a.txt", OpenIntent.DirectoryOnly, out _, out _));
        Assert.Equal(FsStatus.IsADirectory, f.Fs.Open(@"\d", OpenIntent.FileOnly, out _, out _));
        Assert.Equal(FsStatus.Success, f.Fs.Open(@"\", OpenIntent.DirectoryOnly, out _, out _));
        Assert.Equal(FsStatus.Success, f.Fs.Open(@"\D", OpenIntent.Any, out _, out var info)); // katta-kichik harfga befarq
        Assert.NotEqual(0u, info.Attributes & 0x10);
    }

    [Fact]
    public async Task Create_Collision_BadName_MissingParent()
    {
        await using var f = await Fx.CreateAsync();
        f.MustCreate(@"\a.txt");
        Assert.Equal(FsStatus.Collision, f.Fs.Create(@"\A.TXT", false, 0, out _, out _));
        Assert.Equal(FsStatus.NameInvalid, f.Fs.Create(@"\a?b", false, 0, out _, out _));
        Assert.Equal(FsStatus.PathNotFound, f.Fs.Create(@"\no\x", false, 0, out _, out _));
    }

    [Fact]
    public async Task ReadDirectory_DotEntries_Marker_AndRoot()
    {
        await using var f = await Fx.CreateAsync();
        var d = f.MustCreate(@"\d", dir: true);
        foreach (var n in new[] { "b", "a", "c" }) f.MustCreate(@"\d\" + n);

        Assert.Equal(FsStatus.Success, f.Fs.ReadDirectory(d, null, out var all));
        Assert.Equal([".", "..", "a", "b", "c"], all.Select(e => e.Name));
        f.Fs.ReadDirectory(d, "a", out var after);
        Assert.Equal(["b", "c"], after.Select(e => e.Name));
        f.Fs.ReadDirectory(d, "c", out var none);
        Assert.Empty(none);

        f.Fs.Open(@"\", OpenIntent.DirectoryOnly, out var root, out _);
        f.Fs.ReadDirectory(root!, null, out var rootEntries);
        Assert.Equal(["d"], rootEntries.Select(e => e.Name)); // ildizda "." va ".." yo'q
    }

    [Fact]
    public async Task Delete_NonEmptyFolder_Refused_ThenAllowed()
    {
        await using var f = await Fx.CreateAsync();
        var d = f.MustCreate(@"\d", dir: true); var a = f.MustCreate(@"\d\a");
        Assert.Equal(FsStatus.NotEmpty, f.Fs.CanDelete(d, @"\d"));
        Assert.Equal(FsStatus.Success, f.Fs.CanDelete(a, @"\d\a"));
        f.Fs.Cleanup(a, @"\d\a", delete: true);
        Assert.Equal(FsStatus.Success, f.Fs.CanDelete(d, @"\d"));
        f.Fs.Cleanup(d, @"\d", delete: true);
        Assert.Equal(FsStatus.NotFound, f.Fs.Open(@"\d", OpenIntent.Any, out _, out _));
    }

    [Fact]
    public async Task Rename_OverExisting_OfficeAtomicSave()
    {
        await using var f = await Fx.CreateAsync();
        await f.PutAsync(@"\doc.docx", [1, 1, 1]);
        var tmp = await f.PutAsync(@"\~tmp123", [2, 2, 2, 2]);
        Assert.Equal(FsStatus.Collision, f.Fs.Rename(tmp, @"\~tmp123", @"\doc.docx", false));
        Assert.Equal(FsStatus.Success, f.Fs.Rename(tmp, @"\~tmp123", @"\doc.docx", true));
        Assert.Equal([2, 2, 2, 2], await f.ReadAllAsync(@"\doc.docx"));
        Assert.Equal(FsStatus.NotFound, f.Fs.Open(@"\~tmp123", OpenIntent.Any, out _, out _));
    }

    [Fact]
    public async Task Rename_FileWithUnflushedData_KeepsData()
    {
        await using var f = await Fx.CreateAsync(TimeSpan.FromMinutes(5));
        var h = f.MustCreate(@"\x.tmp");
        f.Fs.Write(h, 0, [9, 8, 7], false, false, out _, out _);
        Assert.Equal(FsStatus.Success, f.Fs.Rename(h, @"\x.tmp", @"\y.bin", false));
        f.Fs.Cleanup(h, @"\y.bin", false);
        await f.Fs.FlushAllAsync();
        Assert.Equal([9, 8, 7], await f.ReadAllAsync(@"\y.bin"));
    }

    [Fact]
    public async Task Write_ConstrainedIo_AndWriteToEnd()
    {
        await using var f = await Fx.CreateAsync();
        var h = f.MustCreate(@"\w");
        f.Fs.Write(h, 0, [1, 2, 3, 4], false, false, out _, out _);
        f.Fs.Write(h, 3, [9, 9, 9], false, true, out int w, out var info);   // constrained: faqat 1 bayt
        Assert.Equal(1, w); Assert.Equal(4ul, info.Size);
        f.Fs.Write(h, 100, [5], false, true, out w, out _);                  // EOF'dan keyin: hech narsa
        Assert.Equal(0, w);
        f.Fs.Write(h, 0, [7, 7], true, false, out w, out info);               // oxiriga
        Assert.Equal(6ul, info.Size);
        f.Fs.Cleanup(h, @"\w", false); await f.Fs.FlushAllAsync();
        Assert.Equal([1, 2, 3, 9, 7, 7], await f.ReadAllAsync(@"\w"));
    }

    [Fact]
    public async Task SetFileSize_And_Overwrite()
    {
        await using var f = await Fx.CreateAsync();
        var h = await f.PutAsync(@"\s", [1, 2, 3, 4, 5, 6]);
        f.Fs.Open(@"\s", OpenIntent.Any, out var h2, out _);
        Assert.Equal(FsStatus.Success, f.Fs.SetFileSize(h2!, 3, false, out var i1)); Assert.Equal(3ul, i1.Size);
        Assert.Equal(FsStatus.Success, f.Fs.SetFileSize(h2!, 100, true, out var i2)); Assert.Equal(3ul, i2.Size); // allocation: kichraymaydi/kattalashmaydi
        Assert.Equal(FsStatus.Success, f.Fs.SetFileSize(h2!, 5, false, out var i3)); Assert.Equal(5ul, i3.Size);
        f.Fs.Cleanup(h2!, @"\s", false); await f.Fs.FlushAllAsync();
        Assert.Equal([1, 2, 3, 0, 0], await f.ReadAllAsync(@"\s"));

        f.Fs.Open(@"\s", OpenIntent.Any, out var h3, out _);
        Assert.Equal(FsStatus.Success, f.Fs.Overwrite(h3!, 0, false, out var i4)); Assert.Equal(0ul, i4.Size);
        f.Fs.Cleanup(h3!, @"\s", false); await f.Fs.FlushAllAsync();
        Assert.Empty(await f.ReadAllAsync(@"\s"));
    }

    [Fact]
    public async Task Read_PastEnd_IsEndOfFile_AndPartialReadAtTail()
    {
        await using var f = await Fx.CreateAsync();
        await f.PutAsync(@"\r", RandomNumberGenerator.GetBytes(100));
        f.Fs.Open(@"\r", OpenIntent.Any, out var h, out _);
        var (s1, n1) = await f.Fs.ReadAsync(h!, 90, new byte[50]);
        Assert.Equal((FsStatus.Success, 10), (s1, n1));
        var (s2, _) = await f.Fs.ReadAsync(h!, 100, new byte[10]);
        Assert.Equal(FsStatus.EndOfFile, s2);
    }

    [Fact]
    public async Task SetBasicInfo_PreservesDirectoryBit_AndSetsWriteTime()
    {
        await using var f = await Fx.CreateAsync();
        var d = f.MustCreate(@"\d", dir: true);
        var t = new DateTimeOffset(2024, 5, 1, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal(FsStatus.Success, f.Fs.SetBasicInfo(d, 0x1 /*readonly*/, DriveFileSystem.ToFileTime(t), out var info));
        Assert.NotEqual(0u, info.Attributes & 0x10);
        Assert.NotEqual(0u, info.Attributes & 0x1);
        Assert.Equal(DriveFileSystem.ToFileTime(t), info.Written);
        Assert.Equal(FsStatus.Success, f.Fs.SetBasicInfo(d, uint.MaxValue, 0, out var info2)); // o'zgarmaydi
        Assert.Equal(info.Attributes, info2.Attributes);
    }

    [Fact]
    public void FileTime_RoundTrips_AndMatchesWindowsEpoch()
    {
        var t = new DateTimeOffset(2026, 12, 19, 10, 30, 0, TimeSpan.Zero);
        Assert.Equal(t, DriveFileSystem.FromFileTime(DriveFileSystem.ToFileTime(t)));
        Assert.Equal((ulong)t.ToFileTime(), DriveFileSystem.ToFileTime(t));
    }

    [Fact]
    public async Task Cleanup_IsDebounced_AndFlushAllUploadsOnce()
    {
        await using var f = await Fx.CreateAsync(TimeSpan.FromMinutes(10));
        var h = f.MustCreate(@"\deb.txt");
        for (int i = 0; i < 3; i++)
        {
            f.Fs.Write(h, 0, [(byte)i], false, false, out _, out _);
            f.Fs.Cleanup(h, @"\deb.txt", false);
        }
        Assert.Equal(1, f.Fs.PendingFlushes);
        Assert.Null(f.Meta.Resolve(@"\deb.txt")!.Current);          // hali yuklanmagan
        await f.Fs.FlushAllAsync();
        Assert.Equal(0, f.Fs.PendingFlushes);
        Assert.Equal(1, f.Meta.Resolve(@"\deb.txt")!.Current!.Version); // bitta yuklash
        Assert.Equal([2], await f.ReadAllAsync(@"\deb.txt"));
    }

    [Fact]
    public async Task WriteAfterUploadClosedStaging_ReopensTransparently()
    {
        await using var f = await Fx.CreateAsync();
        var h = f.MustCreate(@"\late.bin");
        f.Fs.Write(h, 0, [1, 2, 3], false, false, out _, out _);
        f.Fs.Cleanup(h, @"\late.bin", false);
        await f.Fs.FlushAllAsync();                                   // staging yopildi
        Assert.Equal(FsStatus.Success, f.Fs.Write(h, 3, [4, 5], false, false, out int w, out _));
        Assert.Equal(2, w);
        f.Fs.Cleanup(h, @"\late.bin", false); await f.Fs.FlushAllAsync();
        Assert.Equal([1, 2, 3, 4, 5], await f.ReadAllAsync(@"\late.bin"));
        Assert.Equal(2, f.Meta.Resolve(@"\late.bin")!.Current!.Version);
    }

    [Fact]
    public async Task FailedUpload_ReportsViaLog_AndKeepsDataInOutbox()
    {
        await using var f = await Fx.CreateAsync();
        var h = f.MustCreate(@"\fail.bin");
        f.Fs.Write(h, 0, [1, 2, 3], false, false, out _, out _);
        f.Tg.TransientNext = 1000;
        f.Fs.Cleanup(h, @"\fail.bin", false);
        await f.Fs.FlushAllAsync();
        Assert.Equal(1, f.Engine.PendingUploads);
        f.Tg.TransientNext = 0;
        await f.Engine.RunOutboxAsync();
        Assert.Equal([1, 2, 3], await f.ReadAllAsync(@"\fail.bin"));
    }

    [Fact]
    public void ExceptionMapping()
    {
        Assert.Equal(FsStatus.DataError, DriveFileSystem.Map(new CryptographicException()));
        Assert.Equal(FsStatus.NotFound, DriveFileSystem.Map(new FileNotFoundException()));
        Assert.Equal(FsStatus.Collision, DriveFileSystem.Map(new NameCollisionException()));
        Assert.Equal(FsStatus.NotEmpty, DriveFileSystem.Map(new FolderNotEmptyException()));
        Assert.Equal(FsStatus.IoError, DriveFileSystem.Map(new TelegramTransientException("x")));
    }
}

public class WinFspLocatorTests
{
    [Fact]
    public void Detect_FindsInstall_WhenDllExists()
    {
        var r = WinFspLocator.Detect(() => @"C:\Program Files (x86)\WinFsp\", p => p.EndsWith("winfsp-x64.dll"), _ => new Version(2, 0, 23075, 0));
        Assert.NotNull(r); Assert.True(r!.IsSupported);
        Assert.EndsWith("winfsp-x64.dll", r.DllPath);
    }

    [Fact]
    public void Detect_ReturnsNull_WhenNoRegistryValueOrNoDll()
    {
        Assert.Null(WinFspLocator.Detect(() => null, _ => true, _ => null));
        Assert.Null(WinFspLocator.Detect(() => @"C:\x", _ => false, _ => null));
    }

    [Fact]
    public void OldVersion_IsUnsupported() =>
        Assert.False(new WinFspInstall("d", "d", new Version(1, 12)).IsSupported);

    [Fact]
    public void VerifyMsi_ChecksSha256()
    {
        var p = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(p, [1, 2, 3]);
            var hash = Convert.ToHexString(SHA256.HashData([1, 2, 3]));
            Assert.True(WinFspLocator.VerifyMsi(p, hash.ToLowerInvariant()));
            Assert.False(WinFspLocator.VerifyMsi(p, new string('0', 64)));
        }
        finally { File.Delete(p); }
        Assert.Equal("/i \"C:\\a b\\w.msi\" /qb", WinFspLocator.BuildMsiexecArguments(@"C:\a b\w.msi"));
    }
}
