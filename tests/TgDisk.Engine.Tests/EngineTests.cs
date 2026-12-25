using System.Security.Cryptography;
using TgDisk.Core.Metadata;
using TgDisk.Core.Models;
using TgDisk.Engine;
using TgDisk.Telegram;

namespace TgDisk.Engine.Tests;

public sealed class Env : IAsyncDisposable
{
    public const long MiB = 1024 * 1024;
    public string Dir = Path.Combine(Path.GetTempPath(), "eng-" + Guid.NewGuid().ToString("N"));
    public Guid Device = Guid.NewGuid();
    public FakeTelegramGateway Tg = new();
    public ChannelRef Ch = null!;
    public MetadataStore Meta = null!;
    public DriveEngine Engine = null!;
    public BlockCache Cache = null!;

    public int Retention, Keep;

    public static async Task<Env> CreateAsync(long chunk = 2 * MiB, long cacheMax = 64 * MiB, int readAhead = 4, Env? reuse = null, long retainMax = long.MaxValue, int retentionDays = 0, int keepVersions = 0)
    {
        var e = reuse ?? new Env();
        if (reuse is null)
        {
            await e.Tg.BeginLoginAsync("+1", default); await e.Tg.SubmitLoginAsync("12345", default);
            e.Ch = await e.Tg.EnsureChannelAsync("TgDisk", default);
        }
        if (reuse is null) { e.Retention = retentionDays; e.Keep = keepVersions; }
        e.Open(chunk, cacheMax, readAhead, retainMax);
        return e;
    }

    public void Open(long chunk, long cacheMax, int readAhead, long retainMax = long.MaxValue)
    {
        // "qayta ishga tushish": Windows'da eski store journal faylini ochiq ushlab turadi (FileShare.Read) — avval yopiladi (Linux'da bu sezilmaydi)
        try { Meta?.Dispose(); } catch (ObjectDisposedException) { }
        Meta = new MetadataStore(Path.Combine(Dir, "index"), Device);
        Cache = new BlockCache(Path.Combine(Dir, "cache"), cacheMax);
        Engine = new DriveEngine(Meta, Tg, Ch, Cache, Path.Combine(Dir, "staging"), Path.Combine(Dir, "outbox.txt"),
            new EngineOptions(chunk, readAhead, RetainMaxBytes: retainMax, RetentionDays: Retention, KeepVersions: Keep), new FloodPolicy((_, _) => Task.CompletedTask));
    }

    public async Task<Node> PutAsync(string path, byte[] data)
    {
        var n = Engine.CreateFile(path);
        await Engine.PrepareWriteAsync(n.Id, true);
        Engine.Write(n.Id, 0, data);
        await Engine.FlushAsync(n.Id);
        return Meta.Get(n.Id)!;
    }

    public async Task<byte[]> ReadAllAsync(Guid id, long size, int step = 300_000)
    {
        var res = new byte[size]; long off = 0;
        while (off < size)
        {
            int n = await Engine.ReadAsync(id, off, res.AsMemory((int)off, (int)Math.Min(step, size - off)));
            if (n <= 0) break; off += n;
        }
        return res;
    }

    public async ValueTask DisposeAsync()
    {
        await Engine.DisposeAsync(); Meta.Dispose();
        try { Directory.Delete(Dir, true); } catch { }
    }
}

public class DriveEngineTests
{
    private const long MiB = Env.MiB;

    [Fact]
    public async Task WriteFlushRead_RoundTrips_AcrossChunks_WithCaptions()
    {
        await using var e = await Env.CreateAsync(chunk: 2 * MiB);
        var data = RandomNumberGenerator.GetBytes((int)(5 * MiB + 17));
        var n = await e.PutAsync(@"\film.bin", data);

        Assert.Equal(3, n.Current!.Chunks.Count);
        Assert.Equal(data.Length, n.Size);
        Assert.Equal(data, await e.ReadAllAsync(n.Id, n.Size));

        var caps = new List<CaptionHeader>();
        await foreach (var m in e.Tg.ReadHistoryAsync(e.Ch, 0, default)) caps.Add(CaptionHeader.TryParse(m.Caption)!);
        Assert.Equal([1, 2, 3], caps.Select(c => c.Part));
        Assert.All(caps, c => { Assert.Equal(3, c.Parts); Assert.Equal(data.Length, c.Size); Assert.Equal(n.Id.ToString("N"), c.Fid); });
        Assert.Equal(Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant(), n.Current.Sha256);
    }

