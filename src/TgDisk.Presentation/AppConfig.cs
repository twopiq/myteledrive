using System.Text.Json;
using System.Text.RegularExpressions;

namespace TgDisk.Presentation;

/// <summary>config.json (sirsiz). Sxema versiyasi bilan.</summary>
public sealed record AppConfig
{
    public int SchemaVersion { get; init; } = 1;
    public Guid DeviceId { get; init; } = Guid.NewGuid();
    public string DriveLetter { get; init; } = "T:";
    public int ChunkSizeMiB { get; init; } = 128;
    /// <summary>Bir vaqtda yuboriladigan 512 KiB qismlar soni (IDM'dagi "ulanishlar" kabi). 1..10; Telegram FLOOD_WAIT bersa, kamaytiring.</summary>
    public int ParallelTransfers { get; init; } = 10;
    /// <summary>Telegram'ga yuklanmaydigan fayl nomlari (glob: * va ?). Vaqtinchalik fayllar (Office, brauzer, tizim) shu yerda.</summary>
    public string[] ExcludePatterns { get; init; } =
        ["~$*", "*.tmp", ".~lock.*", "*.crdownload", "*.swp", "Thumbs.db", "desktop.ini", ".DS_Store"];
    /// <summary>Kanalga forward qilingan/qo'lda tashlangan fayllar diskda "Telegram" papkasida ko'rinsin.</summary>
    public bool ImportChannelFiles { get; init; } = true;
    /// <summary>Import qilingan fayllar "Telegram" ichida turi bo'yicha papkalarga (Rasmlar, Videolar, ...) ajratilsin.</summary>
    public bool ImportByCategory { get; init; } = true;
    /// <summary>Papkani avtomatik zaxiralash vazifalari (Windows papkasi → T:\Backup\Nom, bir tomonlama).</summary>
    public TgDisk.Engine.BackupJob[] BackupJobs { get; init; } = [];
    /// <summary>"TgDisk · Nom" nomli o'z kanallari avtomatik papka bo'lsin; papka/kanal nomi ikki tomonga o'zgarsin; kanalga tashlangan fayllar ko'rinsin.</summary>
    public bool SyncChannelFolders { get; init; } = true;
    /// <summary>Ulashish serveri: true — tarmoqdagi boshqa qurilmalar ham havolani ocha oladi (standart: faqat shu kompyuter).</summary>
    public bool ShareLan { get; init; } = false;
    /// <summary>Ulashish serveri porti (0 — har safar tasodifiy; havola URL'i portga bog'liq, shuning uchun qat'iy port tavsiya etiladi).</summary>
    public int SharePort { get; init; } = 0;
    /// <summary>Papka ochilganda rasm/video/PDF/dastur fayllari boshi fonda oldindan yuklansin (ikonka va eskizlar tezroq chiqadi).</summary>
    public bool ThumbnailPrefetch { get; init; } = true;
    /// <summary>Har kuni shu vaqtda ("HH:mm") qo'shimcha sinxronlash; bo'sh — o'chiq.</summary>
    public string DailySyncTime { get; init; } = "";
    /// <summary>Fayl to'liq o'qib bo'lingach kesh bloklari DARHOL o'chirilsin (standart: yo'q — kesh dastur yopilganda tozalanadi).</summary>
    public bool EvictCacheEarly { get; init; } = false;
    /// <summary>Telegram kanalida qo'lda o'chirilgan fayl diskdan ham olib tashlansin (sinxronlashda tekshiriladi).</summary>
    public bool RemoveDeletedFromTelegram { get; init; } = true;
    public int CacheMaxGiB { get; init; } = 2;
    /// <summary>Yuklab bo'lingan fayllarning mahalliy nusxalari (dastur yopilguncha saqlanadi) uchun jami chegara, GiB. 0 — saqlanmaydi.</summary>
    public int RetainedCacheMaxGiB { get; init; } = 20;
    /// <summary>O'chirilgan fayllar Telegram'da shuncha kun saqlanadi (savat). 0 — darhol o'chiriladi.</summary>
    public int TrashRetentionDays { get; init; } = 30;
    /// <summary>Fayl almashtirilganda oldingi versiyalardan nechtasi saqlanadi (Telegram'da joy ishlatadi, bepul). 0 — saqlanmaydi.</summary>
    public int KeepVersions { get; init; } = 3;
    /// <summary>Yuklash tezligi chegarasi, KiB/s (0 — cheklanmagan).</summary>
    public int UploadLimitKiBps { get; init; }
    /// <summary>Yuklab olish tezligi chegarasi, KiB/s (0 — cheklanmagan).</summary>
    public int DownloadLimitKiBps { get; init; }
    /// <summary>Cheklov faqat shu soatlarda amal qiladi [From, To) (masalan 9→18 ish vaqti, 22→7 tun). From == To — doim.</summary>
    public int LimitFromHour { get; init; }
    public int LimitToHour { get; init; }
    public int ReadAheadMiB { get; init; } = 8;
    public int FlushDelaySeconds { get; init; } = 5;
    public string Language { get; init; } = "uz";
    public bool AutoStart { get; init; }
    public string ControlChannelTitle { get; init; } = "TgDisk";
    public int TotalSizeGiB { get; init; } = 1024;
    /// <summary>Indeksni boshqa qurilmalar bilan avtomatik sinxronlash oralig'i (soniya); 0 — o'chiq.</summary>
    public int SyncIntervalSeconds { get; init; } = 300;
    /// <summary>Ildizdagi har bir papka o'z Telegram kanalida saqlansin (kanal soni Telegram limitiga bog'liq).</summary>
    public bool FolderChannels { get; init; }
    /// <summary>"auto": WinFsp bo'lsa u, aks holda WebDAV zaxira; "winfsp": faqat WinFsp; "webdav": har doim WebDAV; "manager": disksiz, faqat ichki fayl menejeri.</summary>
    public string MountMode { get; init; } = "auto";
    /// <summary>Faqat MountMode="cloud" (Windows Cloud Files / Files On-Demand) uchun sinxron papka (NTFS). Bo'sh — %USERPROFILE%\TgDisk.</summary>
    public string? CloudRoot { get; init; }
    /// <summary>Yangi versiyani GitHub Releases'dan tekshirish (faqat oddiy GET, shaxsiy ma'lumot yuborilmaydi).</summary>
    public bool CheckUpdates { get; init; } = true;
    public string UpdateRepo { get; init; } = "twopiq/myteledrive";

