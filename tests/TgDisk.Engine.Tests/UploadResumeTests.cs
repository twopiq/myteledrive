using System.Security.Cryptography;
using TgDisk.Core.Models;
using TgDisk.Engine;

namespace TgDisk.Engine.Tests;

public class UploadResumeTests
{
    private static int Count(Env e) => e.Tg.ReadHistoryAsync(e.Ch, 0, default).ToBlockingEnumerable().Count();

    private static async Task WaitFor(Func<bool> cond, int ms = 10_000)
    {
        for (int i = 0; i < ms / 20 && !cond(); i++) await Task.Delay(20);
        Assert.True(cond(), "kutilgan holat yuz bermadi");
    }

    private static byte[] Data(int n = 5 * 1024 * 1024) => RandomNumberGenerator.GetBytes(n); // 2 MiB bo'lak => 3 ta bo'lak

    /// <summary>3 bo'lakli fayl: 2 bo'lak yuklanadi, 3-sida "osilib" turadi, so'ng yuklash to'xtatiladi. Qaytaradi: (fayl, ma'lumot, 1 ta qolgan bo'lak uchun hisoblagich).</summary>
    private static async Task<(Node Node, byte[] Data)> InterruptedAsync(Env e)
    {
        e.Engine.PauseQueue();
        var d = Data(); var n = await e.PutAsync(@"\iso.bin", d);
        int calls = 0;
        e.Tg.UploadGate = ct => Interlocked.Increment(ref calls) >= 3 ? Task.Delay(Timeout.Infinite, ct) : Task.CompletedTask;
        e.Engine.ResumeQueue();
        await WaitFor(() => Volatile.Read(ref calls) >= 3 && Count(e) == 2 && e.Engine.GetUploadQueue() is [{ State: UploadItemState.Uploading }]);
        e.Engine.PauseUpload(n.Id);
        await WaitFor(() => e.Engine.GetUploadQueue() is [{ State: UploadItemState.Paused }]);
        return (n, d);
    }

    [Fact]
    public async Task Interrupted_Upload_KeepsFinishedChunks_AndResumesWithMissingOnly()
    {
        await using var e = await Env.CreateAsync();
        var (n, d) = await InterruptedAsync(e);
        Assert.Equal(2, Count(e)); // tayyor bo'laklar o'chirilmadi

        int uploads = 0;
        e.Tg.UploadGate = _ => { Interlocked.Increment(ref uploads); return Task.CompletedTask; };
        e.Engine.ResumeUpload(n.Id);
        await WaitFor(() => e.Engine.GetUploadQueue().Count == 0);
        Assert.Equal(1, uploads);       // faqat yetishmagan bo'lak yuklandi
        Assert.Equal(3, Count(e));      // yetim/dublikat yo'q
        Assert.Equal(d, await e.ReadAllAsync(n.Id, d.Length));
        Assert.False(Directory.EnumerateFiles(Path.Combine(e.Dir, "outbox.txt.partial")).Any()); // yozuv tozalandi
    }

    [Fact]
    public async Task Resume_AfterRestart_UsesPersistedRecord()
    {
        await using var e = await Env.CreateAsync();
        var (n, d) = await InterruptedAsync(e);
        await e.Engine.DisposeAsync(); await Env.CreateAsync(reuse: e); // dastur yopilib qayta ochildi
        int uploads = 0;
        e.Tg.UploadGate = _ => { Interlocked.Increment(ref uploads); return Task.CompletedTask; };
        e.Engine.ResumeUpload(n.Id);
        await WaitFor(() => e.Engine.GetUploadQueue().Count == 0);
        Assert.Equal(1, uploads);
        Assert.Equal(3, Count(e));
        Assert.Equal(d, await e.ReadAllAsync(n.Id, d.Length));
    }