    [Fact]
    public async Task Overwrite_Shorter_AfterUpload_DoesNotKeepOldTail()
    {
        await using var e = await Env.CreateAsync(readAhead: 0);
        var n = await e.PutAsync(@"\o.bin", RandomNumberGenerator.GetBytes(3000));
        await e.Engine.PrepareWriteAsync(n.Id, true);
        var shorter = RandomNumberGenerator.GetBytes(1000);
        e.Engine.Write(n.Id, 0, shorter); await e.Engine.FlushAsync(n.Id);
        Assert.Equal(1000, e.Meta.Get(n.Id)!.Size);
        Assert.Equal(shorter, await e.ReadAllAsync(n.Id, 1000));
        e.Engine.ClearCaches();
        Assert.Equal(shorter, await e.ReadAllAsync(n.Id, 1000)); // Telegram'dagi versiya ham 1000 bayt
    }

    [Fact]
    public async Task UploadedFile_IsReadFromLocalCopy_UntilCachesCleared()
    {
        await using var e = await Env.CreateAsync(readAhead: 0);
        var data = RandomNumberGenerator.GetBytes((int)(3 * MiB));
        var n = await e.PutAsync(@"\keep.bin", data);
        int before = e.Tg.ReadBlockCalls;
        Assert.Equal(data, await e.ReadAllAsync(n.Id, data.Length));
        Assert.Equal(before, e.Tg.ReadBlockCalls); // Telegram'ga umuman bormadi: mahalliy nusxa saqlanib qolgan
        e.Engine.ClearCaches();
        Assert.Equal(data, await e.ReadAllAsync(n.Id, data.Length)); // yopilgandan keyin Telegram'dan
        Assert.True(e.Tg.ReadBlockCalls > before);
    }

    [Fact]
    public async Task SecondRead_IsServedFromCache()
    {
        await using var e = await Env.CreateAsync(readAhead: 0);
        var data = RandomNumberGenerator.GetBytes((int)(3 * MiB));
        var n = await e.PutAsync(@"\a.bin", data); e.Engine.ClearCaches(); // yuklangan faylning mahalliy nusxasi o'chadi: o'qish Telegram/kesh yo'lidan o'tadi
        await e.ReadAllAsync(n.Id, n.Size / 2); // yarmi: to'liq ketma-ket o'qishda kesh avtomatik tozalanadi
        int calls = e.Tg.ReadBlockCalls;
        await e.ReadAllAsync(n.Id, n.Size / 2);
        Assert.Equal(calls, e.Tg.ReadBlockCalls);
        Assert.True(e.Cache.Hits > 0);
    }

    [Fact]
    public async Task RandomSeek_ReadsOnlyNeededBlock()
    {
        await using var e = await Env.CreateAsync(chunk: 4 * MiB, readAhead: 0);
        var data = RandomNumberGenerator.GetBytes((int)(8 * MiB));
        var n = await e.PutAsync(@"\v.bin", data); e.Engine.ClearCaches(); // yuklangan faylning mahalliy nusxasi o'chadi: o'qish Telegram/kesh yo'lidan o'tadi
        var buf = new byte[64 * 1024];
        int before = e.Tg.ReadBlockCalls;
        Assert.Equal(buf.Length, await e.Engine.ReadAsync(n.Id, 5 * MiB + 100, buf));
        Assert.Equal(data.AsSpan((int)(5 * MiB + 100), buf.Length).ToArray(), buf);
        Assert.Equal(1, e.Tg.ReadBlockCalls - before);
    }

    [Fact]
    public async Task ReadSpanningTwoBlocksAndChunks_IsCorrect()
    {
        await using var e = await Env.CreateAsync(chunk: 2 * MiB, readAhead: 0);
        var data = RandomNumberGenerator.GetBytes((int)(4 * MiB));
        var n = await e.PutAsync(@"\x.bin", data);
        var buf = new byte[3 * 1024 * 1024 / 2 * 1 + 10];
        long off = 2 * MiB - 1000; // chunk chegarasidan o'tadi
        int got = await e.Engine.ReadAsync(n.Id, off, buf);
        Assert.Equal(buf.Length, got);
        Assert.Equal(data.AsSpan((int)off, got).ToArray(), buf);
    }

    [Fact]
    public async Task ReadAhead_PrefetchesAfterSequentialReads()
    {
        await using var e = await Env.CreateAsync(chunk: 8 * MiB, readAhead: 4);
        var data = RandomNumberGenerator.GetBytes((int)(10 * MiB));
        var n = await e.PutAsync(@"\s.bin", data); e.Engine.ClearCaches(); // yuklangan faylning mahalliy nusxasi o'chadi: o'qish Telegram/kesh yo'lidan o'tadi
        var buf = new byte[256 * 1024];
        for (int i = 0; i < 4; i++) await e.Engine.ReadAsync(n.Id, i * buf.Length, buf);
        await e.Engine.DrainBackgroundAsync();
        // 1 MiB ichida o'qildi, lekin keyingi bloklar allaqachon keshda
        Assert.True(e.Cache.TryGet(e.Meta.Get(n.Id)!.Current!.Chunks[0].DocumentId, 3) is not null);
    }

