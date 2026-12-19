namespace TgDisk.Presentation;

/// <summary>Matnlar (hozircha o'zbekcha; Faza 4 da uz/en/ru lokalizatsiya).</summary>
public static class Strings
{
    public const string Accept = "Qabul qilaman", Next = "Keyingi", SendCode = "Kod yuborish", Login = "Kirish", Finish = "Tayyor";
    public const string PasswordTooShort = "Parol kamida 8 belgi bo'lishi kerak.";
    public const string PasswordMismatch = "Parollar mos kelmadi.";
    public const string BadApiId = "api_id musbat butun son bo'lishi kerak (my.telegram.org → API development tools).";
    public const string BadApiHash = "api_hash 32 ta o'n oltilik belgidan iborat bo'lishi kerak.";
    public const string BadPhone = "Telefon raqamini xalqaro formatda kiriting, masalan +998901234567.";
    public const string BadCode = "Kod noto'g'ri.";
    public const string CodeExpired = "Kod eskirgan, qaytadan so'rang.";
    public const string BadPassword = "2FA paroli noto'g'ri.";
    public const string FloodWait = "Telegram {0} soniya kutishni so'radi (FLOOD_WAIT). Keyinroq urinib ko'ring.";

    public const string Disclaimer =
        "TgDisk — norasmiy dastur, Telegram bilan bog'liq emas. Rasmiy bo'lmagan mijozlar Telegram tomonidan kuzatuvga olinadi; " +
        "ommaviy yuklash cheklov yoki bloklashga olib kelishi mumkin — alohida akkaunt ishlatish tavsiya etiladi.\n\n" +
        "Telegram zaxira nusxa xizmati emas: fayllarni FAQAT shu yerda saqlamang.\n\n" +
        "Dastur akkaunt parolingizni so'ramaydi — faqat Telegram kodi va (agar yoqilgan bo'lsa) 2FA paroli.\n\n" +
        "Disk drayveri uchun WinFsp (GPLv3) ishlatiladi.";

    public const string StateStarting = "Ishga tushmoqda…", StateNeedsUnlock = "Vaultni ochish kerak", StateNeedsLogin = "Kirish kerak",
        StateNeedsWinFsp = "WinFsp o'rnatilmagan", StateConnecting = "Ulanmoqda…", StateMounted = "Disk ulangan",
        StateStopping = "Uzilmoqda…", StateStopped = "To'xtatilgan", StateError = "Xato";

    public const string TrayOpen = "Ochish", TrayOpenDrive = "Diskni ochish", TraySync = "Hozir sinxronlash", TrayQuit = "Chiqish";
}
