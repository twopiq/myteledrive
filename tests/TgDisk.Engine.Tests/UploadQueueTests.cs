using System.Security.Cryptography;
using TgDisk.Engine;

namespace TgDisk.Engine.Tests;

public class UploadQueueTests
{
    private static int Count(Env e) { int c = 0; foreach (var _ in e.Tg.ReadHistoryAsync(e.Ch, 0, default).ToBlockingEnumerable()) c++; return c; }
    private static List<string> Names(Env e) => e.Tg.ReadHistoryAsync(e.Ch, 0, default).ToBlockingEnumerable().Select(m => m.FileName ?? "").ToList();

    private static async Task WaitFor(Func<bool> cond, int ms = 10_000)
    {
        for (int i = 0; i < ms / 20 && !cond(); i++) await Task.Delay(20);
        Assert.True(cond(), "kutilgan holat yuz bermadi");
    }

    private static byte[] Data(int n = 40_000) => RandomNumberGenerator.GetBytes(n);

    [Fact]
    public async Task Queue_UploadsInQueueOrder_AndMoveToFrontChangesOrder()
    {
        await using var e = await Env.CreateAsync();
        e.Engine.PauseQueue();
        var a = await e.PutAsync(@"\a.bin", Data()); var b = await e.PutAsync(@"\b.bin", Data()); var c = await e.PutAsync(@"\c.bin", Data());
        Assert.Equal(["a.bin", "b.bin", "c.bin"], e.Engine.GetUploadQueue().Select(i => i.Name));
        Assert.Equal(0, Count(e)); // pauzada hech narsa yuklanmadi

        e.Engine.MoveUploadToFront(c.Id);
        e.Engine.MoveUpload(b.Id, -1); // b: a dan oldinga
        Assert.Equal(["c.bin", "b.bin", "a.bin"], e.Engine.GetUploadQueue().Select(i => i.Name));

        e.Engine.ResumeQueue();
        await WaitFor(() => Count(e) == 3);
        Assert.Equal(["c.bin", "b.bin", "a.bin"], Names(e)); // aynan navbat tartibida yuklandi
        await WaitFor(() => e.Engine.GetUploadQueue().Count == 0);   // xabar Telegram'da paydo bo'lgach navbatdan chiqishi biroz kechikadi
        Assert.Empty(e.Engine.GetUploadQueue());
    }

    [Fact]
    public async Task PausedItem_IsSkipped_UntilResumed()
    {
        await using var e = await Env.CreateAsync();
        e.Engine.PauseQueue();
        var a = await e.PutAsync(@"\a.bin", Data()); var b = await e.PutAsync(@"\b.bin", Data());
        e.Engine.PauseUpload(a.Id);
        e.Engine.ResumeQueue();
        await WaitFor(() => Count(e) == 1);
        Assert.Equal(["b.bin"], Names(e));
        await WaitFor(() => e.Engine.GetUploadQueue().Count == 1);   // b navbatdan chiqishi biroz kechikishi mumkin
        var left = Assert.Single(e.Engine.GetUploadQueue());
        Assert.Equal((a.Id, UploadItemState.Paused), (left.Id, left.State));

        e.Engine.ResumeUpload(a.Id);
        await WaitFor(() => Count(e) == 2);
        await WaitFor(() => e.Engine.GetUploadQueue().Count == 0);   // xabar Telegram'da paydo bo'lgach navbatdan chiqishi biroz kechikadi
        Assert.Empty(e.Engine.GetUploadQueue());
    }

    [Fact]
    public async Task Cancel_Waiting_NewFile_RemainsLocalOnly_AndReadableAfterRestart()
    {
        await using var e = await Env.CreateAsync();
        e.Engine.PauseQueue();
        var d = Data(); var n = await e.PutAsync(@"\keep.bin", d);
        e.Engine.CancelUpload(n.Id);
        await WaitFor(() => e.Engine.GetUploadQueue().Count == 0);   // xabar Telegram'da paydo bo'lgach navbatdan chiqishi biroz kechikadi
        Assert.Empty(e.Engine.GetUploadQueue());
        e.Engine.ResumeQueue();
        await Task.Delay(300);
        Assert.Equal(0, Count(e));                                       // Telegram'ga yuklanmadi
        await e.Engine.DisposeAsync(); await Env.CreateAsync(reuse: e);  // qayta ishga tushish
        e.Engine.ClearCaches();                                          // chiqishdagi tozalash ham o'chirmaydi
        Assert.Equal(d.Length, e.Engine.Stat(@"\keep.bin")!.Size);
        Assert.Equal(d, await e.ReadAllAsync(n.Id, d.Length));
    }

