namespace TgDisk.Presentation;

/// <summary>Kunlik sinxronlash jadvali: "HH:mm" vaqtni tekshiradi va keyingi ishga tushish payti hisoblaydi.</summary>
public static class SyncSchedule
{
    /// <summary>"7:5" / "07:05" / "07.05" → "07:05"; noto'g'ri yoki bo'sh → "" (o'chiq).</summary>
    public static string Normalize(string? text) => TryParse(text, out var t) ? $"{t.Hours:00}:{t.Minutes:00}" : "";

    public static bool TryParse(string? text, out TimeSpan time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Trim().Split(':', '.', ' ');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var h) || !int.TryParse(parts[1], out var m)) return false;
        if (h is < 0 or > 23 || m is < 0 or > 59) return false;
        time = new TimeSpan(h, m, 0);
        return true;
    }

    /// <summary>Hozirdan keyingi (qat'iy keyingi) shu soat:daqiqa. Jadval o'chiq bo'lsa null.</summary>
    public static DateTime? Next(DateTime now, string? text)
    {
        if (!TryParse(text, out var t)) return null;
        var today = now.Date + t;
        return today > now ? today : today.AddDays(1);
    }
}