    [Fact]
    public async Task Resume_WithoutLocalRecord_DiscoversChunksFromChannelCaptions()
    {
        await using var e = await Env.CreateAsync();
        var (n, d) = await InterruptedAsync(e);
        Directory.Delete(Path.Combine(e.Dir, "outbox.txt.partial"), true); // mahalliy yozuv yo'qolgan
        int uploads = 0;
        e.Tg.UploadGate = _ => { Interlocked.Increment(ref uploads); return Task.CompletedTask; };
        e.Engine.ResumeUpload(n.Id);
        await WaitFor(() => e.Engine.GetUploadQueue().Count == 0);
        Assert.Equal(1, uploads);
        Assert.Equal(3, Count(e));
        Assert.Equal(d, await e.ReadAllAsync(n.Id, d.Length));
    }

    [Fact]
    public async Task ChangedFile_DeletesStaleChunks_AndUploadsAll()
    {
        await using var e = await Env.CreateAsync();
        var (n, _) = await InterruptedAsync(e);
        // fayl mazmuni o'zgardi (boshqa SHA): eski bo'laklar yaroqsiz
        await e.Engine.PrepareWriteAsync(n.Id, true);
        var d2 = Data(); e.Engine.Write(n.Id, 0, d2);
        e.Tg.UploadGate = null;
        e.Engine.ResumeUpload(n.Id);
        await e.Engine.FlushAsync(n.Id);
        await WaitFor(() => e.Engine.GetUploadQueue().Count == 0);
        Assert.Equal(3, Count(e));   // eskilari o'chdi, yangi 3 tasi
        Assert.Equal(d2, await e.ReadAllAsync(n.Id, d2.Length));
    }

    [Fact]
    public async Task CancelUpload_RemovesPartialChunksFromTelegram()
    {
        await using var e = await Env.CreateAsync();
        var (n, d) = await InterruptedAsync(e);
        e.Engine.CancelUpload(n.Id);
        await WaitFor(() => Count(e) == 0);
        Assert.Equal(d.Length, e.Engine.Stat(@"\iso.bin")!.Size);
        Assert.Equal(d, await e.ReadAllAsync(n.Id, d.Length)); // mahalliy nusxa qoladi
    }

    [Fact]
    public async Task DeleteFile_WhileUploading_AbortsAtOnce_AndNextFileProceeds()
    {
        await using var e = await Env.CreateAsync();
        e.Engine.PauseQueue();
        var big = await e.PutAsync(@"\big.bin", Data());
        var small = await e.PutAsync(@"\small.txt", new byte[10]);
        e.Tg.UploadGate = ct => Task.Delay(Timeout.Infinite, ct);   // birinchi yuklash "osilib" turadi
        e.Engine.ResumeQueue();
        await WaitFor(() => e.Engine.GetUploadQueue().Any(q => q.State == UploadItemState.Uploading));
        e.Tg.UploadGate = _ => Task.CompletedTask;
        e.Engine.Delete(@"\big.bin");                                // faol yuklash o'chirildi
        await WaitFor(() => e.Engine.GetUploadQueue().Count == 0, 20_000);
        Assert.NotNull(e.Engine.Stat(@"\small.txt"));
        Assert.Equal(1, Count(e));                                   // faqat small.txt Telegram'da, big yetim bo'laklari yo'q
    }

    [Fact]
    public async Task DeleteFile_RemovesPartialChunksFromTelegram()
    {
        await using var e = await Env.CreateAsync();
        await InterruptedAsync(e);
        e.Engine.Delete(@"\iso.bin");
        await WaitFor(() => Count(e) == 0);
    }

    [Fact]
    public async Task QueuedFile_KeepsSizeAfterRestart_AndCancelAfterRestartKeepsSize()
    {
        await using var e = await Env.CreateAsync();
        e.Engine.PauseQueue();
        var d = Data(); var n = await e.PutAsync(@"\q.bin", d);
        await e.Engine.DisposeAsync(); await Env.CreateAsync(reuse: e);
        Assert.Equal(d.Length, e.Engine.Stat(@"\q.bin")!.Size);
        e.Engine.CancelUpload(n.Id);
        Assert.Equal(d.Length, e.Engine.Stat(@"\q.bin")!.Size);
        Assert.Equal(d, await e.ReadAllAsync(n.Id, d.Length));
    }

