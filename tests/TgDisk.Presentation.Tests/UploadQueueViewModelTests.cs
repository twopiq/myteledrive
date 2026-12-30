using System.Security.Cryptography;
using TgDisk.Core.Metadata;
using TgDisk.Engine;
using TgDisk.Telegram;

namespace TgDisk.Presentation.Tests;

public class UploadQueueViewModelTests : IAsyncDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "uqvm-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTelegramGateway _tg = new();
    private DriveEngine _engine = null!;
    private MetadataStore _meta = null!;

    private async Task<UploadQueueViewModel> InitAsync()
    {
        await _tg.BeginLoginAsync("+1", default); await _tg.SubmitLoginAsync("12345", default);
        var ch = await _tg.EnsureChannelAsync("TgDisk", default);
        _meta = new MetadataStore(Path.Combine(_dir, "index"), Guid.NewGuid());
        _engine = new DriveEngine(_meta, _tg, ch, new BlockCache(Path.Combine(_dir, "cache"), 64 << 20), Path.Combine(_dir, "staging"),
            Path.Combine(_dir, "outbox.txt"), new EngineOptions(2 << 20, 2), new FloodPolicy((_, _) => Task.CompletedTask));
        _engine.PauseQueue();
        return new UploadQueueViewModel(_engine);
    }

    private async Task<Guid> PutAsync(string path)
    {
        var n = _engine.CreateFile(path);
        await _engine.PrepareWriteAsync(n.Id, true);
        _engine.Write(n.Id, 0, RandomNumberGenerator.GetBytes(10_000));
        await _engine.FlushAsync(n.Id);
        return n.Id;
    }

    [Fact]
    public async Task Rows_ShowOrder_State_AndPauseSummary()
    {
        var vm = await InitAsync();
        await PutAsync(@"\a.bin"); var b = await PutAsync(@"\b.bin");
        Assert.Equal(["a.bin", "b.bin"], vm.Rows().Select(r => r.Name));
        Assert.Equal([1, 2], vm.Rows().Select(r => r.Position));
        Assert.True(vm.QueuePaused);
        Assert.Contains("2", vm.Summary());
        Assert.Equal(Strings.UqStatePaused, vm.Rows()[0].StateText); // navbat to'xtatilgan — hammasi "to'xtatilgan"

        vm.Resume([]); vm.Pause([b]);
        Assert.Equal(UploadItemState.Paused, vm.Rows()[1].State);
    }

    [Fact]
    public async Task Move_KeepsSelectedGroupOrder_AndRemoveEmptiesQueue()
    {
        var vm = await InitAsync();
        var a = await PutAsync(@"\a.bin"); var b = await PutAsync(@"\b.bin"); var c = await PutAsync(@"\c.bin"); var d = await PutAsync(@"\d.bin");
        vm.MoveToFront([c, d]);                                    // tanlangan tartib saqlanadi: c, d, a, b
        Assert.Equal(["c.bin", "d.bin", "a.bin", "b.bin"], vm.Rows().Select(r => r.Name));
        vm.Move([c, d], +1);                                       // ikkalasi bir o'rin pastga: d, c ... emas — guruh surilishi
        Assert.Equal(["a.bin", "c.bin", "d.bin", "b.bin"], vm.Rows().Select(r => r.Name));
        vm.Move([c, d], -1);
        Assert.Equal(["c.bin", "d.bin", "a.bin", "b.bin"], vm.Rows().Select(r => r.Name));

        vm.Remove([a, b, c, d]);
        Assert.Empty(vm.Rows());
        Assert.Equal(Strings.UqEmpty, vm.Summary());
    }

    [Fact]
    public void TrayMenu_HasQueueItem_EnabledOnlyWhenMounted_WithCount()
    {
        var on = TrayMenuModel.Build(AppState.Mounted, 3).Single(i => i.Action == TrayAction.UploadQueue);
        Assert.True(on.Enabled); Assert.Contains("(3)", on.Text);
        Assert.False(TrayMenuModel.Build(AppState.NeedsLogin, 0).Single(i => i.Action == TrayAction.UploadQueue).Enabled);
        Assert.DoesNotContain("(", TrayMenuModel.Build(AppState.Mounted, 0).Single(i => i.Action == TrayAction.UploadQueue).Text);
    }

    public async ValueTask DisposeAsync()
    {
        if (_engine is not null) await _engine.DisposeAsync();
        try { Directory.Delete(_dir, true); } catch { }
    }
}
