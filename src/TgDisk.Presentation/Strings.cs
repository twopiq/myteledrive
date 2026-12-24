namespace TgDisk.Presentation;

/// <summary>Matnlar: uz (standart) / en / ru. Til global (<see cref="Language"/>); testlar uchun oqimga xos <see cref="Override"/>.</summary>
public static class Strings
{
    public static readonly string[] Supported = ["uz", "en", "ru"];

    private static volatile string _language = "uz";
    private static readonly AsyncLocal<string?> _override = new();

    public static string Language
    {
        get => _override.Value ?? _language;
        set => _language = Normalize(value);
    }

    /// <summary>Faqat joriy asinxron kontekst uchun tilni almashtiradi (parallel testlar bir-biriga halaqit bermaydi).</summary>
    public static IDisposable Override(string lang)
    {
        var prev = _override.Value; _override.Value = Normalize(lang);
        return new Restore(() => _override.Value = prev);
    }

    private sealed class Restore(Action a) : IDisposable { public void Dispose() => a(); }

    public static string Normalize(string? lang) => lang is "en" or "ru" ? lang : "uz";

    private static string T(string uz, string en, string ru) => Language switch { "en" => en, "ru" => ru, _ => uz };

    public static string UpdateAvailable(string v) => T($"Yangi versiya: {v}", $"New version: {v}", $"Новая версия: {v}");
    public static string UpdateButton(string v) => T($"Yangilash ({v})", $"Update ({v})", $"Обновить ({v})");
    public static string UpdateConfirm(string v, string url) => T($"TgDisk {v} versiyasini yuklab olib, SHA-256 ni tekshiraymi?\n\nIzohlar: {url}\n\nYuklab bo'lgach o'rnatishni so'rayman (ma'lumotlar TgDisk-data'da saqlanadi).",
        $"Download TgDisk {v} and verify its SHA-256?\n\nRelease notes: {url}\n\nAfter downloading I will ask whether to install it (your data stays in TgDisk-data).",
        $"Скачать TgDisk {v} и проверить SHA-256?\n\nОписание: {url}\n\nПосле загрузки предложу установить (данные остаются в TgDisk-data).");
    public static string UpdateDownloading(string v) => T($"{v} yuklanmoqda…", $"Downloading {v}…", $"Загрузка {v}…");
    public static string UpdateInstallNow(string v) => T($"TgDisk {v} yuklandi va tekshirildi. Hozir o'rnatib, dasturni qayta ishga tushiraymi? (Ma'lumotlaringiz saqlanadi; yuklanmagan fayllar chiqishda sinxronlanadi.)", $"TgDisk {v} is downloaded and verified. Install now and restart? (Your data is kept; pending files are synced on exit.)", $"TgDisk {v} скачан и проверен. Установить сейчас и перезапустить? (Данные сохранятся; несинхронизированные файлы отправятся при выходе.)");
    public static string UpdateInstallFailed(string m) => T($"Yangilanishni o'rnatib bo'lmadi: {m}\n\nEski versiya saqlanib qoldi.", $"Could not install the update: {m}\n\nThe old version is kept.", $"Не удалось установить обновление: {m}\n\nСтарая версия сохранена.");
    public static string UpdateDownloaded(string v, string dir) => T($"{v} yuklandi va hash tekshirildi: {dir}", $"{v} downloaded and verified: {dir}", $"{v} скачана и проверена: {dir}");
    public static string UpdateFailed(string why) => T($"Yangilanish xatosi: {why}", $"Update failed: {why}", $"Ошибка обновления: {why}");
    public static string LanguageLabel => T("Til", "Language", "Язык");
    public static string Accept => T("Qabul qilaman", "I accept", "Принимаю");
    public static string Next => T("Keyingi", "Next", "Далее");
    public static string SendCode => T("Kod yuborish", "Send code", "Отправить код");
    public static string Login => T("Kirish", "Sign in", "Войти");
    public static string QrLogin => T("QR bilan kirish", "Sign in with QR", "Войти по QR");
    public static string QrTitle => T("QR kod bilan kirish", "Sign in with a QR code", "Вход по QR-коду");
    public static string QrHint => T("Telefoningizda Telegram → Sozlamalar → Qurilmalar → Qurilma ulash'ni oching va shu kodni skanerlang.",
        "On your phone open Telegram → Settings → Devices → Link Desktop Device and scan this code.",
        "На телефоне откройте Telegram → Настройки → Устройства → Подключить устройство и отсканируйте код.");
    public static string Finish => T("Tayyor", "Done", "Готово");

    public static string PasswordTooShort => T("Parol kamida 8 belgi bo'lishi kerak.", "The password must be at least 8 characters.", "Пароль должен быть не короче 8 символов.");
    public static string PasswordMismatch => T("Parollar mos kelmadi.", "Passwords do not match.", "Пароли не совпадают.");
    public static string BadApiId => T("api_id musbat butun son bo'lishi kerak (my.telegram.org → API development tools).",
        "api_id must be a positive integer (my.telegram.org → API development tools).",
        "api_id должен быть положительным целым числом (my.telegram.org → API development tools).");
    public static string BadApiHash => T("api_hash 32 ta o'n oltilik belgidan iborat bo'lishi kerak.",
        "api_hash must be 32 hexadecimal characters.", "api_hash должен состоять из 32 шестнадцатеричных символов.");
    public static string BadPhone => T("Telefon raqamini xalqaro formatda kiriting, masalan +998901234567.",
        "Enter the phone number in international format, e.g. +998901234567.", "Введите номер в международном формате, например +998901234567.");
    public static string BadCode => T("Kod noto'g'ri.", "The code is incorrect.", "Неверный код.");
    public static string CodeExpired => T("Kod eskirgan, qaytadan so'rang.", "The code has expired, request a new one.", "Код устарел, запросите новый.");
    public static string BadPassword => T("2FA paroli noto'g'ri.", "The 2FA password is incorrect.", "Неверный пароль 2FA.");
    public static string FloodWait => T("Telegram {0} soniya kutishni so'radi (FLOOD_WAIT). Keyinroq urinib ko'ring.",
        "Telegram asked to wait {0} seconds (FLOOD_WAIT). Try again later.", "Telegram просит подождать {0} с (FLOOD_WAIT). Повторите позже.");

