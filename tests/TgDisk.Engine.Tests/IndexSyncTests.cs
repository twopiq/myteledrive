using System.Security.Cryptography;
using TgDisk.Core.Crypto;
using TgDisk.Core.Metadata;
using TgDisk.Core.Models;
using TgDisk.Engine;
using TgDisk.Telegram;

namespace TgDisk.Engine.Tests;

public class IndexSyncTests : IAsyncDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sync-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTelegramGateway _tg = new();
    private ChannelRef _ch = null!;
    private readonly List<IDisposable> _d = [];
    private Guid _lastId;

    private async Task InitAsync()
    {
        await _tg.BeginLoginAsync("+1", default); await _tg.SubmitLoginAsync("12345", default);
        _ch = await _tg.EnsureChannelAsync("TgDisk", default);
    }

    private (MetadataStore Meta, DriveEngine Eng, IndexSync Sync, BlockCache Cache) Device(string name, IIndexProtector? prot = null)
    {
        var id = _lastId = Guid.NewGuid();
        var meta = new MetadataStore(Path.Combine(_dir, name, "index"), id, protector: prot);
        var cache = new BlockCache(Path.Combine(_dir, name, "cache"), 64 * Env.MiB);
        var eng = new DriveEngine(meta, _tg, _ch, cache, Path.Combine(_dir, name, "st"), Path.Combine(_dir, name, "ob.txt"),
            new EngineOptions(2 * Env.MiB, 2), new FloodPolicy((_, _) => Task.CompletedTask));
        _d.Add(meta);
        return (meta, eng, new IndexSync(meta, _tg, _ch, id, new FloodPolicy((_, _) => Task.CompletedTask)) { Protector = prot }, cache);
    }

    private static async Task PutAsync(DriveEngine e, string path, byte[] data)
    {
        var n = e.CreateFile(path);
        await e.PrepareWriteAsync(n.Id, true); e.Write(n.Id, 0, data); await e.FlushAsync(n.Id);
    }

    private async Task<int> IndexMessagesAsync()
    {
        int c = 0;
        await foreach (var m in _tg.ReadHistoryAsync(_ch, 0, default)) if (m.FileName == "tgdisk-index.bin") c++;
        return c;
    }

    [Fact]
    public async Task Push_is_skipped_when_index_unchanged_and_old_copy_removed_on_change()
    {
        await InitAsync();
        var a = Device("a");
        await PutAsync(a.Eng, @"\x.bin", RandomNumberGenerator.GetBytes(1000));
        await a.Sync.PushAsync();
        Assert.Equal(1, await IndexMessagesAsync());
        await a.Sync.PushAsync(); await a.Sync.PushAsync(); // o'zgarish yo'q
        Assert.Equal(1, await IndexMessagesAsync());
        await PutAsync(a.Eng, @"\y.bin", RandomNumberGenerator.GetBytes(1000));
        await a.Sync.PushAsync(); // o'zgardi: yangisi qo'yiladi, eskisi o'chadi
        Assert.Equal(1, await IndexMessagesAsync());
    }

    [Fact]
    public async Task Restarted_device_cleans_all_its_old_index_copies()
    {
        await InitAsync();
        var a = Device("a");
        await PutAsync(a.Eng, @"\x.bin", RandomSource());
        await a.Sync.PushAsync();
        // eski versiya qoldirgan qo'shimcha nusxalarni taqlid qilamiz: bir xil qurilma id bilan yangi IndexSync (qayta ishga tushirish)
        var again = new IndexSync(a.Meta, _tg, _ch, _lastId, new FloodPolicy((_, _) => Task.CompletedTask));
        await again.PullAsync(); await again.PushAsync(); await again.PushAsync();
        await PutAsync(a.Eng, @"\y.bin", RandomSource());
        await again.PullAsync(); await again.PushAsync();
        Assert.Equal(1, await IndexMessagesAsync());
    }

    [Fact]
    public async Task Push_is_not_skipped_when_key_bundle_changes()
    {
        await InitAsync();
        var a = Device("a");
        await PutAsync(a.Eng, @"\x.bin", RandomSource());
        await a.Sync.PushAsync();
        var fetched0 = await a.Sync.FetchKeyBundleAsync();
        Assert.Null(fetched0);
        a.Sync.Bundle = KeyBundle.Wrap("parol", RandomNumberGenerator.GetBytes(32), new Argon2Params(1024, 1, 1));
        await a.Sync.PushAsync(); // indeks mazmuni bir xil, lekin kalit bundle'i yangi
        var b = Device("b");
        Assert.NotNull(await b.Sync.FetchKeyBundleAsync());
    }

    private static byte[] RandomSource() => RandomNumberGenerator.GetBytes(1000);

    [Fact]
    public async Task SkipNode_keeps_excluded_files_out_of_index()
    {
        await InitAsync();
        var a = Device("a"); var b = Device("b");
        a.Eng.Exclude = new ExcludeMatcher(["*.tmp"]);
        a.Sync.SkipNode = n => n.Kind == NodeKind.File && n.Current is null && a.Eng.IsExcluded(n.Name);
        await PutAsync(a.Eng, @"\real.bin", RandomNumberGenerator.GetBytes(1000));
        await PutAsync(a.Eng, @"\scratch.tmp", RandomNumberGenerator.GetBytes(1000));
        await a.Sync.PushAsync();
        await b.Sync.PullAsync();
        Assert.NotNull(b.Meta.Resolve(@"\real.bin"));
        Assert.Null(b.Meta.Resolve(@"\scratch.tmp"));
    }

    [Fact]
    public async Task SecondDevice_SeesFilesAndReadsContent()
    {
        await InitAsync();
        var a = Device("a"); var b = Device("b");
        var data = RandomNumberGenerator.GetBytes((int)(3 * Env.MiB + 5));
        a.Eng.CreateFolder(@"\Docs");
        await PutAsync(a.Eng, @"\Docs\f.bin", data);
        await a.Sync.PushAsync();

        var res = await b.Sync.PullAsync();
        Assert.Equal(1, res.DevicesRead);
        var n = b.Eng.Stat(@"\Docs\f.bin")!;
        var buf = new byte[data.Length];
        Assert.Equal(data.Length, await b.Eng.ReadAsync(n.Id, 0, buf));
        Assert.Equal(data, buf);

        Assert.Equal(0, (await b.Sync.PullAsync()).DevicesRead); // o'zgarmagan — qayta yuklanmaydi
    }

    [Fact]
    public async Task Push_KeepsSingleIndexMessagePerDevice_AndPins()
    {
        await InitAsync();
        var a = Device("a");
        int first = await a.Sync.PushAsync();
        a.Eng.CreateFolder(@"\X");
        int second = await a.Sync.PushAsync();
        var idx = new List<ChannelMessage>();
        await foreach (var m in _tg.ReadHistoryAsync(_ch, 0, default)) if (IndexCaption.TryParse(m.Caption) is not null) idx.Add(m);
        Assert.Single(idx);
        Assert.Equal(second, idx[0].Id);
        Assert.NotEqual(first, second);
        Assert.Equal(second, _tg.PinnedMessage(_ch));
    }

    [Fact]
    public async Task TwoDevices_ConvergeBothWays()
    {
        await InitAsync();
        var a = Device("a"); var b = Device("b");
        a.Eng.CreateFolder(@"\A"); b.Eng.CreateFolder(@"\B");
        await a.Sync.PushAsync(); await b.Sync.PushAsync();
        await a.Sync.PullAsync(); await b.Sync.PullAsync();
        Assert.NotNull(a.Eng.Stat(@"\B")); Assert.NotNull(b.Eng.Stat(@"\A"));
    }

    [Fact]
    public async Task Encrypted_IndexHidesNames_OtherDeviceNeedsKey_AndRestoresViaPassword()
    {
        await InitAsync();
        var (bundle, master) = KeyBundle.Create("parol", new Argon2Params(1024, 1, 1));
        var prot = new AesGcmIndexProtector(KeyHierarchy.DeriveIndexKey(master));
        var a = Device("a", prot);
        a.Eng.Crypto = new EngineCrypto(master, true);
        a.Sync.Bundle = bundle;
        var data = RandomNumberGenerator.GetBytes((int)(2 * Env.MiB));
        await PutAsync(a.Eng, @"\Maxfiy hujjat.txt", data);
        await a.Sync.PushAsync();

        // kanalda nom ko'rinmaydi
        await foreach (var m in _tg.ReadHistoryAsync(_ch, 0, default))
            Assert.DoesNotContain("Maxfiy", System.Text.Encoding.Latin1.GetString(_tg.RawData(_ch, m.Id)!));

        // yangi qurilma kalitsiz — o'tkazib yuboradi
        var b = Device("b");
        var skipped = await b.Sync.PullAsync();
        Assert.Equal(1, skipped.Skipped); Assert.Null(b.Eng.Stat(@"\Maxfiy hujjat.txt"));

        // bundle'ni kanaldan olib, parol bilan ochadi
        var kb = await b.Sync.FetchKeyBundleAsync();
        Assert.NotNull(kb);
        var master2 = kb!.Unwrap("parol");
        Assert.Equal(master, master2);
        b.Sync.Protector = new AesGcmIndexProtector(KeyHierarchy.DeriveIndexKey(master2));
        b.Eng.Crypto = new EngineCrypto(master2, true);
        var ok = await b.Sync.PullAsync();
        Assert.Equal(1, ok.DevicesRead);
        var n = b.Eng.Stat(@"\Maxfiy hujjat.txt")!;
        var buf = new byte[data.Length];
        await b.Eng.ReadAsync(n.Id, 0, buf);
        Assert.Equal(data, buf);
    }

    public ValueTask DisposeAsync()
    {
        foreach (var d in _d) d.Dispose();
        try { Directory.Delete(_dir, true); } catch { }
        return ValueTask.CompletedTask;
    }
}