    private static readonly Regex Drive = new(@"^[A-Za-z]:$", RegexOptions.Compiled);

    /// <summary>Noto'g'ri qiymatlarni xavfsiz chegaralarga keltiradi.</summary>
    public AppConfig Normalize() => this with
    {
        DriveLetter = Drive.IsMatch(DriveLetter ?? "") ? DriveLetter!.ToUpperInvariant() : "T:",
        // 512 — eski standart qiymat: bitta bo'lak pauza/uzilishda boshidan yuklanadi, shuning uchun 128 ga o'tkaziladi
        ChunkSizeMiB = Math.Clamp(ChunkSizeMiB == 512 ? 128 : ChunkSizeMiB, 64, 3900),
        ParallelTransfers = Math.Clamp(ParallelTransfers, 1, 16),
        ExcludePatterns = (ExcludePatterns ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToArray(),
        CacheMaxGiB = Math.Clamp(CacheMaxGiB, 0, 1024),
        RetainedCacheMaxGiB = Math.Clamp(RetainedCacheMaxGiB, 0, 4096),
        TrashRetentionDays = Math.Clamp(TrashRetentionDays, 0, 3650),
        KeepVersions = Math.Clamp(KeepVersions, 0, 20),
        UploadLimitKiBps = Math.Clamp(UploadLimitKiBps, 0, 10_000_000),
        DownloadLimitKiBps = Math.Clamp(DownloadLimitKiBps, 0, 10_000_000),
        LimitFromHour = Math.Clamp(LimitFromHour, 0, 23),
        LimitToHour = Math.Clamp(LimitToHour, 0, 23),
        ReadAheadMiB = Math.Clamp(ReadAheadMiB, 0, 64),
        FlushDelaySeconds = Math.Clamp(FlushDelaySeconds, 0, 3600),
        TotalSizeGiB = Math.Clamp(TotalSizeGiB, 1, 1 << 20),
        DailySyncTime = SyncSchedule.Normalize(DailySyncTime),
        BackupJobs = BackupJobsNormalizer.Normalize(BackupJobs),
        SharePort = SharePort is >= 1024 and <= 65535 ? SharePort : 0,
        SyncIntervalSeconds = SyncIntervalSeconds <= 0 ? 0 : Math.Clamp(SyncIntervalSeconds, 15, 86400),
        ControlChannelTitle = string.IsNullOrWhiteSpace(ControlChannelTitle) ? "TgDisk" : ControlChannelTitle.Trim(),
        MountMode = MountMode is "winfsp" or "webdav" or "manager" or "cloud" ? MountMode : "auto",
        Language = Language is "uz" or "en" or "ru" ? Language : "uz",
        DeviceId = DeviceId == Guid.Empty ? Guid.NewGuid() : DeviceId,
    };
}

public static class AppConfigLimits
{
    public static TgDisk.Telegram.LimitSettings ToLimits(this AppConfig c) =>
        new(c.UploadLimitKiBps * 1024L, c.DownloadLimitKiBps * 1024L, c.LimitFromHour, c.LimitToHour);
}

public static class AppConfigStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Fayl yo'q yoki buzilgan bo'lsa standart sozlamalar (va ular saqlanadi — DeviceId barqaror bo'lishi uchun).</summary>
    public static AppConfig LoadOrCreate(string path)
    {
        AppConfig? cfg = null;
        try { if (File.Exists(path)) cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path)); }
        catch (JsonException) { }
        var normalized = (cfg ?? new AppConfig()).Normalize();
        if (cfg is null || normalized != cfg) Save(path, normalized);
        return normalized;
    }

    public static void Save(string path, AppConfig cfg)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(cfg.Normalize(), Json));
        File.Move(tmp, path, overwrite: true);
    }
}
