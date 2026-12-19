# Windows'da birinchi sinov (qadamma-qadam)

Maqsad: Linux'da tekshirib bo'lmagan qismlarni (WPF, WinFsp, WebDAV, Cloud Files, haqiqiy Telegram) xavfsiz tartibda sinash.
Har bosqichda nima kutilishi va xato bo'lsa nimaga qarash kerakligi yozilgan. **Bosqichlarni tartib bilan bajaring** — keyingisi oldingisiga tayanadi.

## 0. Tayyorgarlik
- Windows 10 1809+ / 11 x64, NTFS diskda **bo'sh papka** (masalan `D:\TgDiskTest`). Boshqa ma'lumotlaringiz yonida sinamang.
- **Alohida (sinov) Telegram akkaunti** — asosiy akkauntni xavf ostiga qo'ymang. `https://my.telegram.org` → API development tools → `api_id` va `api_hash` oling.
- .NET 10 SDK (publish uchun) va git.
- Sinov uchun 3 ta fayl: kichik (10 KB), o'rtacha (~50 MB) va katta (>1 GB, ixtiyoriy).

## 1. Yig'ish
```powershell
git clone <repo> ; cd myteledrive ; git checkout claude/brave-pasteur-5b2bsq
dotnet test                                   # Windows'da ham o'tishi kerak (235 ta)
./build/publish.ps1 -Version 0.0.1-test       # imzosiz: artifacts\TgDisk-0.0.1-test-win-x64-UNSIGNED.zip
```
Zip'ni `D:\TgDiskTest\` ga oching. **Kutilgan:** `TgDisk.exe` bor, yoniga `TgDisk-data\` yaratiladi.
**Xato bo'lsa:** `publish.ps1` xabarini yuboring (ko'pincha `PublishProfile` yo'li yoki .NET workload).