    [Fact]
    public async Task Cancel_Active_Upload_StopsIt_AndNothingIsLeftInTelegram()
    {
        await using var e = await Env.CreateAsync();
        e.Engine.PauseQueue();
        var d = Data(); var n = await e.PutAsync(@"\big.bin", d);
        e.Tg.UploadGate = ct => Task.Delay(Timeout.Infinite, ct); // yuklash "osilib" turadi
        e.Engine.ResumeQueue();
        await WaitFor(() => e.Engine.GetUploadQueue() is [{ State: UploadItemState.Uploading }]);

        e.Engine.CancelUpload(n.Id);
        await WaitFor(() => e.Engine.GetUploadQueue().Count == 0);
        await Task.Delay(200);
        Assert.Equal(0, Count(e));
        e.Tg.UploadGate = null;
        Assert.Equal(d, await e.ReadAllAsync(n.Id, d.Length)); // mahalliy nusxa saqlangan
    }

    [Fact]
    public async Task Pause_Active_Upload_Restarts_FromScratch_OnResume_WithCorrectContent()
    {
        await using var e = await Env.CreateAsync();
        e.Engine.PauseQueue();
        var d = Data(); var n = await e.PutAsync(@"\p.bin", d);
        e.Tg.UploadGate = ct => Task.Delay(Timeout.Infinite, ct);
        e.Engine.ResumeQueue();
        await WaitFor(() => e.Engine.GetUploadQueue() is [{ State: UploadItemState.Uploading }]);

        e.Engine.PauseUpload(n.Id);
        await WaitFor(() => e.Engine.GetUploadQueue() is [{ State: UploadItemState.Paused }]);
        Assert.Equal(0, Count(e));

        e.Tg.UploadGate = null;
        e.Engine.ResumeUpload(n.Id);
        await WaitFor(() => Count(e) == 1);
        Assert.Equal(d, await e.ReadAllAsync(n.Id, d.Length));
        await WaitFor(() => e.Engine.GetUploadQueue().Count == 0);   // xabar Telegram'da paydo bo'lgach navbatdan chiqishi biroz kechikadi
        Assert.Empty(e.Engine.GetUploadQueue());
    }

    [Fact]
    public async Task Cancel_ModifiedUploadedFile_RevertsToLastUploadedVersion()
    {
        await using var e = await Env.CreateAsync();
        var v1 = Data(30_000); var n = await e.PutAsync(@"\doc.bin", v1);
        e.Engine.ClearCaches(); // mahalliy nusxa o'chdi: o'qish Telegram'dan
        e.Engine.PauseQueue();
        await e.Engine.PrepareWriteAsync(n.Id, true);
        e.Engine.Write(n.Id, 0, Data(50_000));
        await e.Engine.FlushAsync(n.Id);
        Assert.Single(e.Engine.GetUploadQueue());
        e.Engine.CancelUpload(n.Id);
        e.Engine.ResumeQueue();
        await Task.Delay(300);
        Assert.Equal(v1.Length, e.Engine.Stat(@"\doc.bin")!.Size);
        Assert.Equal(v1, await e.ReadAllAsync(n.Id, v1.Length)); // o'zgarish bekor qilindi
        Assert.Equal(1, Count(e));
    }

    [Fact]
    public void Outbox_PersistsOrderAndPausedFlag()
    {
        var path = Path.Combine(Path.GetTempPath(), "ob-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();
            var o = new Outbox(path); o.Add(a); o.Add(b); o.Add(c);
            o.SetPaused(a, true); o.MoveToFront(c);
            var o2 = new Outbox(path);
            Assert.Equal([c, a, b], o2.Pending);
            Assert.True(o2.IsPaused(a)); Assert.False(o2.IsPaused(b));
            Assert.Equal(b, o2.FirstRunnable(x => x == c));     // c o'tkazib yuboriladi, a to'xtatilgan
            Assert.False(o2.SetPaused(Guid.NewGuid(), true));   // navbatda yo'q
            o2.Remove(a); Assert.False(new Outbox(path).IsPaused(a));
        }
        finally { File.Delete(path); }
    }
}
