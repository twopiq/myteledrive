# Rivojlanish rejasi (tartib bilan)

Qoida: har bosqich oxirida **real Windows testi** (`docs/AGENT_REAL_TESTS.md`) va faqat o'tgach keyingisiga o'tiladi.
Linux'da soxta gateway bilan avtomatik testlar har doim yoziladi, lekin haqiqiy Telegram/WinFsp/WPF ularni almashtirmaydi.

## Bosqich 0 — To'liq real test (SHART, birinchi) 
- Maqsad: hozirgi tizimni (yuklash tezligi 10 parallel, FLOOD_WAIT 60 s chegarasi, kesh cheklovi, umumiy seyf, faqat-mahalliy fayllar, rasm importi, yuklash navbati) haqiqiy muhitda tekshirish.
- Yo'li: Windows kompyuterida Claude Code agenti `docs/AGENT_REAL_TESTS.md` (T1–T9) ni bajaradi → `test-report.md` → bu sessiyaga yuboriladi.
- Chiqish sharti: T1–T3, T6, T9 "O'TDI"; yiqilganlari tuzatilgan. Tezlik (T2) o'lchab yozib qo'yiladi: keyingi qarorlar (resume, parallellik) shunga tayanadi.

## Bosqich 1 — Ishonchlilik (yo'qotishdan himoya + ko'rinish)
1. **Bo'lak darajasida davom ettirish** (yuklash). Hozir pauza/uzilishda fayl boshidan. Reja: tugagan bo'laklar (xabar yuborilgan) metadata/outbox'da saqlanadi (`outbox` holat fayli: nodeId → versiya, bajarilgan bo'laklar), qayta ishga tushganda faqat qolgan bo'laklar yuboriladi; fayl o'zgargan bo'lsa (hash/uzunlik/mtime) — boshidan. Tugallanmagan bo'laklar Telegram'da qoladi va davomida ishlatiladi; bekor qilinsa tozalanadi.
   Qabul: 3 bo'lakli faylni 2-bo'lakda to'xtatib davom ettirganda faqat 2–3-bo'laklar yuboriladi (testda `Uploads` hisoblagichi).
2. **Xato/FLOOD_WAIT ko'rinishi**: holat satrida "Telegram N soniya kutdirmoqda (operatsiya)", tray bildirishnomasi (uzoq kutish, to'lgan disk, qayta-qayta xato). Muhit: `TelegramFloodException` allaqachon operatsiya nomini beradi.
3. **Yaxlitlikni tekshirish** ("Disk holatini tekshir"): har fayl bo'laklari xabarlari kanalda borligi va hajmlari mosligi (`GetExistingMessageIds` bor); buzilganlar ro'yxati, ixtiyoriy qayta yuklash.
- Chiqish sharti: yangi avtomatik testlar + real test (T2/T9 takrori).

## Bosqich 2 — Savat va versiyalar (xavfsizlik to'ri)
- Hozir o'chirilgan yoki almashtirilgan fayl xabarlari darhol o'chiriladi (`SchedulePurge`, `DeleteVersionMessagesAsync`).
- Reja: o'chirish = "savat" (tugun `Deleted` + `DeletedAt`, xabarlar saqlanadi); `RetentionDays` (standart 30) dan keyin tozalanadi. Eski versiya almashtirilganda `KeepVersions` (standart 3) tagacha saqlanadi. Fayl menejerida "Savat" ko'rinishi: tiklash, butunlay o'chirish, versiyalar ro'yxati va tiklash.
- Xavf: indeks formati o'zgaradi → `SchemaVersion` migratsiyasi, boshqa qurilmalar bilan moslik (eski mijoz yangi maydonni e'tiborsiz qoldirishi kerak), Telegram'da joy ishlatilishi oshadi (bepul, lekin ko'rsatiladi).
- Oldin dizayn hujjati va indeks migratsiyasi testi, keyin kod.

## Bosqich 3 — Qulaylik
1. **Sozlamalar oynasi** (parallellik, bo'lak hajmi, kesh, chiqarish shablonlari, avtostart, til, sinxronlash oralig'i) — `config.json` ni xavfsiz tahrirlash, noto'g'ri qiymatlarni `Normalize` bilan rad etish.
2. **Tezlik cheklovi va jadval**: yuklash/yuklab olish MiB/s chegarasi, "faqat kechasi/ish vaqtida sekin". Navbat boshqaruvi (allaqachon bor) bilan birga ishlaydi.
3. **Qidiruv**: butun disk bo'yicha tez nom qidiruvi (metadata'dan, Telegram'ga murojaatsiz).

