# Windows'dagi agent uchun topshiriq: TgDisk real testlari

Bu hujjat **Windows kompyuterida ishlayotgan Claude Code agenti** uchun. Vazifa: `TgDiskTest.exe` / `TgDisk.exe` ni haqiqiy Telegram akkaunti va WinFsp bilan sinab, natijani `test-report.md` ga yozish. Kodni **o'zgartirmang** va hech narsani `git push` qilmang; faqat sinang va hisobot yozing.

## Qoidalar
- Faqat **sinov** Telegram akkaunti va sinov papkasi (`C:\TgDiskTest`). Boshqa fayllarga tegmang.
- `api_hash`, telefon, sessiya, `vault.bin` mazmunini hisobotga va chatga **yozmang**. Jurnaldan parchalar olganda ularni `***` bilan almashtiring.
- Telegram kodi / 2FA paroli kerak bo'lsa, foydalanuvchidan so'rang (u kiritadi). O'zingiz taxmin qilmang.
- FLOOD_WAIT ko'rsangiz kuting va jurnalga yozing, aylanib o'tmang.
- Har testda: **NATIJA = O'TDI / YIQILDI / SINALMADI**, dalil (jurnal qatori, hash, vaqt) va sabab. Sinay olmagan narsani "o'tdi" demang.
- Buyruqlar uchun **CMD** ishlating (PowerShell faqat zarur bo'lsa).

## Joylar
- Ilova: `C:\TgDiskTest\` (yoniga `TgDisk-data\`). Disk: `T:`.
- Jurnal: `C:\TgDiskTest\TgDisk-data\logs\registro.log`. Qidirish: `findstr /S /I /C:"matn" TgDisk-data\logs\*.log` (ilova papkasidan).
- Oxirgi qatorlar: `powershell -NoProfile -Command "Get-Content TgDisk-data\logs\registro.log -Tail 60"`.
- Yangi build kerak bo'lsa: repo ildizida `powershell -NoProfile -ExecutionPolicy Bypass -File build/publish.ps1 -Version 0.1.1`, zip'ni `C:\TgDiskTest` ga oching (`TgDisk-data` papkasini O'CHIRMANG).

## Birinchi tekshiriladigan joylar (shu tartibda)

### T1. Ishga tushish va ulanish
1. `TgDisk.exe` ni ishga tushiring. `T:` paydo bo'lishi kerak.
2. Jurnalda `Disk T: ulandi` satri bor, xato yo'q.
3. **Tekshiring:** ".exe ni T: dan ochish" — `T:` ga kichik `.exe` (masalan `notepad.exe` nusxasi) qo'yib, Explorer'dan ishga tushiring. "Файловая система тома не распознана" chiqmasligi kerak.

### T2. Yuklash tezligi (asosiy maqsad)
Sozlama: `ParallelTransfers` = 10 (yangi standart). 
1. ~200 MB tasodifiy fayl yarating: `fsutil file createnew C:\TgDiskTest\_src\r200.bin 209715200`, uni `T:\` ga nusxalang.
2. Jurnalda `Yuklash tugadi: …, o'rtacha X MiB/s` satrini toping. **Yozing:** X, FLOOD_WAIT bor-yo'qligi (`findstr /I "FLOOD_WAIT"`).
3. Imkon bo'lsa 1–2 GB fayl bilan takrorlang va tezlikni solishtiring.
4. Taqqoslash: ilgari 2,7 GB ≈ 50 daqiqa (~0,9 MiB/s). Yangi tezlik shundan qanchaga farq qiladi?

### T3. Butunlik va o'qish
1. Yuklangan fayl hash'ini manba bilan solishtiring: `certutil -hashfile <fayl> SHA256` (T: va manba).
2. Faylni nusxalab olib hash'ni tekshiring.
3. Jurnalda `O'qish xatosi` satrlari yo'qligini tekshiring.

### T4. Chiqarib tashlangan fayl (faqat mahalliy)
Standart chiqarish shablonlari ichida `*.tmp`, `~$*`, `Thumbs.db` bor.
1. `T:\keep.tmp` yarating (matn yozing).
2. Tray menyusidan **to'liq chiqing**, qayta ishga tushiring.
3. **Kutilgan:** `T:\keep.tmp` mavjud, hajmi to'g'ri, mazmuni o'qiladi (avval yo'qolardi/bo'sh bo'lardi).
4. `T:\keep.tmp` nomini `T:\keep.txt` ga o'zgartiring. **Kutilgan:** bir necha soniyadan keyin Telegram kanalida paydo bo'ladi (jurnalda `Yuklash`).