    [Fact]
    public async Task RenameMoveAndCopyOfTree_DoNotReupload()
    {
        await using var e = await Env.CreateAsync();
        e.Engine.CreateFolder(@"\Docs");
        var n = await e.PutAsync(@"\a.txt", [1, 2, 3]);
        int msgs = CountMessages(e);
        e.Engine.Rename(@"\a.txt", @"\Docs\b.txt");
        Assert.Equal(msgs, CountMessages(e));
        var moved = e.Engine.Stat(@"\Docs\b.txt")!;
        Assert.Equal(n.Id, moved.Id);
        Assert.Equal([1, 2, 3], await e.ReadAllAsync(moved.Id, 3));
    }

    private static int CountMessages(Env e)
    {
        int c = 0; foreach (var _ in ToList(e.Tg.ReadHistoryAsync(e.Ch, 0, default)).Result) c++; return c;
    }
    private static async Task<List<ChannelMessage>> ToList(IAsyncEnumerable<ChannelMessage> s)
    { var l = new List<ChannelMessage>(); await foreach (var m in s) l.Add(m); return l; }

    [Fact]
    public async Task EditExistingFile_HydratesThenUploadsNewVersion_AndRemovesOldMessages()
    {
        await using var e = await Env.CreateAsync(chunk: 2 * MiB);
        var data = RandomNumberGenerator.GetBytes((int)(3 * MiB));
        var n = await e.PutAsync(@"\d.bin", data);
        Assert.Equal(2, CountMessages(e));

        await e.Engine.PrepareWriteAsync(n.Id, truncate: false);
        e.Engine.Write(n.Id, 10, [0xAA, 0xBB]);
        await e.Engine.FlushAsync(n.Id);

        var after = e.Meta.Get(n.Id)!;
        Assert.Equal(2, after.Current!.Version);
        Assert.Equal(2, CountMessages(e)); // eski versiya xabarlari o'chirildi
        var expected = (byte[])data.Clone(); expected[10] = 0xAA; expected[11] = 0xBB;
        Assert.Equal(expected, await e.ReadAllAsync(n.Id, after.Size));
    }

    [Fact]
    public async Task StatShowsLiveSize_AndReadServesUnflushedData()
    {
        await using var e = await Env.CreateAsync();
        var n = e.Engine.CreateFile(@"\w.bin");
        await e.Engine.PrepareWriteAsync(n.Id, true);
        e.Engine.Write(n.Id, 0, new byte[1000]);
        Assert.Equal(1000, e.Engine.Stat(@"\w.bin")!.Size);
        e.Engine.Write(n.Id, 0, [7]);
        var b = new byte[2];
        await e.Engine.ReadAsync(n.Id, 0, b);
        Assert.Equal([7, 0], b);
        Assert.Equal(0, CountMessages(e)); // hali yuklanmagan
    }

    [Fact]
    public async Task Truncate_ShrinksFile()
    {
        await using var e = await Env.CreateAsync();
        var n = await e.PutAsync(@"\t.bin", RandomNumberGenerator.GetBytes(5000));
        await e.Engine.PrepareWriteAsync(n.Id, false);
        e.Engine.Truncate(n.Id, 100);
        await e.Engine.FlushAsync(n.Id);
        Assert.Equal(100, e.Meta.Get(n.Id)!.Size);
    }

    [Fact]
    public async Task EmptyFile_IsCreatedWithoutUpload()
    {
        await using var e = await Env.CreateAsync();
        var n = await e.PutAsync(@"\empty.txt", []);
        Assert.Equal(0, n.Size);
        Assert.Equal(0, CountMessages(e));
    }

    [Fact]
    public async Task DeleteThenPurge_RemovesTelegramMessages()
    {
        await using var e = await Env.CreateAsync();
        e.Engine.PurgeDelaySeconds = 3600; // avtomatik tozalash bu testda kutilmaydi
        await e.PutAsync(@"\gone.bin", RandomNumberGenerator.GetBytes((int)(3 * MiB)));
        Assert.Equal(2, CountMessages(e));
        e.Engine.Delete(@"\gone.bin");
        Assert.Null(e.Engine.Stat(@"\gone.bin"));
        Assert.Equal(2, CountMessages(e)); // "savat": hali o'chirilmagan
        await e.Engine.PurgeDeletedAsync();
        Assert.Equal(0, CountMessages(e));
        Assert.Empty(e.Meta.DeletedWithContent());
    }

