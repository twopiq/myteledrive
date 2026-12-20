using TgDisk.Engine;

namespace TgDisk.Presentation;

/// <summary>Yuklash holatini foydalanuvchi uchun matnga aylantiradi (uz/en/ru, <see cref="Strings"/> orqali).</summary>
public static class UploadProgressText
{
    public static string Duration(TimeSpan t)
    {
        int total = (int)Math.Ceiling(t.TotalSeconds);
        if (total >= 3600) return Strings.DurHours(total / 3600, total % 3600 / 60);
        if (total >= 60) return Strings.DurMinutes((total + 30) / 60);
        return Strings.DurSeconds(Math.Max(total, 1));
    }

    public static string Full(UploadProgressInfo p)
    {
        int pct = (int)Math.Floor(p.Fraction * 100);
        if (p.Phase == UploadPhase.Hashing) return Strings.UpHashing(p.Name, pct);
        string speed = p.BytesPerSecond > 0 ? FileManagerViewModel.FormatSize((long)p.BytesPerSecond) + "/s" : "";
        return Strings.UpProgress(p.Name, pct, FileManagerViewModel.FormatSize(p.Done), FileManagerViewModel.FormatSize(p.Total),
            speed, p.Eta is { } e ? Duration(e) : null, p.QueuedFiles);
    }

    /// <summary>Tray tooltip uchun qisqa ko'rinish ("45% · ~8 daq").</summary>
    public static string Short(UploadProgressInfo p) =>
        Strings.UpShort((int)Math.Floor(p.Fraction * 100), p.Phase == UploadPhase.Uploading && p.Eta is { } e ? Duration(e) : null);
}
