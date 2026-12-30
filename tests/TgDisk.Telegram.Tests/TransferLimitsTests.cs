using TgDisk.Telegram;

namespace TgDisk.Telegram.Tests;

public class TransferLimitsTests
{
    [Fact]
    public async Task RateLimiter_PacesBytes_ToConfiguredRate()
    {
        long now = 0; var waits = new List<TimeSpan>();
        var rl = new RateLimiter(() => 1000, () => now, (d, _) => { waits.Add(d); now += d.Ticks; return Task.CompletedTask; });
        for (int i = 0; i < 5; i++) await rl.WaitAsync(500, default);   // 2500 bayt @ 1000 B/s
        Assert.Equal(2.0, TimeSpan.FromTicks(now).TotalSeconds, 3);     // oxirgisi kutilmaydi: 4 x 0.5 s
        Assert.Equal(4, waits.Count);
    }

    [Fact]
    public async Task RateLimiter_ZeroRate_NeverWaits()
    {
        var rl = new RateLimiter(() => 0, () => 0, (_, _) => throw new InvalidOperationException());
        await rl.WaitAsync(1 << 30, default);
    }

    [Fact]
    public void Schedule_ActiveHours_IncludingOvernight()
    {
        var always = new LimitSettings(100, 100, 0, 0);
        Assert.True(always.ActiveAt(new DateTime(2026, 1, 1, 13, 0, 0)));
        var work = new LimitSettings(100, 100, 9, 18);
        Assert.True(work.ActiveAt(new DateTime(2026, 1, 1, 9, 0, 0)));
        Assert.False(work.ActiveAt(new DateTime(2026, 1, 1, 18, 0, 0)));
        var night = new LimitSettings(100, 200, 22, 7);
        Assert.True(night.ActiveAt(new DateTime(2026, 1, 1, 23, 0, 0)));
        Assert.True(night.ActiveAt(new DateTime(2026, 1, 1, 6, 59, 0)));
        Assert.False(night.ActiveAt(new DateTime(2026, 1, 1, 12, 0, 0)));
        Assert.Equal(0, night.UploadAt(new DateTime(2026, 1, 1, 12, 0, 0)));
        Assert.Equal(200, night.DownloadAt(new DateTime(2026, 1, 1, 23, 0, 0)));
    }

    [Fact]
    public async Task ThrottledStream_ReadsAllData_AndCharges()
    {
        long charged = 0;
        var rl = new RateLimiter(() => 1_000_000, () => 0, (_, _) => Task.CompletedTask);
        var data = new byte[100_000]; new Random(1).NextBytes(data);
        using var s = new ThrottledStream(new MemoryStream(data), rl);
        var buf = new byte[30_000]; var ms = new MemoryStream();
        int n; while ((n = await s.ReadAsync(buf, 0, buf.Length, default)) > 0) { ms.Write(buf, 0, n); charged += n; }
        Assert.Equal(data, ms.ToArray()); Assert.Equal(data.Length, charged);
    }
}

public class RateChangeTests
{
    [Fact]
    public async Task RateChanged_FiresOnlyWhenEffectiveRateChanges()
    {
        long rate = 0; var seen = new List<long>();
        var rl = new RateLimiter(() => rate, () => 0, (_, _) => Task.CompletedTask) { RateChanged = seen.Add };
        await rl.WaitAsync(10, default); rate = 100; await rl.WaitAsync(10, default); await rl.WaitAsync(10, default);
        rate = 0; await rl.WaitAsync(10, default);
        Assert.Equal([100L, 0L], seen);
    }

    [Fact]
    public void EffectiveNow_FollowsSchedule()
    {
        var old = TransferLimits.Settings;
        try
        {
            TransferLimits.Settings = new LimitSettings(1024, 2048, 9, 18);
            Assert.Equal((1024L, 2048L), TransferLimits.EffectiveNow(new DateTime(2026, 1, 1, 10, 0, 0)));
            Assert.Equal((0L, 0L), TransferLimits.EffectiveNow(new DateTime(2026, 1, 1, 20, 0, 0)));
        }
        finally { TransferLimits.Settings = old; }
    }
}

public class LimiterRecoveryTests
{
    [Fact]
    public async Task LongQueue_IsReleasedQuickly_WhenLimitIsRemoved()
    {
        long rate = 1;                                            // 1 B/s: 500 KiB = ~6 kun
        long now = 0; int slices = 0;
        var rl = new RateLimiter(() => rate, () => now, (d, _) => { slices++; now += d.Ticks; rate = 0; return Task.CompletedTask; });
        await rl.WaitAsync(512 * 1024, default);                  // birinchi chaqiruv kutmaydi
        await rl.WaitAsync(512 * 1024, default);                  // ikkinchisi katta kutish rejalaydi, lekin chegara 0 bo'ldi
        Assert.Equal(1, slices);                                  // bitta bo'lak (<=1 s) kutdi va chiqdi
        Assert.True(TimeSpan.FromTicks(now) <= TimeSpan.FromSeconds(1));
    }
}