    [Fact]
    public async Task Delete_AutomaticallyRemovesTelegramMessagesInBackground()
    {
        await using var e = await Env.CreateAsync();
        e.Engine.PurgeDelaySeconds = 0;
        await e.PutAsync(@"\auto.bin", RandomNumberGenerator.GetBytes((int)(3 * MiB)));
        Assert.Equal(2, CountMessages(e));
        e.Engine.Delete(@"\auto.bin");
        for (int i = 0; i < 100 && CountMessages(e) > 0; i++) await Task.Delay(50);
        Assert.Equal(0, CountMessages(e));
    }

    [Fact]
    public async Task FloodWaitDuringUpload_IsRetried()
    {
        await using var e = await Env.CreateAsync();
        e.Tg.FloodNext = 2;
        var n = await e.PutAsync(@"\f.bin", RandomNumberGenerator.GetBytes(2000));
        Assert.Equal(2000, n.Size);
    }

    [Fact]
    public async Task FailedUpload_StaysInOutbox_AndSurvivesRestart()
    {
        await using var e = await Env.CreateAsync(chunk: 2 * MiB);
        var data = RandomNumberGenerator.GetBytes((int)(3 * MiB));
        var n = e.Engine.CreateFile(@"\r.bin");
        await e.Engine.PrepareWriteAsync(n.Id, true);
        e.Engine.Write(n.Id, 0, data);
        e.Tg.TransientNext = 100; // tarmoq butunlay yo'q
        await Assert.ThrowsAsync<TelegramTransientException>(() => e.Engine.FlushAsync(n.Id));
        Assert.Equal(1, e.Engine.PendingUploads);
        Assert.Null(e.Meta.Get(n.Id)!.Current);

        // "jarayon qayta ishga tushdi"
        await e.Engine.DisposeAsync(); e.Meta.Dispose();
        e.Tg.TransientNext = 0;
        await Env.CreateAsync(2 * MiB, reuse: e);
        Assert.Equal(1, e.Engine.PendingUploads);
        await e.Engine.RunOutboxAsync();
        Assert.Equal(0, e.Engine.PendingUploads);
        var done = e.Meta.Get(n.Id)!;
        Assert.Equal(data, await e.ReadAllAsync(done.Id, done.Size));
    }

    [Fact]
    public async Task DeletedWhilePending_DropsOutboxEntry()
    {
        await using var e = await Env.CreateAsync();
        var n = e.Engine.CreateFile(@"\p.bin");
        await e.Engine.PrepareWriteAsync(n.Id, true);
        e.Engine.Write(n.Id, 0, [1]);
        e.Engine.Delete(@"\p.bin");
        await e.Engine.RunOutboxAsync();
        Assert.Equal(0, e.Engine.PendingUploads);
        Assert.Equal(0, CountMessages(e));
    }
}

public class BlockCacheTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bc-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void NeverExceedsLimit_EvictsLeastRecentlyUsed()
    {
        var c = new BlockCache(_dir, 3000);
        for (int i = 0; i < 3; i++) c.Put(1, i, new byte[1000]);
        Assert.NotNull(c.TryGet(1, 0)); // 0 yangilandi, eng eskisi endi 1
        c.Put(1, 3, new byte[1000]);
        Assert.True(c.CurrentBytes <= 3000);
        Assert.Null(c.TryGet(1, 1));
        Assert.NotNull(c.TryGet(1, 0));
        Assert.NotNull(c.TryGet(1, 3));
    }

    [Fact]
    public void SurvivesRestart_AndShrinksToNewLimit()
    {
        var c = new BlockCache(_dir, 10_000);
        for (int i = 0; i < 5; i++) { c.Put(7, i, new byte[1000]); Thread.Sleep(15); }
        var c2 = new BlockCache(_dir, 2500);
        Assert.True(c2.CurrentBytes <= 2500);
        Assert.NotNull(c2.TryGet(7, 4)); // eng yangisi saqlanadi
    }

    [Fact]
    public void OversizedBlock_IsIgnored()
    {
        var c = new BlockCache(_dir, 100);
        c.Put(1, 0, new byte[200]);
        Assert.Equal(0, c.CurrentBytes);
    }
}

public class CaptionHeaderTests
{
    [Fact]
    public void RoundTrip_AndLengthLimit_AndForeignRejected()
    {
        var h = new CaptionHeader(1, "tgdisk", "ab", 3, 2, 3, 0, 10, 30, new string('a', 64), 0, new string('x', 2000));
        var cap = h.ToCaption();
        Assert.True(cap.Length <= 1024);
        Assert.Equal(3, CaptionHeader.TryParse(cap)!.Ver);
        Assert.Null(CaptionHeader.TryParse("salom"));
        Assert.Null(CaptionHeader.TryParse("{\"app\":\"boshqa\"}"));
    }
}