    public static string Disclaimer => T(
        "TgDisk — norasmiy dastur, Telegram bilan bog'liq emas. Rasmiy bo'lmagan mijozlar Telegram tomonidan kuzatuvga olinadi; " +
        "ommaviy yuklash cheklov yoki bloklashga olib kelishi mumkin — alohida akkaunt ishlatish tavsiya etiladi.\n\n" +
        "Telegram zaxira nusxa xizmati emas: fayllarni FAQAT shu yerda saqlamang.\n\n" +
        "Dastur akkaunt parolingizni so'ramaydi — faqat Telegram kodi va (agar yoqilgan bo'lsa) 2FA paroli.\n\n" +
        "Disk drayveri uchun WinFsp (GPLv3) ishlatiladi.",
        "TgDisk is an unofficial app and is not affiliated with Telegram. Unofficial clients are monitored by Telegram; " +
        "bulk uploads may lead to limits or a ban — using a separate account is recommended.\n\n" +
        "Telegram is not a backup service: do NOT keep files only here.\n\n" +
        "The app never asks for your account password — only the Telegram code and (if enabled) the 2FA password.\n\n" +
        "The disk driver uses WinFsp (GPLv3).",
        "TgDisk — неофициальное приложение, не связано с Telegram. Неофициальные клиенты находятся под наблюдением Telegram; " +
        "массовая загрузка может привести к ограничениям или блокировке — рекомендуется отдельный аккаунт.\n\n" +
        "Telegram — не сервис резервного копирования: НЕ храните файлы только здесь.\n\n" +
        "Приложение не запрашивает пароль аккаунта — только код Telegram и (если включён) пароль 2FA.\n\n" +
        "Для драйвера диска используется WinFsp (GPLv3).");

    public static string StateStarting => T("Ishga tushmoqda…", "Starting…", "Запуск…");
    public static string StateNeedsUnlock => T("Vaultni ochish kerak", "Vault must be unlocked", "Нужно разблокировать хранилище");
    public static string StateNeedsLogin => T("Kirish kerak", "Sign-in required", "Требуется вход");
    public static string StateNeedsWinFsp => T("WinFsp o'rnatilmagan", "WinFsp is not installed", "WinFsp не установлен");
    public static string StateConnecting => T("Ulanmoqda…", "Connecting…", "Подключение…");
    public static string StateMounted => T("Disk ulangan", "Drive mounted", "Диск подключён");
    public static string StateStopping => T("Uzilmoqda…", "Disconnecting…", "Отключение…");
    public static string StateStopped => T("To'xtatilgan", "Stopped", "Остановлено");
    public static string StateError => T("Xato", "Error", "Ошибка");

    public static string TrayOpen => T("Ochish", "Open", "Открыть");
    public static string TrayOpenDrive => T("Diskni ochish", "Open drive", "Открыть диск");
    public static string TraySync => T("Hozir sinxronlash", "Sync now", "Синхронизировать");
    public static string TrayQuit => T("Chiqish", "Quit", "Выход");
    public static string DurHours(int h, int m) => T($"{h} soat {m} daq", $"{h} h {m} min", $"{h} ч {m} мин");
    public static string DurMinutes(int m) => T($"{m} daq", $"{m} min", $"{m} мин");
    public static string DurSeconds(int s) => T($"{s} soniya", $"{s} s", $"{s} с");
    public static string UpHashing(string name, int pct) => T($"{name}: SHA-256 hisoblanmoqda {pct}%", $"{name}: computing SHA-256 {pct}%", $"{name}: вычисление SHA-256 {pct}%");
    public static string UpProgress(string name, int pct, string done, string total, string speed, string? eta, int queued) =>
        $"{name}: {pct}% ({done} / {total})" + (speed.Length > 0 ? $" · {speed}" : "")
        + (eta is null ? T(" · vaqt hisoblanmoqda…", " · estimating…", " · оценка времени…") : T($" · taxminan {eta} qoldi", $" · about {eta} left", $" · осталось около {eta}"))
        + (queued > 0 ? T($" · navbatda yana {queued} ta fayl", $" · {queued} more file(s) queued", $" · в очереди ещё файлов: {queued}") : "");
    public static string UpShort(int pct, string? eta) => eta is null ? $"{pct}%" : $"{pct}% · ~{eta}";
    public static string Uploading(int n) => T($"{n} yuklanmoqda", $"{n} uploading", $"загружается: {n}");