public class IndexSyncIncrementalTests
{
    [Fact]
    public async Task SecondPull_ScansOnlyNewMessages_AndPicksUpNewerIndex()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sync2-" + Guid.NewGuid().ToString("N"));
        var tg = new FakeTelegramGateway();
        await tg.BeginLoginAsync("+1", default); await tg.SubmitLoginAsync("12345", default);
        var ch = await tg.EnsureChannelAsync("TgDisk", default);
        var pol = new FloodPolicy((_, _) => Task.CompletedTask);
        using var ma = new MetadataStore(Path.Combine(dir, "a"), Guid.NewGuid());
        using var mb = new MetadataStore(Path.Combine(dir, "b"), Guid.NewGuid());
        var sa = new IndexSync(ma, tg, ch, Guid.NewGuid(), pol);
        var sb = new IndexSync(mb, tg, ch, Guid.NewGuid(), pol);
        try
        {
            ma.Create(Node.RootId, "1", NodeKind.Folder);
            await sa.PushAsync();
            Assert.Equal(1, (await sb.PullAsync()).DevicesRead);
            ma.Create(Node.RootId, "2", NodeKind.Folder);
            await sa.PushAsync();
            Assert.Equal(1, (await sb.PullAsync()).DevicesRead);
            Assert.NotNull(mb.Resolve(@"\2"));
            Assert.Equal(0, (await sb.PullAsync()).DevicesRead);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