## Bosqich 3b — Raqobatchi tahlilidan g'oyalar (Xerife TeleDisco, 2026-12-22)
Manba: ochiq GitHub sahifasi (README + litsenziya). Litsenziya kodni o'rganishga ruxsat beradi, lekin o'zgartirilgan nusxani tarqatishga va sotishga yo'l qo'ymaydi: **kod ko'chirilmaydi, faqat g'oyalar** (o'z amalga oshirishimiz).
Holat: 1, 2, 3 real testdan o'tdi (0.1.14); 4 KODDA TAYYOR (0.1.16, real testda); 5 boshlanmagan (avval dizayn hujjati).
1. ✅ **Sinxronlash jadvali**: "har kuni soat HH:MM da" (hozir faqat `SyncIntervalSeconds`). Sozlamalar oynasiga qo'shiladi. Kichik.
2. ✅ **Ikonka/miniatyura oldindan yuklash**: Explorer papkasi ochilganda rasm/video/PDF/exe boshini fonda o'qib keshga qo'yish (faqat fayl boshi). Kichik–o'rta.
3. ✅ (kanal importi toifalarga ajratiladi; boshqa chatlardan import — keyingi qadam) **Mavjud Telegram fayllarini kategoriya bo'yicha import**: tanlangan chatlar (Saqlangan xabarlar, guruh, kanal) → Fotolar / Videolar / Musiqa / Hujjatlar / Dasturlar / Arxivlar / Boshqa; qo'shimcha joy ishlatmaydi (faqat indeks). Hozirgi kanal importi va foto importi kengaytiriladi. O'rta.
4. ✅ **Papka ⇄ shaxsiy kanal ikki tomonlama** ("TgDisk · Nom" nomli o'z kanallari; kanal HECH QACHON yaratilmaydi/o'chirilmaydi): telefonda yaratilgan shaxsiy kanal avtomatik papka bo'ladi; nomni o'zgartirish ikki tomonga. Hozir `FolderChannels` bir tomonlama. O'rta, xavf: kanal soni limiti.
5. **Keshsiz to'g'ridan-to'g'ri yuklash rejimi (ixtiyoriy)**: nusxalanayotgan baytlar vaqtinchalik fayl yozmasdan Telegram'ga oqadi (`C:` da joy kerak emas). Hozir fayl avval staging'ga to'liq yoziladi. Katta ish: davom ettirish, hash, qayta urinish mahalliy nusxaga tayanadi — alohida dizayn hujjati kerak; standart rejim o'zgarmaydi.
- Chiqish sharti (har band): avtomatik testlar + real test; 5-band — avval dizayn hujjati.

## Bosqich 4 — Shifrlashni qaytarish
- Kod tayyor (AES-256-GCM, Argon2id, tiklash kaliti, `DisableEncryption`). Interfeys olib tashlangan.
- Reja: sodda, bitta oyna: yoqish (parol + tiklash kalitini ko'rsatish va tasdiqlatish), o'chirish, kalit tiklash. Bosqich 0–3 barqaror bo'lgach: shifrlangan fayllar bilan davom ettirish va savat/versiya o'zaro ta'siri alohida testlanadi.

## Bosqich 5 — Zaxiralash va ulashish
1. ✅ (KODDA TAYYOR, 0.1.17, real testda) **Papkani avtomatik zaxiralash** (bir tomonlama: Windows papkasi → `T:\Backup\...`): `FileSystemWatcher` + dastlabki skan, chiqarish shablonlari, o'chirishni aks ettirish — ixtiyoriy va savat bilan himoyalangan (Bosqich 2 shart).
2. ✅ (KODDA TAYYOR, 0.1.18, real testda) **Ulashish havolasi**: o'z kompyuteringizdagi kichik HTTP server (`ShareServer`) `http://<manzil>:<port>/s/<128-bit token>` orqali FAQAT bitta faylni beradi (Range bilan). Muddat (soat) va yuklashlar soni cheklanadi, bekor qilinadi; papka ro'yxati yo'q, noma'lum/eskirgan token — bir xil 404. Standart: faqat shu kompyuter (127.0.0.1); Sozlamalarda «tarmoq» yoqilsa LAN IP bilan. Shifrlangan va hali yuklanmagan fayl ulashilmaydi. Telegram'ning o'z ommaviy havolasi ISHLATILMAYDI (ToS/xavfsizlik: kanal yopiq qoladi, fayl manbasi o'zingizda). Cheklov: kompyuter yoqilgan va TgDisk ishlab turishi kerak; internetga chiqarish (port ochish/tunnel) foydalanuvchi ixtiyorida va tavsiya etilmaydi.

## Bosqich 6 — Tarqatish
- Release (`v*` tegi; hozir sessiya proksisi teg yaratishni rad etadi → foydalanuvchi o'zi yaratadi), yangilash o'rnatuvchisini (bosqich 20) Windows'da sinash.
- ✅ (kodda) O'rnatuvchi `TgDisk-Setup-X.exe` (Inno Setup, WinFsp ichida, `docs/INSTALLER.md`) — Windows'da sinash kerak (T25).
- Kod imzosi sertifikati (`docs/SIGNING.md`) → bosqich 21 (imzoli avto-yangilash).

## Nimaga aynan shu tartib
- 0 → real tezlik va xatolar ma'lum bo'ladi; 1-bosqich qarorlari (parallellik, resume) shunga bog'liq.
- 1 → ma'lumot yo'qotmasdan davom etish; 2 dan oldin kerak (xabarlar saqlanadigan bo'ladi).
- 2 → 5-bosqich (zaxiralash) xavfsiz bo'lishi uchun savat shart.
- 3 → ko'rinadigan qulaylik, xavfi past; 4 → 2-bosqich indeks formati o'zgargandan keyin (ikki marta migratsiya qilmaslik uchun).