    // AppController xabarlari
    public static string VaultForeignMachine => T("Vaultni bu kompyuterda ochib bo'lmadi (boshqa kompyuter yoki foydalanuvchi). Qayta kiring.",
        "The vault cannot be opened on this computer (another computer or user). Sign in again.",
        "Не удалось открыть хранилище на этом компьютере (другой компьютер или пользователь). Войдите заново.");
    public static string WrongPassword => T("Parol noto'g'ri.", "Wrong password.", "Неверный пароль.");
    public static string SessionExpired => T("Sessiya eskirgan, qayta kiring.", "The session has expired, sign in again.", "Сессия устарела, войдите заново.");
    public static string WinFspMissing => T("WinFsp o'rnatilmagan.", "WinFsp is not installed.", "WinFsp не установлен.");
    public static string WinFspOld => T("WinFsp versiyasi eskirgan (2.0+ kerak).", "WinFsp is too old (2.0+ required).", "Версия WinFsp устарела (нужна 2.0+).");
    public static string RemoteIndexEncrypted => T("Boshqa qurilma indeksi shifrlangan: kalitni tiklang (parol yoki tiklash kaliti).",
        "The other device's index is encrypted: restore the key (password or recovery key).",
        "Индекс другого устройства зашифрован: восстановите ключ (пароль или ключ восстановления).");
    public static string SetFrom => T("dan", "from", "с");
    public static string SetTo => T("gacha", "to", "до");
    public static string LimitActive(long upKiB, long downKiB) => T(
        $"Tezlik cheklovi hozir yoqilgan: yuklash {Lim(upKiB, "cheklanmagan")}, yuklab olish {Lim(downKiB, "cheklanmagan")}",
        $"Speed limit is active now: upload {Lim(upKiB, "unlimited")}, download {Lim(downKiB, "unlimited")}",
        $"Ограничение скорости сейчас включено: отправка {Lim(upKiB, "без ограничений")}, загрузка {Lim(downKiB, "без ограничений")}");
    private static string Lim(long kib, string none) => kib <= 0 ? none : kib >= 1024 ? $"{kib / 1024.0:0.#} MiB/s" : $"{kib} KiB/s";
    public static string SetBtn => T("Sozlamalar", "Settings", "Настройки");
    public static string SetTitle => T("Sozlamalar", "Settings", "Настройки");
    public static string SetSpeedGroup => T("Tezlik cheklovi", "Speed limit", "Ограничение скорости");
    public static string SetUpLimit => T("Yuklash tezligi, KiB/s (0 — cheklanmagan)", "Upload speed, KiB/s (0 = unlimited)", "Скорость отправки, КиБ/с (0 — без ограничений)");
    public static string SetDownLimit => T("Yuklab olish tezligi, KiB/s (0 — cheklanmagan)", "Download speed, KiB/s (0 = unlimited)", "Скорость загрузки, КиБ/с (0 — без ограничений)");
    public static string SetHours => T("Cheklov faqat shu soatlarda (boshlanish, tugash)", "Limit applies only during these hours (start, end)", "Ограничение только в эти часы (начало, конец)");
    public static string SetSpeedHint => T("Soatlar 0–23. Ikkalasi bir xil bo'lsa — cheklov doim amal qiladi. Masalan 9 – 18: ish vaqtida sekin; 22 – 7: faqat tunda.",
        "Hours 0–23. If both are equal the limit always applies. E.g. 9 – 18: slow during work hours; 22 – 7: only at night.",
        "Часы 0–23. Если оба равны — ограничение действует всегда. Например 9 – 18: медленно в рабочее время; 22 – 7: только ночью.");
    public static string SetStorageGroup => T("Saqlash va kesh", "Storage and cache", "Хранение и кэш");
    public static string SetTrashDays => T("Savatda saqlash, kun (0 — darhol o'chirish)", "Keep in trash, days (0 = delete at once)", "Хранить в корзине, дней (0 — удалять сразу)");
    public static string SetVersions => T("Saqlanadigan eski versiyalar soni", "Old versions to keep", "Сколько старых версий хранить");
    public static string SetChunk => T("Bo'lak hajmi, MiB (64–3900)", "Chunk size, MiB (64–3900)", "Размер части, МиБ (64–3900)");
    public static string SetParallel => T("Parallel yuborish (1–16)", "Parallel transfers (1–16)", "Параллельных передач (1–16)");
    public static string SetCache => T("Kesh hajmi, GiB", "Cache size, GiB", "Размер кэша, ГиБ");
    public static string SetRetained => T("Yuklangan fayl nusxalari chegarasi, GiB", "Uploaded-file copies limit, GiB", "Лимит копий загруженных файлов, ГиБ");
    public static string SetSync => T("Sinxronlash oralig'i, soniya (0 — o'chiq)", "Sync interval, seconds (0 = off)", "Интервал синхронизации, сек (0 — выкл.)");
    public static string SetDaily => T("Har kuni sinxronlash vaqti (SS:DD, bo'sh — o'chiq)", "Daily sync time (HH:MM, empty = off)", "Ежедневная синхронизация в (ЧЧ:ММ, пусто — выкл.)");
    public static string SetImportCat => T("Telegramdan import qilingan fayllarni turi bo'yicha papkalarga ajratish", "Sort imported Telegram files into folders by type", "Раскладывать импортированные файлы Telegram по папкам по типу");
    public static string SetChanFolders => T("Telegram kanallari ⇄ papkalar (\"TgDisk · Nom\" kanali papka bo'ladi, nomlar ikki tomonga o'zgaradi)", "Telegram channels ⇄ folders (a \"TgDisk · Name\" channel becomes a folder, renames sync both ways)", "Каналы Telegram ⇄ папки (канал «TgDisk · Имя» становится папкой, переименование в обе стороны)");
    public static string SetPrefetch => T("Papka ochilganda ikonka/eskizlarni oldindan yuklash", "Prefetch icons/thumbnails when a folder opens", "Предзагружать значки и миниатюры при открытии папки");
    public static string SetSave => T("Saqlash", "Save", "Сохранить");
    public static string SetCancel => T("Bekor qilish", "Cancel", "Отмена");
    public static string SetRestartNote => T("Saqlandi. Tezlik cheklovi darhol ishlaydi; qolgan o'zgarishlar dasturni qayta ishga tushirgandan keyin kuchga kiradi.",
        "Saved. Speed limits apply immediately; other changes take effect after restarting the app.",
        "Сохранено. Ограничения скорости действуют сразу; остальные изменения — после перезапуска приложения.");
    public static string BackupBtn => T("Zaxiralash", "Backup", "Резервное копирование");
    public static string BackupTitle => T("Papkani avtomatik zaxiralash", "Automatic folder backup", "Автоматическое копирование папок");
    public static string BackupHint => T("Tanlangan Windows papkasi T:\\Backup\\... ga bir tomonlama nusxalanadi (manba o'zgarmaydi). O'zgarishlar kuzatiladi va sinxronlashda yangilanadi.", "The chosen Windows folder is copied one-way to T:\\Backup\\... (the source is never changed). Changes are watched and updated on sync.", "Выбранная папка Windows копируется в T:\\Backup\\... в одну сторону (источник не меняется). Изменения отслеживаются и обновляются при синхронизации.");
    public static string BackupAdd => T("Papka qo'shish…", "Add folder…", "Добавить папку…");
    public static string BackupRemove => T("Olib tashlash", "Remove", "Удалить");
    public static string BackupRunNow => T("Hozir zaxiralash", "Back up now", "Копировать сейчас");
    public static string BackupMirror => T("O'chirishni aks ettirish (manbadan o'chgan fayllar savatga)", "Mirror deletions (files removed from the source go to the trash)", "Зеркалировать удаления (удалённые в источнике файлы уходят в корзину)");
    public static string BackupColSource => T("Manba papka", "Source folder", "Папка-источник");
    public static string BackupColTarget => T("Diskdagi nomi", "Name on disk", "Имя на диске");
    public static string BackupColMirror => T("O'chirishni aks ettirish", "Mirror deletions", "Зеркалировать удаления");
    public static string BackupNone => T("Zaxira vazifasi yo'q.", "No backup jobs.", "Задач копирования нет.");
    public static string BackupResult(string name, int copied, int same, int deleted, int skipped) =>
        T($"'{name}': nusxalandi {copied}, o'zgarmagan {same}, savatga {deleted}, o'tkazildi {skipped}.", $"'{name}': copied {copied}, unchanged {same}, to trash {deleted}, skipped {skipped}.", $"«{name}»: скопировано {copied}, без изменений {same}, в корзину {deleted}, пропущено {skipped}.");
    public static string BackupSourceMissing(string path) => T($"Manba papka topilmadi: {path}. Hech narsa o'chirilmadi.", $"Source folder not found: {path}. Nothing was deleted.", $"Папка-источник не найдена: {path}. Ничего не удалено.");
    public static string BackupFailed(string name, string error) => T($"'{name}' zaxirasi xato: {error}", $"Backup '{name}' failed: {error}", $"Ошибка копирования «{name}»: {error}");
    public static string BackupConfirmRemove => T("Vazifa olib tashlansinmi? Diskdagi zaxira nusxalar o'chirilmaydi.", "Remove the job? Backup copies already on the disk are kept.", "Удалить задачу? Уже сохранённые копии на диске останутся.");
    public static string ShareBtn => T("Ulashish", "Share", "Поделиться");
    public static string ShareTitle => T("Ulashish havolasi", "Share link", "Ссылка для доступа");
    public static string ShareHint => T("Havola faqat shu faylni beradi. Muddati yoki yuklashlar soni tugagach, yoki bekor qilinganda ishlamaydi. Kompyuter yoqilgan va TgDisk ishlab turishi kerak.", "The link gives only this file. It stops working when it expires, reaches its download limit or is revoked. This computer must be on and TgDisk running.", "Ссылка отдаёт только этот файл. Она перестаёт работать по истечении срока, лимита скачиваний или после отзыва. Компьютер должен быть включён, а TgDisk запущен.");
    public static string ShareHours => T("Amal qilish muddati (soat):", "Valid for (hours):", "Срок действия (часов):");
    public static string ShareMax => T("Yuklashlar soni (0 — cheksiz):", "Download limit (0 = unlimited):", "Лимит скачиваний (0 — без лимита):");
    public static string ShareCreate => T("Havola yaratish", "Create link", "Создать ссылку");
    public static string ShareCopy => T("Nusxalash", "Copy", "Копировать");
    public static string ShareRevoke => T("Bekor qilish", "Revoke", "Отозвать");
    public static string ShareColUrl => T("Havola", "Link", "Ссылка");
    public static string ShareColFile => T("Fayl", "File", "Файл");
    public static string ShareColUntil => T("Muddati", "Expires", "Истекает");
    public static string ShareColUsed => T("Yuklangan", "Downloads", "Скачиваний");
    public static string ShareNone => T("Faol havola yo'q.", "No active links.", "Активных ссылок нет.");
    public static string ShareCopied => T("Havola nusxalandi.", "Link copied.", "Ссылка скопирована.");
    public static string ShareLocalOnly => T("Havola faqat shu kompyuterda ochiladi. Boshqa qurilmalar uchun Sozlamalarda tarmoq rejimini yoqing.", "The link opens on this computer only. Enable network mode in Settings for other devices.", "Ссылка открывается только на этом компьютере. Для других устройств включите сетевой режим в настройках.");
    public static string ShareEncrypted => T("Shifrlangan faylni ulashib bo'lmaydi.", "An encrypted file cannot be shared.", "Зашифрованный файл нельзя передать по ссылке.");
    public static string ShareNotUploaded => T("Fayl hali Telegram'ga yuklanmagan. Yuklash tugagach urinib ko'ring.", "The file is not uploaded to Telegram yet. Try again when the upload finishes.", "Файл ещё не загружен в Telegram. Повторите после окончания загрузки.");
    public static string ShareServerOff => T("Ulashish serveri ishlamayapti (port band yoki ruxsat yo'q).", "The share server is not running (port busy or no permission).", "Сервер ссылок не запущен (порт занят или нет прав).");
    public static string ShareNotFile => T("Faqat faylni ulashish mumkin (papkani emas).", "Only a file can be shared (not a folder).", "Можно поделиться только файлом (не папкой).");
    public static string SetShareLan => T("Ulashish havolalari tarmoqdagi boshqa qurilmalarga ham ochiq (qayta ishga tushirish kerak)", "Share links open for other devices on the network too (restart required)", "Ссылки доступны и другим устройствам в сети (нужен перезапуск)");
    public static string TrashBtn => T("Savat", "Trash", "Корзина");
    public static string TrashTitle => T("Savat", "Trash", "Корзина");
    public static string TrashEmpty => T("Savat bo'sh.", "Trash is empty.", "Корзина пуста.");
    public static string TrashSummary(int n) => T($"Savatda {n} ta fayl. Muddati tugagach Telegram'dan ham o'chadi.", $"{n} file(s) in trash. Removed from Telegram after they expire.", $"В корзине файлов: {n}. После истечения срока удаляются и из Telegram.");
    public static string TrashRestore => T("Tiklash", "Restore", "Восстановить");
    public static string TrashDeleteForever => T("Butunlay o'chirish", "Delete forever", "Удалить навсегда");
    public static string TrashEmptyAll => T("Savatni bo'shatish", "Empty trash", "Очистить корзину");
    public static string TrashConfirmForever(int n) => T($"{n} ta faylni butunlay o'chirasizmi? Telegram'dan ham o'chadi va qaytarib bo'lmaydi.", $"Delete {n} file(s) forever? They are also removed from Telegram and cannot be recovered.", $"Удалить файлов навсегда: {n}? Они удалятся и из Telegram, восстановить нельзя.");
    public static string TrashColName => T("Nomi", "Name", "Имя");
    public static string TrashColDeleted => T("O'chirilgan", "Deleted", "Удалён");
    public static string TrashColExpires => T("Saqlanish muddati", "Kept until", "Хранится до");
    public static string VersionsBtn => T("Versiyalar", "Versions", "Версии");
    public static string VersionsTitle => T("Fayl versiyalari", "File versions", "Версии файла");
    public static string VersionsNone => T("Bu faylning oldingi versiyalari yo'q.", "This file has no earlier versions.", "У файла нет предыдущих версий.");
    public static string VersionsRestore => T("Shu versiyani tiklash", "Restore this version", "Восстановить эту версию");
    public static string VersionsColVersion => T("Versiya", "Version", "Версия");
    public static string VersionsBusy => T("Fayl band (yozilmoqda yoki yuklanmoqda). Keyinroq urinib ko'ring.", "The file is busy (being written or uploaded). Try again later.", "Файл занят (записывается или загружается). Попробуйте позже.");
    public static string VerifyBtn => T("Diskni tekshirish", "Check disk", "Проверить диск");
    public static string VerifyFailed => T("Tekshirib bo'lmadi. Internetni va kirishni tekshiring.", "Could not check. Check your connection and sign-in.", "Не удалось проверить. Проверьте интернет и вход.");
    public static string VerifyOk(int files, int chunks) => T($"Hammasi joyida: {files} ta fayl, {chunks} ta Telegram xabari tekshirildi.",
        $"All good: {files} files, {chunks} Telegram messages checked.", $"Всё в порядке: проверено файлов {files}, сообщений Telegram {chunks}.");
    public static string VerifyProblems(int n, string list) => T($"{n} ta faylda muammo topildi (hech narsa o'zgartirilmadi):\n{list}",
        $"{n} file(s) have problems (nothing was changed):\n{list}", $"Найдены проблемы в файлах: {n} (ничего не изменено):\n{list}");
    public static string FloodWaiting(string op, int seconds) => T($"Telegram {seconds} soniya kutdirmoqda ({op}). Dastur o'zi davom etadi.",
        $"Telegram asks to wait {seconds} s ({op}). The app will continue by itself.", $"Telegram просит подождать {seconds} с ({op}). Приложение продолжит само.");
    public static string PendingUploadsLeft(int n) => T($"{n} ta fayl yuklanmagan; keyingi ishga tushirishda davom etadi.",
        $"{n} file(s) not uploaded yet; will continue on next start.", $"Не загружено файлов: {n}; продолжится при следующем запуске.");

