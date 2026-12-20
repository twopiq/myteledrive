using TgDisk.Engine;

namespace TgDisk.Engine.Tests;

public class UploadProgressTests
{
    private sealed class FakeTime : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan t) => _ticks += (long)(t.TotalSeconds * 1000);
    }

    [Fact]
    public void Idle_has_no_snapshot()
    {
        var t = new UploadProgressTracker(new FakeTime());
        Assert.Null(t.Snapshot());
    }

    [Fact]
    public void Hashing_phase_reports_fraction_without_eta()
    {
        var t = new UploadProgressTracker(new FakeTime());
        t.Begin("a.bin", 1000, 0, 0); t.ReportHashed(250);
        var s = t.Snapshot()!;
        Assert.Equal(UploadPhase.Hashing, s.Phase); Assert.Equal(0.25, s.Fraction); Assert.Null(s.Eta);
    }

    [Fact]
    public void Upload_speed_and_eta_include_queue()
    {
        var clock = new FakeTime(); var t = new UploadProgressTracker(clock);
        t.Begin("a.bin", 1000, 2, 500); t.StartUploading();
        clock.Advance(TimeSpan.FromSeconds(1)); t.ReportUploaded(100);
        clock.Advance(TimeSpan.FromSeconds(1)); t.ReportUploaded(200);
        var s = t.Snapshot()!;
        Assert.Equal(UploadPhase.Uploading, s.Phase);
        Assert.Equal(100, s.BytesPerSecond, 1);                 // 200 bayt / 2 s
        Assert.Equal(TimeSpan.FromSeconds(13), s.Eta);           // (800 + 500) / 100
        Assert.Equal(0.2, s.Fraction); Assert.Equal(2, s.QueuedFiles);
    }

    [Fact]
    public void Progress_never_goes_backwards_and_is_clamped()
    {
        var clock = new FakeTime(); var t = new UploadProgressTracker(clock);
        t.Begin("a", 100, 0, 0); t.StartUploading();
        clock.Advance(TimeSpan.FromSeconds(1)); t.ReportUploaded(60);
        clock.Advance(TimeSpan.FromSeconds(1)); t.ReportUploaded(10);   // qayta urinish
        Assert.Equal(60, t.Snapshot()!.Done);
        t.ReportUploaded(500);
        Assert.Equal(100, t.Snapshot()!.Done);
    }

    [Fact]
    public void Old_samples_leave_the_window_and_end_clears()
    {
        var clock = new FakeTime(); var t = new UploadProgressTracker(clock);
        t.Begin("a", 10_000, 0, 0); t.StartUploading();
        clock.Advance(TimeSpan.FromSeconds(1)); t.ReportUploaded(5000);   // tez boshlanish
        clock.Advance(TimeSpan.FromSeconds(30)); t.ReportUploaded(5100);  // keyin sekinlashdi
        clock.Advance(TimeSpan.FromSeconds(1)); t.ReportUploaded(5200);
        Assert.True(t.Snapshot()!.BytesPerSecond < 200);                  // eski tez qism oynadan chiqdi
        t.End(); Assert.Null(t.Snapshot());
    }

    [Fact]
    public async Task Engine_has_no_progress_after_upload()
    {
        var tg = new TgDisk.Telegram.FakeTelegramGateway();
        await tg.BeginLoginAsync("+1", default); await tg.SubmitLoginAsync("12345", default);
        var dir = Path.Combine(Path.GetTempPath(), "up-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var meta = new TgDisk.Core.Metadata.MetadataStore(Path.Combine(dir, "i"), Guid.NewGuid());
            await using var e = new DriveEngine(meta, tg, await tg.EnsureChannelAsync("TgDisk", default), new BlockCache(Path.Combine(dir, "c"), 1 << 20),
                Path.Combine(dir, "s"), Path.Combine(dir, "o.txt"), new EngineOptions(2 << 20, 0), new TgDisk.Telegram.FloodPolicy((_, _) => Task.CompletedTask));
            var n = e.CreateFile("a.bin");
            await e.PrepareWriteAsync(n.Id, true); e.Write(n.Id, 0, new byte[3 << 20]);
            await e.FlushAsync(n.Id);
            Assert.Null(e.UploadProgress); Assert.Equal(0, e.PendingUploads);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}

public class UploadRetryTests
{
    /// <summary>Regressiya (Windows'da topilgan): vaqtinchalik xatodan keyin gateway oqimni yopadi — qayta urinish YANGI oqim bilan bo'lishi kerak.</summary>
    [Fact]
    public async Task Transient_failure_retries_with_fresh_stream_and_succeeds()
    {
        var tg = new TgDisk.Telegram.FakeTelegramGateway();
        await tg.BeginLoginAsync("+1", default); await tg.SubmitLoginAsync("12345", default);
        var dir = Path.Combine(Path.GetTempPath(), "rt-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var meta = new TgDisk.Core.Metadata.MetadataStore(Path.Combine(dir, "i"), Guid.NewGuid());
            await using var e = new DriveEngine(meta, tg, await tg.EnsureChannelAsync("TgDisk", default), new BlockCache(Path.Combine(dir, "c"), 1 << 20),
                Path.Combine(dir, "s"), Path.Combine(dir, "o.txt"), new EngineOptions(2 << 20, 0), new TgDisk.Telegram.FloodPolicy((_, _) => Task.CompletedTask));
            var data = new byte[3 << 20]; new Random(1).NextBytes(data);
            var n = e.CreateFile("a.bin");
            await e.PrepareWriteAsync(n.Id, true); e.Write(n.Id, 0, data);
            tg.TransientNext = 2;
            await e.FlushAsync(n.Id);
            var back = new byte[data.Length];
            Assert.Equal(data.Length, await e.ReadAsync(n.Id, 0, back));
            Assert.Equal(data, back);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    /// <summary>Regressiya (Windows): yuklanayotgan faylni o'qish (masalan .exe ishga tushirish) yuklash tugashini KUTMASligi kerak.</summary>
    [Fact]
    public async Task Read_during_upload_does_not_block_on_upload()
    {
        var tg = new TgDisk.Telegram.FakeTelegramGateway();
        await tg.BeginLoginAsync("+1", default); await tg.SubmitLoginAsync("12345", default);
        var dir = Path.Combine(Path.GetTempPath(), "rb-" + Guid.NewGuid().ToString("N"));
        var release = new TaskCompletionSource();
        try
        {
            using var meta = new TgDisk.Core.Metadata.MetadataStore(Path.Combine(dir, "i"), Guid.NewGuid());
            await using var e = new DriveEngine(meta, tg, await tg.EnsureChannelAsync("TgDisk", default), new BlockCache(Path.Combine(dir, "c"), 1 << 20),
                Path.Combine(dir, "s"), Path.Combine(dir, "o.txt"), new EngineOptions(2 << 20, 0), new TgDisk.Telegram.FloodPolicy((_, _) => Task.CompletedTask));
            var data = new byte[3 << 20]; new Random(2).NextBytes(data);
            var n = e.CreateFile("b.bin");
            await e.PrepareWriteAsync(n.Id, true); e.Write(n.Id, 0, data);
            tg.UploadGate = ct => release.Task;
            var flush = e.FlushAsync(n.Id);
            await Task.Delay(300); // yuklash Gate'ni ushlab, Telegram'da kutmoqda
            var back = new byte[1 << 20];
            var read = e.ReadAsync(n.Id, 1 << 20, back);
            Assert.Same(read, await Task.WhenAny(read, Task.Delay(5000))); // yuklash tugamagan bo'lsa ham o'qish qaytishi shart
            Assert.Equal(1 << 20, await read);
            Assert.Equal(data.AsSpan(1 << 20, 1 << 20).ToArray(), back);
            release.SetResult();
            await flush;
        }
        finally { release.TrySetResult(); try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    /// <summary>Regressiya (Windows logi: "Yuklash xatosi: Tugun topilmadi"): yuklash paytida fayl o'chirilsa — xato emas, yetim bo'laklar tozalanadi.</summary>
    [Fact]
    public async Task Node_deleted_during_upload_cleans_up_without_error()
    {
        var tg = new TgDisk.Telegram.FakeTelegramGateway();
        await tg.BeginLoginAsync("+1", default); await tg.SubmitLoginAsync("12345", default);
        var dir = Path.Combine(Path.GetTempPath(), "dd-" + Guid.NewGuid().ToString("N"));
        var release = new TaskCompletionSource();
        try
        {
            using var meta = new TgDisk.Core.Metadata.MetadataStore(Path.Combine(dir, "i"), Guid.NewGuid());
            var ch = await tg.EnsureChannelAsync("TgDisk", default);
            await using var e = new DriveEngine(meta, tg, ch, new BlockCache(Path.Combine(dir, "c"), 1 << 20),
                Path.Combine(dir, "s"), Path.Combine(dir, "o.txt"), new EngineOptions(2 << 20, 0), new TgDisk.Telegram.FloodPolicy((_, _) => Task.CompletedTask));
            var data = new byte[3 << 20]; new Random(3).NextBytes(data);
            var n = e.CreateFile("c.bin");
            await e.PrepareWriteAsync(n.Id, true); e.Write(n.Id, 0, data);
            int calls = 0;
            tg.UploadGate = async _ => { if (Interlocked.Increment(ref calls) == 2) { meta.Delete(n.Id); } await Task.CompletedTask; };
            await e.FlushAsync(n.Id); // istisno chiqmasligi kerak
            int files = 0;
            await foreach (var m in tg.ReadHistoryAsync(ch, 0, default)) if (m.Document is not null) files++;
            Assert.Equal(0, files);
        }
        finally { release.TrySetResult(); try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
