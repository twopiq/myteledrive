using System.Security.Cryptography;
using TgDisk.Core.Metadata;
using TgDisk.Engine;
using TgDisk.Telegram;

namespace TgDisk.Presentation.Tests;

public class TrashViewModelTests : IAsyncDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "trvm-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTelegramGateway _tg = new();
    private DriveEngine _engine = null!;
    private MetadataStore _meta = null!;

    private async Task InitAsync()
    {
        await _tg.BeginLoginAsync("+1", default); await _tg.SubmitLoginAsync("12345", default);
        var ch = await _tg.EnsureChannelAsync("TgDisk", default);
        _meta = new MetadataStore(Path.Combine(_dir, "index"), Guid.NewGuid());
        _engine = new DriveEngine(_meta, _tg, ch, new BlockCache(Path.Combine(_dir, "cache"), 64 << 20), Path.Combine(_dir, "staging"),
            Path.Combine(_dir, "outbox.txt"), new EngineOptions(2 << 20, 2, RetentionDays: 30, KeepVersions: 2), new FloodPolicy((_, _) => Task.CompletedTask));
    }

    private async Task<Guid> PutAsync(string path, int n = 10_000, Guid? existing = null)
    {
        var id = existing ?? _engine.CreateFile(path).Id;
        await _engine.PrepareWriteAsync(id, true);
        _engine.Write(id, 0, RandomNumberGenerator.GetBytes(n));
        await _engine.FlushAsync(id);
        return id;
    }

    [Fact]
    public async Task Trash_ListsRestoresAndDeletesForever()
    {
        await InitAsync();
        var vm = new TrashViewModel(_engine);
        Assert.Equal(Strings.TrashEmpty, vm.Summary());
        var a = await PutAsync(@"\a.bin"); await PutAsync(@"\b.bin");
        _engine.Delete(@"\a.bin"); _engine.Delete(@"\b.bin");
        Assert.Equal(2, vm.Rows().Count);
        vm.Restore([a]);
        Assert.Equal(["b.bin"], vm.Rows().Select(r => r.Name));
        Assert.NotNull(_engine.Stat(@"\a.bin"));
        Assert.Equal(1, await vm.EmptyAsync());
        Assert.Empty(vm.Rows());
    }

    [Fact]
    public async Task Versions_ListAndRestore()
    {
        await InitAsync();
        var id = await PutAsync(@"\d.bin", 10_000);
        await PutAsync(@"\d.bin", 20_000, id);
        var vm = new VersionsViewModel(_engine, id);
        var row = Assert.Single(vm.Rows());
        Assert.Equal(1, row.Version);
        vm.Restore(1);
        Assert.Equal(10_000, _engine.Stat(@"\d.bin")!.Size);
    }

    [Fact]
    public void Config_Defaults_AndClamp()
    {
        Assert.Equal(30, new AppConfig().TrashRetentionDays);
        Assert.Equal(3, new AppConfig().KeepVersions);
        var c = new AppConfig { TrashRetentionDays = -5, KeepVersions = 999 }.Normalize();
        Assert.Equal((0, 20), (c.TrashRetentionDays, c.KeepVersions));
    }

    public async ValueTask DisposeAsync()
    {
        await _engine.DisposeAsync(); _meta.Dispose();
        try { Directory.Delete(_dir, true); } catch { }
    }
}

public class SettingsTests
{
    [Fact]
    public void Config_LimitsClamp_AndConvertToBytes()
    {
        var c = new AppConfig { UploadLimitKiBps = -1, DownloadLimitKiBps = 512, LimitFromHour = 30, LimitToHour = -3 }.Normalize();
        Assert.Equal(0, c.UploadLimitKiBps); Assert.Equal(23, c.LimitFromHour); Assert.Equal(0, c.LimitToHour);
        var l = c.ToLimits();
        Assert.Equal(512 * 1024L, l.DownloadBytesPerSec);
    }
}