    public static string CloudActive(string root) => T($"Cloud Files rejimi: fayllar «{root}» papkasida (kerak bo'lganda yuklanadi).",
        $"Cloud Files mode: files appear in “{root}” (downloaded on demand).",
        $"Режим Cloud Files: файлы в папке «{root}» (загружаются по требованию).");
    public static string FallbackActive => T("WinFsp yo'q — zaxira WebDAV rejimi ishlayapti (administrator huquqi kerak emas).",
        "WinFsp is missing — the fallback WebDAV mode is active (no administrator rights needed).",
        "WinFsp не найден — работает резервный режим WebDAV (права администратора не нужны).");
    public static string FallbackUnmapped(string url) => T($"WebDAV ishlayapti, lekin disk harfiga ulanmadi (WebClient xizmati yoqilganmi?). Explorer'da «Tarmoq joyi» sifatida qo'shing: {url}",
        $"WebDAV is running but could not be mapped to a drive letter (is the WebClient service enabled?). Add it in Explorer as a network location: {url}",
        $"WebDAV работает, но не подключён к букве диска (включена ли служба WebClient?). Добавьте как сетевое расположение в проводнике: {url}");

    public static string ManagerOnlyActive => T("Disk ulanmagan: fayllar ichki fayl menejeri orqali ishlaydi.",
        "No drive mounted: files are available through the built-in file manager.", "Диск не подключён: файлы доступны через встроенный файловый менеджер.");

