using TgDisk.Core.Models;

namespace TgDisk.Core.Tests;

public class HlcTests
{
    private static readonly DateTimeOffset T = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Tick_IsStrictlyIncreasing_EvenWithFrozenWallClock()
    {
        var h = Hlc.Zero(Guid.NewGuid());
        var a = h.Tick(T); var b = a.Tick(T); var c = b.Tick(T.AddTicks(-5));
        Assert.True(a.CompareTo(b) < 0 && b.CompareTo(c) < 0);
    }

    [Fact]
    public void Receive_OutranksBothLocalAndRemote()
    {
        var local = Hlc.Zero(Guid.NewGuid()).Tick(T);
        var remote = Hlc.Zero(Guid.NewGuid()).Tick(T.AddSeconds(10));
        var merged = local.Receive(remote, T);
        Assert.True(merged.CompareTo(local) > 0);
        Assert.True(merged.WallTicks >= remote.WallTicks);
        Assert.True(merged.Counter > remote.Counter);
    }
}
