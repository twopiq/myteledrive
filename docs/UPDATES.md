# Yangilanish rejasi (hali ishlab chiqilmagan)

Holat: **19-bosqich bajarilgan**, **20-bosqich kodlangan** (Windows'da hali sinalmagan), 21 rejada.

## Bosqichlar

### 19 — ✅ Tekshirish va tekshiruvli yuklash (almashtirishsiz)
- `TgDisk.Updates` (platformadan mustaqil): GitHub Releases API (`/releases/latest`) → versiya, zip va `SHA256SUMS.txt` manzillari.
- Versiyalarni solishtirish (SemVer, `-UNSIGNED`/pre-release qoidalari), tekshiruv oralig'i (standart 24 soat), `AppConfig.CheckUpdates` (standart yoqiq, o'chirish mumkin).
- Foydalanuvchi tasdig'i bilan zip yuklash → SHA-256 ni `SHA256SUMS.txt` bilan solishtirish → `TgDisk-data`dan tashqari `updates\<versiya>\` ga ochish.
- Bosh oynada "Yangi versiya bor" xabari (uz/en/ru).
- Maxfiylik: faqat oddiy GET; telefon, DeviceId, akkaunt ma'lumotlari yuborilmaydi; User-Agent umumiy (`TgDisk`).
- Testlar: soxta HTTP (`HttpMessageHandler`) bilan versiya, hash mos kelmasligi, uzilgan yuklash, noto'g'ri javob.

### 20 — ✅ Almashtirish (foydalanuvchi tasdig'i bilan; Windows'da sinash kerak)
- Amalda: yuklab bo'lgach "Hozir o'rnatib qayta ishga tushiraymi?" so'raladi. `TgDisk.exe` o'zining nusxasini `%TEMP%\TgDiskUpdate-*` ga qo'yib `--apply-update <pid> <manba> <ilova-papka>` bilan ishga tushiradi va yopiladi; nusxa asosiy jarayon tugashini kutadi, `TgDisk.UpdateApplier` fayllarni `.old` zaxira bilan almashtiradi (xatoda orqaga qaytaradi, `TgDisk-data`ga tegmaydi) va yangi `TgDisk.exe` ni ishga tushiradi. `.old` fayllar keyingi ishga tushishda o'chiriladi.
- Reja:
- Kichik yordamchi jarayon: ilovani yopadi → `TgDisk.exe` ni zaxira (`.old`) bilan almashtiradi → qayta ishga tushiradi; xato bo'lsa orqaga qaytaradi.
- `TgDisk-data`ga tegmaydi; ma'lumotlar sxemasi o'zgarsa `SchemaVersion` migratsiyasi (oldin zaxira nusxa).
- Faqat Windows'da sinaladi → **birinchi Windows testidan keyin** (`docs/WINDOWS_TEST.md`).

### 21 — Imzo bilan avtomatik yangilash (shartli)
- Faqat kod imzosi bajarilgach (`docs/SIGNING.md`): yuklangan `TgDisk.exe` Authenticode imzosi va nashriyotchi nomi tekshiriladi.
- Imzo tekshiruvidan o'tmasa — hech qachon jim o'rnatilmaydi.
- To'liq jim (tasdiqsiz) yangilash imzo va tekshiruv bo'lmaguncha **qilinmaydi**.

## Xavfsizlik qoidalari
- Hash faqat bir manbadan kelsa to'liq himoya emas — haqiqiy himoya imzo. Shuning uchun 19–20 da har doim foydalanuvchi tasdig'i.
- Yuklash faqat HTTPS, faqat repo egasining release'laridan.
- Tekshiruv natijasi hech qachon avtomatik kod bajarmaydi.

## 19-bosqich: amalda
- Yuklangan zip `TgDisk-data\updates\<versiya>\TgDisk\` ga ochiladi; Explorer shu papkani ochadi. `TgDisk.exe` ni dasturni yopib, qo'lda almashtiring.
- Release'da `TgDisk-<ver>-win-x64[-UNSIGNED].zip` va `SHA256SUMS.txt` bo'lishi shart (`build/publish.ps1` + `release.yml` shuni yaratadi), aks holda yangilanish e'lon qilinmaydi. Draft va pre-release hisobga olinmaydi.
- Tekshiruv faqat `https://api.github.com/repos/<UpdateRepo>/releases/latest` ga oddiy GET (User-Agent: `TgDisk`). Repo **public** bo'lishi kerak (private repoda 404). O'chirish: `config.json` da `"CheckUpdates": false`.
- Haqiqiy GitHub release bilan hali sinalmagan: birinchi `v0.0.1-test` tegi bilan sinab ko'ring.