    public static string FmUploaded(int n) => T($"Yuklandi: {n} ta fayl.", $"Uploaded {n} file(s).", $"Загружено файлов: {n}.");
    public static string FmDownloaded(int n) => T($"Yuklab olindi: {n} ta fayl.", $"Downloaded {n} file(s).", $"Скачано файлов: {n}.");
    public static string FmNameTaken => T("Bu nom band.", "That name is already taken.", "Это имя уже занято.");
    public static string FmFolderNotEmpty => T("Papka bo'sh emas.", "The folder is not empty.", "Папка не пуста.");
    public static string FmBadName => T("Noto'g'ri nom (\\ / : * ? \" < > | mumkin emas).", "Invalid name (\\ / : * ? \" < > | are not allowed).", "Недопустимое имя (нельзя \\ / : * ? \" < > |).");

    public static string FmTitle => T("TgDisk — fayl menejeri", "TgDisk — file manager", "TgDisk — файловый менеджер");
    public static string FmOpen => T("Fayl menejeri", "File manager", "Файловый менеджер");
    public static string FmManagerOnlyBtn => T("Faqat fayl menejeri", "File manager only", "Только файловый менеджер");
    public static string FmUp => T("Yuqoriga", "Up", "Вверх");
    public static string FmRefresh => T("Yangilash", "Refresh", "Обновить");
    public static string FmNewFolder => T("Yangi papka", "New folder", "Новая папка");
    public static string FmUploadFiles => T("Fayl yuklash", "Upload files", "Загрузить файлы");
    public static string FmUploadFolder => T("Papka yuklash", "Upload folder", "Загрузить папку");
    public static string FmDownload => T("Yuklab olish", "Download", "Скачать");
    public static string FmRename => T("Nomini o'zgartirish", "Rename", "Переименовать");
    public static string FmDelete => T("O'chirish", "Delete", "Удалить");
    public static string FmSearch => T("Qidirish:", "Search:", "Поиск:");
    public static string FmColName => T("Nomi", "Name", "Имя");
    public static string FmColSize => T("Hajmi", "Size", "Размер");
    public static string FmColModified => T("O'zgargan", "Modified", "Изменён");
    public static string FmDropHint => T("Fayllarni shu yerga tashlang", "Drop files here", "Перетащите файлы сюда");
    public static string FmNamePrompt => T("Nomi:", "Name:", "Имя:");
    public static string FmOk => T("Yaxshi", "OK", "ОК");
    public static string FmCancel => T("Bekor qilish", "Cancel", "Отмена");
    public static string FmPickFolder => T("Saqlash papkasini tanlang", "Choose a destination folder", "Выберите папку назначения");
    public static string FmConfirmDelete(int n) => T($"{n} ta elementni o'chirasizmi? Papkalar ichidagilari bilan o'chadi.",
        $"Delete {n} item(s)? Folders are deleted with their contents.", $"Удалить элементов: {n}? Папки удаляются вместе с содержимым.");
    public static string FmPending(int n) => T($"Yuklanmoqda: {n}", $"Uploading: {n}", $"Загружается: {n}");