    [Fact]
    public async Task QueuePause_SurvivesRestart()
    {
        await using var e = await Env.CreateAsync();
        e.Engine.PauseQueue();
        await e.Engine.DisposeAsync(); await Env.CreateAsync(reuse: e);
        Assert.True(e.Engine.QueuePaused);
        e.Engine.ResumeQueue();
        await e.Engine.DisposeAsync(); await Env.CreateAsync(reuse: e);
        Assert.False(e.Engine.QueuePaused);
    }
}

public class UploadResumeDiscoveryTests
{
    private static int Count2(Env e) => e.Tg.ReadHistoryAsync(e.Ch, 0, default).ToBlockingEnumerable().Count();

    [Fact]
    public async Task Orphans_AreFound_EvenIfAnotherFileWasUploadedAfterwards()
    {
        await using var e = await Env.CreateAsync();
        e.Engine.PauseQueue();
        var d = RandomNumberGenerator.GetBytes(5 * 1024 * 1024);
        var n = await e.PutAsync(@"\iso.bin", d);
        int calls = 0;
        e.Tg.UploadGate = ct => Interlocked.Increment(ref calls) >= 3 ? Task.Delay(Timeout.Infinite, ct) : Task.CompletedTask;
        e.Engine.ResumeQueue();
        // 2 bo'lak tayyor va 3-sida osilib turganini ANIQ kutamiz (vaqtga tayanmaymiz: yuklama ostida 100 ms yetmasdi)
        for (int i = 0; i < 500 && !(Volatile.Read(ref calls) >= 3 && Count2(e) == 2 && e.Engine.GetUploadQueue() is [{ State: UploadItemState.Uploading }]); i++) await Task.Delay(20);
        e.Engine.PauseUpload(n.Id);
        for (int i = 0; i < 500 && !(e.Engine.GetUploadQueue() is [{ State: UploadItemState.Paused }]); i++) await Task.Delay(20);
        // pauzadagi fayl oynada 0% emas, ~66% ko'rinadi
        Assert.InRange(e.Engine.GetUploadQueue()[0].Fraction, 0.5, 0.9);
        Directory.Delete(Path.Combine(e.Dir, "outbox.txt.partial"), true);
        e.Tg.UploadGate = null;
        await e.PutAsync(@"\later.bin", RandomNumberGenerator.GetBytes(30_000)); // keyin boshqa fayl yuklandi
        int uploads = 0;
        e.Tg.UploadGate = _ => { Interlocked.Increment(ref uploads); return Task.CompletedTask; };
        e.Engine.ResumeUpload(n.Id);
        for (int i = 0; i < 500 && e.Engine.GetUploadQueue().Count > 0; i++) await Task.Delay(20);
        Assert.Equal(1, uploads);
        Assert.Equal(4, e.Tg.ReadHistoryAsync(e.Ch, 0, default).ToBlockingEnumerable().Count());
    }
}

public class ChunkSizeChangeTests
{
    [Fact]
    public async Task Files_UploadedWithOneChunkSize_AreReadableAfterChunkSizeChanges()
    {
        await using var e = await Env.CreateAsync(chunk: 2 * Env.MiB);
        var d = RandomNumberGenerator.GetBytes(5 * 1024 * 1024 + 123); // 2 MiB bo'lak => 3 bo'lak
        var n = await e.PutAsync(@"\a.bin", d);
        Assert.Equal(3, e.Meta.Get(n.Id)!.Current!.Chunks.Count);

        await e.Engine.DisposeAsync();
        await Env.CreateAsync(reuse: e, chunk: 3 * Env.MiB, cacheMax: 64 * Env.MiB); // sozlama o'zgardi, kesh va metadata o'sha
        Assert.Equal(d, await e.ReadAllAsync(n.Id, d.Length));

        // yangi fayl yangi o'lchamda yuklanadi, eskisi esa baribir o'qiladi
        var d2 = RandomNumberGenerator.GetBytes(7 * 1024 * 1024);
        var n2 = await e.PutAsync(@"\b.bin", d2);
        Assert.Equal(3, e.Meta.Get(n2.Id)!.Current!.Chunks.Count); // 3 MiB: 3+3+1
        Assert.Equal(d2, await e.ReadAllAsync(n2.Id, d2.Length));
        Assert.Equal(d, await e.ReadAllAsync(n.Id, d.Length));
    }
}