## 2. Ishga tushirish va kirish (WinFsp'siz holat)
1. `TgDisk.exe` ni ishga tushiring. **Kutilgan:** ogohlantirish matni (norasmiy mijoz) → qabul qilish → kirish ustasi.
2. `api_id`/`api_hash`, telefon, kod (va 2FA bo'lsa parol) kiriting. So'ng QR variantini ham alohida sinab ko'ring (Sozlamalarda sessiyani chiqarib, QR bilan kirish).
3. Vault turini tanlang (kompyuterga bog'liq DPAPI yoki parolli portable).
**Kutilgan:** holat "WinFsp topilmadi" yoki zaxira WebDAV (MountMode `auto`). Tray belgisi paydo bo'ladi.
**Tekshiring:** `TgDisk-data\logs\` da xatolar yo'qligi; logda telefon/`api_hash` **yashirilgan** (`***`) bo'lishi.

## 3. Ichki fayl menejeri (disk drayverisiz)
Bosh oynada **Fayl menejeri** (yoki "Faqat fayl menejeri"). Quyidagilarni sinang:
- [ ] Kichik faylni yuklash → ro'yxatda ko'rinadi → Telegramda kanalda (`TgDisk` kanali) xabar paydo bo'ladi.
- [ ] Yuklab olish → SHA-256 asl fayl bilan **bir xil** (`Get-FileHash`).
- [ ] 50 MB fayl, so'ng (ixtiyoriy) >1 GB fayl: yuklash davomida jarayon to'xtamaydi; dasturni o'rtada yopib qayta oching — yuklash **davom etadi** (outbox).
- [ ] Yangi papka, nomini o'zgartirish, o'chirish, filtr, drag&drop.
**Xato bo'lsa:** `logs\` oxirgi qatorlari; FLOOD_WAIT xabari bo'lsa — kuting, bu normal.

## 4. Shifrlash
Bosh oyna → **Shifrlash**: yoqing (parol kamida 8 belgi), **tiklash kalitini** saqlang.
- [ ] Yangi fayl yuklang → Telegramda fayl nomi `*.bin` va tasodifiy, caption'da asl nom **yo'q**.
- [ ] Qayta yuklab oling → hash mos.
- [ ] Dasturni yoping/oching → parol so'raladi.
- [ ] "Tiklash kaliti bilan tiklash" yo'lini **boshqa bo'sh papkada** (yangi nusxa `TgDisk-data`siz) sinang.

## 5. WebDAV zaxira disk
`config.json` (`TgDisk-data\config.json`) da `"MountMode": "webdav"` qiling, dasturni qayta ishga tushiring.
- [ ] Disk harfiga (`T:`) ulanadi yoki bosh oynada URL ko'rinadi (`http://127.0.0.1:port/token/`).
- [ ] Ulanmasa: `services.msc` → **WebClient** xizmatini yoqing, qayta urining.
- [ ] Windows WebDAV 50 MB dan katta fayllarni rad etadi: registrda `HKLM\SYSTEM\CurrentControlSet\Services\WebClient\Parameters\FileSizeLimitInBytes` ni oshiring (admin) yoki fayl menejeridan foydalaning.
- [ ] Explorer'da fayl nusxalash, ochish, o'chirish.

## 6. WinFsp diski
1. https://winfsp.dev/rel/ dan WinFsp (2.0+) o'rnating (yoki dasturdagi "MSI tanlash" tugmasi — SHA-256 ni solishtirib tasdiqlaydi).
2. `"MountMode": "winfsp"` (yoki `auto`) → qayta ishga tushiring.
- [ ] `T:` disk paydo bo'ladi, hajm ko'rinadi.
- [ ] Fayl nusxalash (kichik/50 MB), Notepad bilan ochib saqlash, Word/Office "atomic save", papka nusxalash.
- [ ] Katta videoni ochish (oraliq o'qish, read-ahead): ijro to'xtab qolmasligi kerak. Sekin bo'lsa `ReadAheadMiB`ni 16–32 qiling.
- [ ] Diskni ishlatayotganda dasturdan chiqish → fayllar tugaguncha kutadi ("N ta fayl yuklanmagan" xabari).
**Ma'lum:** o'qish hozircha sinxron (`WinFspFileSystem.Read`), juda sekin kanalda Explorer "javob bermayapti" ko'rinishi mumkin.

## 7. Cloud Files (Files On-Demand)
`"MountMode": "cloud"`, ixtiyoriy `"CloudRoot": "D:\\TgDiskSync"` (NTFS bo'lishi shart). Qayta ishga tushiring.
- [ ] Papkada Telegramdagi fayllar **bulut belgisi** bilan (placeholder) ko'rinadi, diskda joy egallamaydi.
- [ ] Faylni ochish → yuklanadi, belgi "mahalliy"ga o'zgaradi; hash mos.
- [ ] Papkaga yangi fayl tashlash → ~2–5 soniyada Telegramga yuklanadi (logda "Yuklandi: …").
- [ ] Nomini o'zgartirish va o'chirish dvigatelga o'tadi.
- [ ] "Joy bo'shatish" (Free up space) → faylga yana kirganda qayta yuklanadi.
**Xato bo'lsa:** `logs\` dagi "Placeholder yaratish xatosi 0x…" yoki "Hydration xatosi" qatorlarini yuboring (HRESULT kodi muhim). Bu qism eng kam sinalgan.
**Eslatma:** Explorer chap panelida OneDrive kabi alohida bo'lim chiqmaydi (WinRT ro'yxati yo'q).

## 8. Ko'p qurilma
Ikkinchi nusxani (boshqa papka yoki kompyuter) **shu akkaunt**da oching.
- [ ] Birinchi qurilmada fayl qo'shing → "Hozir sinxronlash" → ikkinchisida ham ko'rinadi (yoki 5 daqiqada).
- [ ] Shifrlash yoqilgan bo'lsa ikkinchisida "Kalitni kanaldan tiklash" (parol bilan).
- [ ] Ikkala qurilmada bir faylni o'zgartiring → ikkalasi saqlanadi (`name (conflict xxxx).ext`).

## 9. Til
Bosh oyna yuqori o'ngidagi til tanlagich: uz → en → ru. **Kutilgan:** oyna darhol yangi tilda qayta ochiladi, tray menyusi ham; qayta ishga tushirganda til saqlangan.

## 10. Tozalash
Dasturdan chiqing (tray → Chiqish), `D:\TgDiskTest` ni o'chiring. Telegramdagi `TgDisk` kanalini va (kerak bo'lsa) Telegram → Sozlamalar → Qurilmalar'dan sessiyani o'chiring.

## Xatolik haqida xabar berish
Quyidagilarni yuboring (sirlarsiz): qaysi bosqich, nima kutilgan/nima bo'ldi, `TgDisk-data\logs\` dan tegishli qatorlar, Windows versiyasi, `MountMode`. **Hech qachon** `vault.bin`, `config.json`dagi kalitlar, `api_hash` yoki telefon raqamini yubormang.