    // Yuklash navbati
    public static string TrayQueue => T("Yuklash navbati", "Upload queue", "Очередь загрузки");
    public static string TrayQueueN(int n) => n > 0 ? $"{TrayQueue} ({n})" : TrayQueue;
    public static string UqTitle => T("Yuklash navbati", "Upload queue", "Очередь загрузки");
    public static string UqOpen => UqTitle;
    public static string UqColNo => T("Tartib", "Order", "Порядок");
    public static string UqColName => T("Fayl", "File", "Файл");
    public static string UqColSize => T("Hajmi", "Size", "Размер");
    public static string UqColState => T("Holati", "Status", "Состояние");
    public static string UqColProgress => T("Jarayon", "Progress", "Прогресс");
    public static string UqStateWaiting => T("Kutmoqda", "Waiting", "Ожидает");
    public static string UqStateUploading => T("Yuklanmoqda", "Uploading", "Загружается");
    public static string UqStatePaused => T("To'xtatilgan", "Paused", "Приостановлено");
    public static string UqPauseAll => T("Hammasini to'xtatish", "Pause all", "Приостановить всё");
    public static string UqResumeAll => T("Hammasini davom ettirish", "Resume all", "Продолжить всё");
    public static string UqPause => T("To'xtatish", "Pause", "Приостановить");
    public static string UqResume => T("Davom ettirish", "Resume", "Продолжить");
    public static string UqRemove => T("Navbatdan olib tashlash", "Remove from queue", "Убрать из очереди");
    public static string UqUp => T("Yuqoriga", "Move up", "Выше");
    public static string UqDown => T("Pastga", "Move down", "Ниже");
    public static string UqTop => T("Birinchiga", "To front", "В начало");
    public static string UqEmpty => T("Navbat bo'sh.", "The queue is empty.", "Очередь пуста.");
    public static string UqSummary(int n) => T($"Navbatda: {n} ta fayl", $"In queue: {n} file(s)", $"В очереди: {n}");
    public static string UqPausedSummary(int n) => T($"Navbat to'xtatilgan — {n} ta fayl kutmoqda", $"Queue is paused — {n} file(s) waiting", $"Очередь приостановлена — ждут: {n}");
    public static string UqRestartNote => T("Yuklanayotgan faylni to'xtatsangiz, tayyor bo'laklar saqlanadi va davom ettirilganda faqat qolgani yuklanadi.",
        "If you pause an uploading file, finished parts are kept and only the rest is uploaded on resume.", "При паузе загружаемого файла готовые части сохраняются, при продолжении докачивается только остаток.");
    public static string UqConfirmRemove(int n) => T(
        $"{n} ta faylni navbatdan olib tashlaysizmi? Yangi fayl diskda (faqat shu kompyuterda) qoladi, o'zgartirilgan fayl oxirgi yuklangan versiyasiga qaytadi.",
        $"Remove {n} file(s) from the queue? A new file stays on the drive (this computer only); a modified file reverts to its last uploaded version.",
        $"Убрать файлов из очереди: {n}? Новый файл останется на диске (только на этом компьютере), изменённый вернётся к последней загруженной версии.");