public class ResumeAfterChunkSizeChangeTests
{
    private static int Count(Env e) => e.Tg.ReadHistoryAsync(e.Ch, 0, default).ToBlockingEnumerable().Count();

    private static async Task<(Node, byte[])> InterruptAsync(Env e)
    {
        e.Engine.PauseQueue();
        var d = RandomNumberGenerator.GetBytes(5 * 1024 * 1024); // 2 MiB bo'lak => 3 bo'lak
        var n = await e.PutAsync(@"\iso.bin", d);
        int calls = 0;
        e.Tg.UploadGate = ct => Interlocked.Increment(ref calls) >= 3 ? Task.Delay(Timeout.Infinite, ct) : Task.CompletedTask;
        e.Engine.ResumeQueue();
        for (int i = 0; i < 500 && !(Volatile.Read(ref calls) >= 3 && Count(e) == 2 && e.Engine.GetUploadQueue() is [{ State: UploadItemState.Uploading }]); i++) await Task.Delay(20);
        e.Engine.PauseUpload(n.Id);
        for (int i = 0; i < 500 && !(e.Engine.GetUploadQueue() is [{ State: UploadItemState.Paused }]); i++) await Task.Delay(20);
        return (n, d);
    }

    [Theory]
    [InlineData(false)] // mahalliy yozuv bor
    [InlineData(true)]  // yozuv yo'qolgan: kanal caption'laridan aniqlanadi
    public async Task Resume_UsesOriginalChunkSize_EvenIfSettingChanged(bool deleteRecord)
    {
        await using var e = await Env.CreateAsync(chunk: 2 * Env.MiB);
        var (n, d) = await InterruptAsync(e);
        await e.Engine.DisposeAsync();
        if (deleteRecord) Directory.Delete(Path.Combine(e.Dir, "outbox.txt.partial"), true);
        await Env.CreateAsync(reuse: e, chunk: 3 * Env.MiB); // sozlama o'zgardi
        int uploads = 0;
        e.Tg.UploadGate = _ => { Interlocked.Increment(ref uploads); return Task.CompletedTask; };
        e.Engine.ResumeUpload(n.Id);
        for (int i = 0; i < 500 && e.Engine.GetUploadQueue().Count > 0; i++) await Task.Delay(20);
        Assert.Equal(1, uploads);   // faqat qolgan bo'lak
        Assert.Equal(3, Count(e));  // eski hajm (2 MiB) bilan tugatildi, dublikat yo'q
        Assert.Equal(d, await e.ReadAllAsync(n.Id, d.Length));
    }
}

public class IntegrityTests
{
    [Fact]
    public async Task Verify_ReportsHealthy_ThenFindsMissingChunk()
    {
        await using var e = await Env.CreateAsync();
        var d = RandomNumberGenerator.GetBytes(5 * 1024 * 1024);
        e.Engine.CreateFolder(@"\docs");
        var n = await e.PutAsync(@"\docs\a.bin", d);
        await e.PutAsync(@"\ok.bin", RandomNumberGenerator.GetBytes(10_000));
        var healthy = await e.Engine.VerifyIntegrityAsync();
        Assert.True(healthy.IsHealthy);
        Assert.Equal(2, healthy.FilesChecked);
        Assert.Equal(4, healthy.ChunksChecked);

        var second = e.Meta.Get(n.Id)!.Current!.Chunks[1];
        await e.Tg.DeleteMessagesAsync(e.Ch, [second.MessageId], default);
        var r = await e.Engine.VerifyIntegrityAsync();
        var p = Assert.Single(r.Problems);
        Assert.Equal(IntegrityProblemKind.MissingChunks, p.Kind);
        Assert.Equal(@"\docs\a.bin", p.Path);
        Assert.Contains("2 / 3", p.Detail);
    }
}
