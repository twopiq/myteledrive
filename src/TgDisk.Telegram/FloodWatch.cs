namespace TgDisk.Telegram;

/// <summary>Hozir Telegram FLOOD_WAIT sababli kutilayotgan operatsiyalar (UI "Telegram N soniya kutdirmoqda" deb ko'rsatishi uchun).</summary>
public static class FloodWatch
{
    private static readonly object Gate = new();
    private static readonly Dictionary<Guid, (string Op, DateTimeOffset Until)> Active = [];

    /// <summary>Kutish ro'yxati o'zgarganda chaqiriladi (istalgan oqimdan).</summary>
    public static event Action? Changed;

    /// <summary>Eng uzoq davom etadigan hozirgi kutish; yo'q bo'lsa null.</summary>
    public static (string Op, int SecondsLeft)? Current
    {
        get
        {
            lock (Gate)
            {
                if (Active.Count == 0) return null;
                var top = Active.Values.OrderByDescending(v => v.Until).First();
                return (top.Op, Math.Max(0, (int)Math.Ceiling((top.Until - DateTimeOffset.UtcNow).TotalSeconds)));
            }
        }
    }

    internal static IDisposable Begin(string op, TimeSpan wait)
    {
        var id = Guid.NewGuid();
        lock (Gate) Active[id] = (op, DateTimeOffset.UtcNow + wait);
        Changed?.Invoke();
        return new Scope(id);
    }

    private sealed class Scope(Guid id) : IDisposable
    {
        public void Dispose() { lock (Gate) Active.Remove(id); Changed?.Invoke(); }
    }
}