    // XAML yorliqlari
    public static string EncTitle => T("TgDisk — shifrlash", "TgDisk — encryption", "TgDisk — шифрование");
    public static string EncInfo => T("AES-256-GCM: fayl nomlari va tarkibi Telegram'da ko'rinmaydi. Parol yoki tiklash kalitini yo'qotsangiz, shifrlangan fayllarni qaytarib bo'lmaydi.", "AES-256-GCM: file names and contents are not visible in Telegram. If you lose the password or the recovery key, encrypted files cannot be recovered.", "AES-256-GCM: имена и содержимое файлов не видны в Telegram. Если вы потеряете пароль и ключ восстановления, зашифрованные файлы не восстановить.");
    public static string EncPasswordLabel => T("Shifrlash paroli", "Encryption password", "Пароль шифрования");
    public static string RepeatPassword => T("Parolni takrorlang", "Repeat the password", "Повторите пароль");
    public static string EncEnableBtn => T("Shifrlashni yoqish", "Enable encryption", "Включить шифрование");
    public static string AlreadyRunning => T("TgDisk allaqachon ishlamoqda (ehtimol, boshqa Windows foydalanuvchisi hisobida). Avval o'sha nusxani yoping.",
        "TgDisk is already running (possibly under another Windows user). Close that instance first.",
        "TgDisk уже запущен (возможно, под другим пользователем Windows). Сначала закройте тот экземпляр.");
    public static string EncOtherDevice => T("Boshqa qurilmada allaqachon yoqilganmi? Shu parolni kiriting:", "Already enabled on another device? Enter that password:", "Уже включено на другом устройстве? Введите тот же пароль:");
    public static string EncRestoreBtn => T("Kalitni kanaldan tiklash", "Restore key from channel", "Восстановить ключ из канала");
    public static string EncNewFiles => T("Yangi fayllarni shifrlash", "Encrypt new files", "Шифровать новые файлы");
    public static string EncCurrentPassword => T("Joriy parol", "Current password", "Текущий пароль");
    public static string EncNewPasswordLabel => T("Yangi parol (o'zgartirish uchun)", "New password (to change it)", "Новый пароль (для смены)");
    public static string EncShowKeyBtn => T("Tiklash kalitini ko'rsatish", "Show recovery key", "Показать ключ восстановления");
    public static string EncDisableBtn => T("Shifrlashni o'chirish", "Turn off encryption", "Отключить шифрование");
    public static string EncDisableConfirm => T("Shifrlash butunlay o'chiriladi: barcha shifrlangan fayllar ochiq holda qayta yuklanadi (katta fayllarda uzoq davom etadi), keyin kalit o'chiriladi. Davom etasizmi?", "Encryption will be turned off completely: all encrypted files are re-uploaded unencrypted (this can take long for big files), then the key is removed. Continue?", "Шифрование будет полностью отключено: все зашифрованные файлы загрузятся заново в открытом виде (для больших файлов это долго), затем ключ удалится. Продолжить?");
    public static string EncDisabling(int done, int total) => T($"Ochiq holatga o'tkazilmoqda: {done}/{total}…", $"Converting to plain: {done}/{total}…", $"Преобразование в открытый вид: {done}/{total}…");
    public static string EncDisableIncomplete(int left) => T($"{left} ta fayl hali shifrlangan holda — shifrlash o'chirilmadi. Yuklash navbati to'xtatilgan bo'lsa, avval uni davom ettiring va qayta urinib ko'ring.",
        $"{left} file(s) are still encrypted — encryption was not turned off. If the upload queue is paused, resume it first and try again.",
        $"Файлов, которые всё ещё зашифрованы: {left} — шифрование не отключено. Если очередь загрузки приостановлена, сначала возобновите её и повторите.");
    public static string EncDisabled => T("Shifrlash o'chirildi.", "Encryption is turned off.", "Шифрование отключено.");
    public static string IndexKeyRequired => T("Indeks shifrlangan, bu foydalanuvchida kalit yo'q. «Shifrlash…» oynasida kalitni parol yoki tiklash kaliti bilan tiklang.", "The index is encrypted and this user has no key. In «Encryption…» restore it with the password or the recovery key.", "Индекс зашифрован, у этого пользователя нет ключа. В окне «Шифрование…» восстановите ключ паролем или ключом восстановления.");
    public static string EncRecoveryLabel => T("Yoki tiklash kaliti (64 belgi):", "Or recovery key (64 characters):", "Или ключ восстановления (64 символа):");
    public static string EncRecoveryBtn => T("Tiklash kaliti bilan tiklash", "Restore with recovery key", "Восстановить ключом");
    public static string EncChangeBtn => T("Parolni o'zgartirish", "Change password", "Сменить пароль");
    public static string EncKeyTitle => T("Tiklash kaliti — qog'ozga yozib, xavfsiz joyda saqlang:", "Recovery key — write it down and keep it safe:", "Ключ восстановления — запишите и храните в надёжном месте:");
    public static string MainNotice => T("Telegram zaxira nusxa xizmati emas — fayllarni faqat shu yerda saqlamang.", "Telegram is not a backup service — do not keep files only here.", "Telegram — не сервис резервного копирования: не храните файлы только здесь.");
    public static string WinFspPage => T("WinFsp sahifasi", "WinFsp page", "Страница WinFsp");
    public static string WinFspMsi => T("MSI'ni tanlab o'rnatish (UAC)", "Pick an MSI and install (UAC)", "Выбрать MSI и установить (UAC)");
    public static string Retry => T("Qayta urinish", "Retry", "Повторить");
    public static string BtnEncryption => T("Shifrlash…", "Encryption…", "Шифрование…");
    public static string UnlockTitle => T("TgDisk — vaultni ochish", "TgDisk — unlock vault", "TgDisk — разблокировка хранилища");
    public static string UnlockPrompt => T("Vault parolini kiriting", "Enter the vault password", "Введите пароль хранилища");
    public static string Unlock => T("Ochish", "Unlock", "Открыть");
    public static string WizTitle => T("TgDisk — kirish", "TgDisk — sign in", "TgDisk — вход");
    public static string Welcome => T("Xush kelibsiz", "Welcome", "Добро пожаловать");
    public static string AcceptWarnings => T("Ogohlantirishlarni o'qidim va qabul qilaman", "I have read and accept the warnings", "Я прочитал(а) предупреждения и принимаю их");
    public static string StoreSecrets => T("Sirlarni saqlash", "Storing secrets", "Хранение секретов");
    public static string VaultMachine => T("Shu kompyuterda eslab qol (tavsiya, parolsiz)", "Remember on this computer (recommended, no password)", "Запомнить на этом компьютере (рекомендуется, без пароля)");
    public static string VaultPortable => T("Portable: parol bilan himoyalangan (USB'da istalgan kompyuterda)", "Portable: password-protected (works on any computer from USB)", "Portable: защищено паролем (работает на любом компьютере с USB)");
    public static string PasswordMin8 => T("Parol (kamida 8 belgi)", "Password (at least 8 characters)", "Пароль (не менее 8 символов)");
    public static string ForgotWarning => T("Parolni unutsangiz, sessiya va kalitlarni tiklab bo'lmaydi.", "If you forget the password, the session and keys cannot be recovered.", "Если вы забудете пароль, сессию и ключи восстановить нельзя.");
    public static string ApiKeysTitle => T("Telegram API kalitlari", "Telegram API keys", "Ключи Telegram API");
    public static string ApiKeysHint => T("my.telegram.org → API development tools orqali O'ZINGIZNING kalitlaringizni oling. Rasmiy Telegram ilovalari kalitlarini ishlatmang.", "Get YOUR OWN keys at my.telegram.org → API development tools. Do not use the keys of official Telegram apps.", "Получите СВОИ ключи на my.telegram.org → API development tools. Не используйте ключи официальных приложений Telegram.");
    public static string PhoneTitle => T("Telefon raqami", "Phone number", "Номер телефона");
    public static string PhoneHint => T("Xalqaro formatda, masalan +998901234567. Kod Telegram ilovangizga keladi.", "In international format, e.g. +998901234567. The code arrives in your Telegram app.", "В международном формате, например +998901234567. Код придёт в приложение Telegram.");
    public static string CodeTitle => T("Tasdiqlash kodi", "Verification code", "Код подтверждения");
    public static string TwoFaTitle => T("2FA (ikki bosqichli) paroli", "2FA (two-step) password", "Пароль 2FA (двухэтапный)");
    public static string DoneTitle => T("Tayyor!", "Done!", "Готово!");
    public static string DoneHint => T("Kirish muvaffaqiyatli. Disk ulanadi; dastur tray'da ishlashda davom etadi.", "Signed in. The drive will be mounted; the app keeps running in the tray.", "Вход выполнен. Диск будет подключён; приложение продолжит работу в трее.");
    public static string Back => T("Orqaga", "Back", "Назад");

