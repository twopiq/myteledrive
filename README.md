# TgDisk

Telegram'ni Windows diskiga aylantiruvchi portable C#/.NET 10 dastur (reja: Tele2Drive'ning portable analogi).

## Bosqichlar

| Bosqich | Holat | Mazmuni |
|---|---|---|
| 1 | ✅ | Solution skeleti, `Core` (model, ChunkPlanner, MetadataStore, segmentli AES-GCM, Argon2id kalitlar ierarxiyasi), `Infrastructure` (PortablePaths, LogRedactor, SingleInstance, PasswordVault) |
| 2 | ✅ | `ITelegramGateway`, `WTelegramGateway` (WTelegramClient 4.4), `FloodPolicy`, `FakeTelegramGateway` |
| 3 | ✅ | `DriveEngine` (o'qish/yozish, BlockCache LRU, read-ahead, persistent outbox, CaptionHeader) |
| 4 | ✅ (Windows'da sinalmagan) | `DriveFileSystem` (platformadan mustaqil semantika, to'liq testlangan), `WinFspFileSystem`/`WinFspDriveHost` (yupqa shim), `WinFspLocator` |
| 5 | ✅ (Windows'da sinalmagan) | `TgDisk.Presentation` (wizard, AppController, config, tray modeli — testlangan), `TgDisk.App` (WPF/tray qobig'i), `DpapiVault`, `SessionStream`, `FileLog` |
| 6 | ✅ | Shifrlash ulandi: segmentli AES-256-GCM yuklash/o'qish (tasodifiy `.bin` nomlar, caption'da nom yo'q), `KeyBundle` (Argon2id parol, parolni o'zgartirish, tiklash kaliti), shifrlangan indeks/jurnal (`IndexProtector`), `EncryptionWindow` |
| 7 | ✅ | Ko'p qurilma sinxronlash: indeks snapshot'i kanalga yuklanadi (pin, shifrlangan), HLC bo'yicha birlashtirish (`MetadataStore.Merge`: LWW, tombstone, sikl/yetim/nom to'qnashuvi tuzatiladi), yangi qurilmada kalitni kanal bundle'idan parol bilan tiklash |
| 8 | ✅ | Davriy fon sinxronlash (`SyncIntervalSeconds`, standart 300 s), kanalni inkremental skanerlash, WPF'da "Kalitni kanaldan tiklash" |
| 9 | ✅ | Lokalizatsiya uz/en/ru (`Strings`, `AppConfig.Language`; XAML ham `{x:Static p:Strings.…}` orqali, qattiq yozilgan matn qolmaganini test tekshiradi), portable nashr profili (`dotnet publish src/TgDisk.App -p:PublishProfile=portable-win-x64`, Windows'da tekshirilmagan) |
| 10 | ✅ | "Papka = kanal" (`AppConfig.FolderChannels`, standart o'chiq): ildizdagi papka birinchi yuklashda o'z kanalini oladi (nom bo'yicha qayta ochiladi, indeks orqali sinxronlanadi); ko'chirilgan fayllar eski kanaldan o'qiladi. Litsenziya: GPL-3.0-only |
| 11 | ✅ | Zaxira rejim: WinFsp'siz ichki WebDAV (`TgDisk.Mount.WebDav`, 127.0.0.1 + tasodifiy token, PROPFIND/GET-Range/PUT/MKCOL/MOVE/DELETE/LOCK), `net use` bilan administratorsiz disk harfiga ulanadi; `AppConfig.MountMode` = auto/winfsp/webdav. Windows'da sinalmagan: WebClient xizmati va 50 MB fayl limiti (`FileSizeLimitInBytes`) |
| 12 | ✅ | QR bilan kirish: `ITelegramGateway.QrLoginStepAsync` (WTelegram `LoginWithQRCode`, 2FA bilan), wizard'da "QR bilan kirish" (QRCoder, MIT), vault'da `phone=qr` belgisi. Haqiqiy Telegram bilan sinalmagan |
| 13 | ✅ | XAML va oyna xabarlari to'liq uz/en/ru (til 17-bosqichdan keyin ishlayotganda ham almashadi) |
| 14 | ✅ | Ichki fayl menejeri (`FileManagerViewModel` + `FileManagerWindow`): ko'rish, yuklash/yuklab olish (papkalar rekursiv, drag&drop), yangi papka, nom o'zgartirish, o'chirish, filtr; disksiz rejim `MountMode=manager` / "Faqat fayl menejeri" tugmasi. WPF oynasi Windows'da sinalmagan |
| 15 | ✅ | Kod imzosi: build/publish.ps1, build/sign.ps1, CI va release workflow, docs/SIGNING.md (haqiqiy imzo hali bajarilmagan, skriptlar Windows'da sinalmagan) |
| 16 | ✅ | Cloud Files API rejimi (`MountMode="cloud"`, `CloudRoot`): placeholder + hydration + mahalliy o'zgarishlarni yuklash. Faqat kompilyatsiya va yadro testlari — Windows'da sinalmagan |
| 17 | ✅ | Tilni ishlayotganda almashtirish: bosh oynada til tanlagich, `AppController.SetLanguage`, oynalar qayta yaratiladi (UI Windows'da sinalmagan) |
| 18 | ✅ | Yakuniy tekshiruv: Release build 0 ogohlantirish/0 xato, 260 test o'tdi, repoda sirlar yo'q |
| 19 | ✅ | Yangilanishni tekshirish va tekshiruvli yuklash: `TgDisk.Updates` (GitHub Releases, SemVer, SHA-256, zip-slip himoyasi, faqat ishonchli HTTPS hostlar), `AppConfig.CheckUpdates`/`UpdateRepo`, bosh oynada "Yangilash" tugmasi. Almashtirish qo'lda (20-bosqichgacha). Haqiqiy GitHub release bilan sinalmagan |
| 20 | ⏳ reja | Foydalanuvchi tasdig'i bilan almashtirish (yordamchi jarayon, zaxira/rollback); birinchi Windows testidan keyin |
| 21 | ⏳ reja (shartli) | Imzo tekshiruvi bilan avtomatik yangilash; faqat kod imzosi bajarilgach |

## Holat (yakuniy tekshiruv)

- **Linux'da tekshirilgan:** `Core`, `Infrastructure`, `Telegram` (fake gateway), `Engine`, `Mount` (jumladan `DriveFileSystem`, `CloudSyncCore`), `WebDav`, `Presentation` — jami 235 avtomatik test.
- **Faqat kompilyatsiya qilingan, Windows'da ishga tushirilmagan:** barcha WPF oynalari va tray (`TgDisk.App`), `TgDisk.Mount.WinFsp`, `TgDisk.Mount.CloudFiles`, WebDAV'ni `net use` bilan ulash, `build/*.ps1`, publish profili.
- **Haqiqiy Telegram bilan sinalmagan:** `WTelegramGateway` (kirish, QR, yuklash/yuklab olish, papka-kanallar, FLOOD_WAIT).
- **Ma'lum cheklov:** `WinFspFileSystem.Read` hozircha sinxron (asinxron `STATUS_PENDING` varianti TODO); kod imzosi hali bajarilmagan (`docs/SIGNING.md`).
- **Windows'da sinash qo'llanmasi:** `docs/WINDOWS_TEST.md` (bosqichma-bosqich kontrol ro'yxat).
- **Birinchi Windows sinovi tavsiyasi:** (1) `dotnet publish` va ishga tushirish, (2) alohida Telegram akkaunt bilan kirish, (3) kichik fayl yuklab-o'qish, (4) shifrlashni yoqib qayta tekshirish, (5) so'ng WinFsp/WebDAV/Cloud Files rejimlarini birma-bir sinash.

## Ishlatish

```bash
dotnet test
```

Eslatma: indeks snapshot'i `snapshot.json.gz` (gzip) — rejadagi `.zst` o'rniga, qo'shimcha bog'liqliksiz.

## Litsenziya eslatmasi

`TgDisk.Mount.WinFsp` `Redpoint.ThirdParty.WinFsp` (GPL-3.0-only, WinFsp .NET bog'lamasi) ga bog'liq. Bu modulni tarqatish loyihaning
GPLv3-mos ochiq manbali bo'lishini talab qiladi (yoki WinFsp tijorat litsenziyasi kerak). **Loyiha litsenziyasi: GPL-3.0-only** (`LICENSE` fayliga qarang) — bu WinFsp bog'lamasi bilan mos keladi.