### T5. Rasm importi
1. Foydalanuvchidan telefondan **TgDisk kanaliga** rasm yuborishni (yoki forward qilishni) so'rang.
2. Ilovada "Sinxronlash" (tray) bosing.
3. **Kutilgan:** `T:\Telegram\photo_<id>.jpg` paydo bo'ladi, ochiladi, hajmi >0. Jurnalda `Kanaldan N ta fayl diskka qo'shildi`.
4. Rasmni `T:` dan boshqa joyga nusxalab, ochilishini tekshiring.

### T6. Kesh va chiqish
1. T2 dagi fayl yuklanganidan keyin uni `T:` dan o'qing (jurnalda Telegram'dan o'qish xatosi bo'lmasin; mahalliy nusxadan keladi).
2. Tray orqali chiqing. Keyin `C:\TgDiskTest\TgDisk-data\` ichidagi `staging` va `cache` papkalarida **yuklab bo'lingan** fayl nusxalari qolmaganini tekshiring (yuklanmagan va chiqarib tashlangan fayllar qolishi normal).

### T7. FLOOD_WAIT va qotish
`findstr /I "FLOOD_WAIT" TgDisk-data\logs\*.log` — chiqqan satrlar: `FLOOD_WAIT Ns (operatsiya)`. Operatsiyalar ro'yxatini va eng uzun kutishni yozing. Agar fayl o'qish paytida N > 60 bo'lsa, o'qish daqiqalab qotmay xato qaytarishi kerak.

### T8. Ikkinchi Windows foydalanuvchisi (faqat foydalanuvchi ruxsat bersa)
1. Birinchi foydalanuvchida ilova bir marta ochilib yopilgan bo'lishi shart (seyf TGD2 ga ko'chadi).
2. Boshqa Windows foydalanuvchisiga o'ting, `C:\TgDiskTest\TgDisk.exe` ni ishga tushiring.
3. **Kutilgan:** qayta login so'ramaydi, `T:` ulanadi. Birinchi foydalanuvchida ilova yopiq bo'lishi kerak (ikkalasi bir vaqtda ishlamasin).

### T9. Yuklash navbatini boshqarish
Tray menyusi → **Yuklash navbati** (yoki asosiy oynadagi tugma). Katta fayl (≥500 MB) va 2–3 kichik fayl nusxalang.
1. Katta fayl yuklanayotganda oyna ochiq: jarayon foizi har soniya o'sib borishi kerak.
2. **Hammasini to'xtatish** → yuklash to'xtaydi, holat "To'xtatilgan". Telegram kanalida tayyor bo'lgan bo'laklar (masalan 2/8) O'CHIRILMASLIGI kerak (log: `davom etilmoqda`). **Davom ettirish** → faqat yetishmagan bo'laklar yuklanadi, kanalda dublikat bo'lmasligi kerak. Qo'shimcha: dasturdan chiqib qayta kiring va davom ettiring — yana shu yerdan davom etishi kerak. 5 va 6-qadamlarda ham diskni ulash navbat tugashini KUTMASLIGI kerak.
3. Kichik faylni tanlab **Birinchiga** bosing: u keyingi navbatda yuklanadi (kanalda xabarlar tartibini tekshiring).
4. **To'xtatish** (bitta fayl) → qolganlari yuklanadi, bu fayl "To'xtatilgan" turadi → **Davom ettirish**.
5. Yangi faylni **Navbatdan olib tashlash**: tasdiq so'raladi; fayl `T:` da qoladi, Telegram'ga yuklanmaydi; dasturdan chiqib qayta kiring — fayl hajmi va mazmuni saqlangan.
6. Navbatni to'xtatib dasturdan chiqing, qayta kiring: to'xtatilgan fayllar to'xtatilgan holda qolishi kerak.

## Hisobot formati (`C:\TgDiskTest\test-report.md`)
```
# TgDisk real test hisoboti — <sana>
Build: <versiya/commit>   Windows: <versiya>   WinFsp: <versiya>
| Test | Natija | Dalil / izoh |
|------|--------|--------------|
| T1 | O'TDI/YIQILDI/SINALMADI | ... |
...
## Yiqilgan testlar: jurnal parchalari (maxfiy ma'lumotlarsiz)
## Kuzatuvlar (tezlik, FLOOD_WAIT, kutilmagan xatti-harakat)
```
Tugagach, hisobotni foydalanuvchiga ko'rsating va uni Claude'ning asosiy sessiyasiga yuborishini ayting.

## T10. Yuklash tezligi diagnostikasi (0.1.2 hisobotidan keyin)

Fakt: yuklash 0,09–0,17 MiB/s, o'qish ~2,7 MiB/s, Cloudflare 4 oqimda 4,8 MiB/s. WTelegramClient `UploadFileAsync` barcha 512 KiB qismlarni
BITTA ikkilamchi (media) ulanishida parallel yuboradi (`GetClientForDC(-dc)`), shuning uchun `ParallelTransfers` ulanishlar sonini oshirmaydi.
Sababi isbotlanmagan. Tajribalar (har birida 20 MiB tasodifiy fayl, T: ga ko'chirib, jurnaldagi `Yuklash tugadi` MiB/s ni yozing; o'zgartirilgan sozlamani qaytaring):
1. `ParallelTransfers` = 1, 2, 4, 10 — tezlik o'zgaradimi?
2. Bir vaqtda 2 ta katta fayl yuklash (har biri alohida bo'lak) — jami tezlik oshadimi? (oshsa, bir nechta ulanish yordam beradi.)
3. Yuklash paytida `netstat -ano | findstr <TgDisk PID>`: nechta TCP ulanish, qaysi IP (149.154.x.x / 91.108.x.x). `ping`/`tracert` shu IP'larga.
4. Shu kompyuterdan Telegram Desktop bilan bir xil 20 MiB faylni xuddi shu kanalga yuboring — qancha vaqt? (Tarmoq/provayder chegarasini ajratadi.)
5. Imkon bo'lsa, boshqa tarmoq (telefon hotspot) yoki VPN bilan 4-tajribani takrorlang.
Natijani jadvalda bering; sabab haqida taxmin qilmang, faqat o'lchovlarni.

## T11. Yangi funksiyalar (Bosqich 1–2, commit 4dbb2c4)
Kanal bo'sh bo'lishi kerak. Har qadamda holatni va `registro.log` ni tekshiring.

- **T11.1 Diskni tekshirish:** T: ga 3 ta fayl (biri >128 MiB) yuklang, yuklanib bo'lgach asosiy oynada "Diskni tekshirish" bosing. Kutilgan: "Hammasi joyida: 3 ta fayl". Keyin Telegram kanalida bitta bo'lak xabarini qo'lda o'chiring (yoki ruxsat bo'lmasa shu qadamni o'tkazib yuboring va yozing) va qayta tekshiring: muammoli fayl yo'li chiqishi kerak.
- **T11.2 Savat:** T: dagi faylni Explorer'da o'chiring. Kutilgan: T: dan yo'qoladi, "Savat" oynasida ko'rinadi, Telegram kanalida xabarlari QOLADI. "Tiklash" → fayl T: da qaytadi va o'qiladi (SHA256 mos). Yana o'chirib "Butunlay o'chirish" → xabarlar kanaldan yo'qoladi. Nom band bo'lgandagi "(tiklandi)" qo'shimchasini ham sinang.
- **T11.3 Versiyalar:** T: dagi faylni (masalan txt) 3 marta o'zgartirib saqlang (har safar yuklanib bo'lguncha kuting). Fayl menejerida faylni tanlab "Versiyalar" oching: 2–3 ta eski versiya ko'rinsin. Eskisini tiklang va T: dan o'qib mazmunini tekshiring. 4-marta o'zgartirgach eng eski versiya xabarlari kanaldan o'chishi kerak.
- **T11.4 Eski testlar regressiyasi:** T1, T4, T6, T9 (pauza/davom/chiqish/qayta ishga tushirish) qisqa variantda.
- **T11.5 FLOOD_WAIT ko'rinishi:** o'zi chaqirib bo'lmaydi; agar jurnalda FLOOD_WAIT bo'lsa, shu paytda asosiy oynada "Telegram … soniya kutdirmoqda" yozuvi ko'ringanini yozing.
- Oxirida T: va kanalni yana tozalang (savatni ham bo'shating), hisobot: `reports/real-tests/<sana>-0.1.7-yangi-funksiyalar.md`.