    public static string StartupError => T("Ishga tushirishda xato: ", "Startup error: ", "Ошибка запуска: ");
    public static string FolderNotWritable => T("Dastur papkasiga yozib bo'lmaydi (masalan, Program Files yoki faqat o'qiladigan USB).\n\nMa'lumotlarni %LOCALAPPDATA%\\TgDisk papkasida saqlaymizmi? (Bu portable emas.)",
        "The app folder is not writable (e.g. Program Files or a read-only USB drive).\n\nStore data in %LOCALAPPDATA%\\TgDisk instead? (This is not portable.)",
        "В папку приложения нельзя писать (например, Program Files или USB только для чтения).\n\nХранить данные в %LOCALAPPDATA%\\TgDisk? (Это не portable.)");
    public static string PickMsiTitle => T("winfsp-*.msi faylini tanlang", "Select the winfsp-*.msi file", "Выберите файл winfsp-*.msi");
    public static string WinFspInstallTitle => T("WinFsp o'rnatish", "Install WinFsp", "Установка WinFsp");
    public static string WinFspInstallConfirm(string file, string sha) => T(
        $"WinFsp drayveri tizimga o'rnatiladi (administrator ruxsati bir marta so'raladi).\n\nFayl: {file}\nSHA-256: {sha}\n\nFaylni faqat rasmiy manbadan (winfsp.dev / github.com/winfsp/winfsp) yuklab olganingizga ishonch hosil qiling.",
        $"The WinFsp driver will be installed system-wide (administrator approval is requested once).\n\nFile: {file}\nSHA-256: {sha}\n\nMake sure you downloaded it from an official source (winfsp.dev / github.com/winfsp/winfsp).",
        $"Драйвер WinFsp будет установлен в систему (разрешение администратора запрашивается один раз).\n\nФайл: {file}\nSHA-256: {sha}\n\nУбедитесь, что файл скачан из официального источника (winfsp.dev / github.com/winfsp/winfsp).");
    public static string InstallFailed => T("O'rnatish bajarilmadi yoki bekor qilindi.", "Installation failed or was cancelled.", "Установка не выполнена или отменена.");

    // Shifrlash oynasi
    public static string EncPasswordShort => T("Parol kamida 8 belgi bo'lsin.", "Use at least 8 characters.", "Пароль не короче 8 символов.");
    public static string EncEnabledNote => T("Yoqildi. Tiklash kalitini hoziroq yozib oling!", "Enabled. Write down the recovery key now!", "Включено. Запишите ключ восстановления сейчас!");
    public static string EncWrongCurrent => T("Joriy parol noto'g'ri.", "The current password is wrong.", "Текущий пароль неверен.");
    public static string EncChanged => T("Parol o'zgartirildi.", "Password changed.", "Пароль изменён.");
    public static string EncKeyRestored => T("Kalit tiklandi. Sinxronlash bosilsa, fayllar ko'rinadi.", "Key restored. Press Sync to see your files.", "Ключ восстановлен. Нажмите «Синхронизировать», чтобы увидеть файлы.");
    public static string EncRestoreFailed => T("Parol noto'g'ri yoki kanalda kalit topilmadi.", "Wrong password or no key found in the channel.", "Неверный пароль или ключ не найден в канале.");
    public static string EncOn => T("Shifrlash yoqilgan ✔", "Encryption is on ✔", "Шифрование включено ✔");
    public static string EncOff => T("Shifrlash o'chiq", "Encryption is off", "Шифрование выключено");
}
