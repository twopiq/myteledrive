namespace TgDisk.Core.Models;

/// <summary>Gibrid mantiqiy soat (Hybrid Logical Clock): qurilmalar o'rtasida tartibni belgilaydi.</summary>
public readonly record struct Hlc(long WallTicks, int Counter, Guid DeviceId) : IComparable<Hlc>
{
    public static Hlc Zero(Guid deviceId) => new(0, 0, deviceId);

    /// <summary>Mahalliy hodisa uchun keyingi qiymat.</summary>
    public Hlc Tick(DateTimeOffset now)
    {
        long wall = now.UtcTicks;
        return wall > WallTicks ? this with { WallTicks = wall, Counter = 0 }
                                : this with { Counter = Counter + 1 };
    }

    /// <summary>Masofaviy qiymatni qabul qilganda soatni birlashtiradi.</summary>
    public Hlc Receive(Hlc remote, DateTimeOffset now)
    {
        long wall = Math.Max(Math.Max(WallTicks, remote.WallTicks), now.UtcTicks);
        int counter = wall == WallTicks && wall == remote.WallTicks ? Math.Max(Counter, remote.Counter) + 1
                    : wall == WallTicks ? Counter + 1
                    : wall == remote.WallTicks ? remote.Counter + 1
                    : 0;
        return new Hlc(wall, counter, DeviceId);
    }

    public int CompareTo(Hlc other)
    {
        int c = WallTicks.CompareTo(other.WallTicks);
        if (c != 0) return c;
        c = Counter.CompareTo(other.Counter);
        return c != 0 ? c : DeviceId.CompareTo(other.DeviceId);
    }
}
